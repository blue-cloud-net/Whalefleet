import { http, HttpResponse, delay } from 'msw'
import { ErrorCode, fail, httpStatusOf, ok } from '../envelope'
import { delayFor, type MockScenario } from '../scenarios'
import type { UserPreferences } from '@/api/preferences'
import {
  accountOf,
  permissionsOfAssignments,
  usernameFromAuthorization,
  usernameFromToken,
  type MockAccountAssignment
} from '../data/accounts'
import type { LoginResult } from '@/types/api'

/**
 * 认证端点 mock。
 *
 * 复刻的重点不是「能返回 200」，而是**令牌轮换语义**——这是前端最容易写错的地方：
 * 后端每次刷新都会轮换 refresh token，沿用旧值再刷一次会被判为**重放**，
 * 进而撤销该用户全部会话。因此 mock 必须做到：
 *   1. 每次 refresh 返回一个**新的** refresh token
 *   2. 旧 refresh token 立刻作废，再拿来换 → `1102`
 *   3. 并发多个 refresh 时，后到的那些因令牌已轮换而失败 → 正好复刻真实并发行为
 *
 * ## 令牌里为什么带用户名
 * 主机作用域权限**不在全局权限集里**：登记过的账号里，
 * `host-scoped` 在 `local` 上能写、在 `prod-01` 上只能读，
 * 而这条差异只有服务端算得出来（前端看的是资源上的 `effectivePermissions`）。
 * 因此 mock 的令牌必须能还原出「当前是谁」——
 * 否则所有 handler 都只能按 admin 处理，「只读账号执行写操作」这条路径永远走不到。
 * 真实后端同理：access token 里就带着用户主键。
 */

/** mock 用户的角色，可用 `?role=` 切换以验证 admin-only 菜单的显示与拦截。 */
const DEFAULT_ROLE = 'admin'
/** access token 有效期（秒）。前端据此安排静默刷新，与后端配置一致即可。 */
const EXPIRES_IN = 3600

/**
 * 已签发的 refresh token 集合。
 *
 * 用模块级状态而非纯函数返回值，是为了让「作废」这件事可观察——
 * 纯函数 mock 做不到重放检测，也就测不出前端的单飞刷新逻辑。
 *
 * ⚠️ **必须跨整页跳转存活**：模块级变量在整页跳转后会被重新求值（集合归零），
 * 于是「刷新页面后用旧令牌换新令牌」会被判成「从未签发」（1102），
 * 前端随即清会话并跳回登录页——深链刷新必然掉登录。
 * 真实后端的刷新令牌存在服务端，跨页面跳转仍有效，因此 mock 要按同样的
 * 「服务端视角」处理：落到 `sessionStorage`（页面会话级，关标签页即失效）。
 */
const REFRESH_TOKEN_STORE_KEY = 'dm:mock:issued-refresh-tokens'

function readIssuedRefreshTokens(): Set<string> {
  try {
    const raw = sessionStorage.getItem(REFRESH_TOKEN_STORE_KEY)
    const parsed = raw ? (JSON.parse(raw) as string[]) : []
    return new Set(Array.isArray(parsed) ? parsed : [])
  } catch {
    // 隐私模式 / 配额禁用：退化为「仅当前页面有效」，不阻断启动。
    return new Set()
  }
}

function writeIssuedRefreshTokens(tokens: Set<string>): void {
  try {
    sessionStorage.setItem(REFRESH_TOKEN_STORE_KEY, JSON.stringify([...tokens]))
  } catch {
    // 同上：存不了就算了，本页内仍可用内存集合。
  }
}

const issuedRefreshTokens = readIssuedRefreshTokens()

/**
 * 登记一个已签发的 refresh token。
 *
 * 走这个函数而不是直接 `set.add`：集合必须同时落到 `sessionStorage`，
 * 否则整页跳转后服务端「不认识」这个令牌（见上方说明）。
 */
function markIssued(token: string): void {
  issuedRefreshTokens.add(token)
  writeIssuedRefreshTokens(issuedRefreshTokens)
}

/**
 * 作废一个 refresh token（轮换与登出都走这里）。
 */
function revokeIssued(token: string): void {
  issuedRefreshTokens.delete(token)
  writeIssuedRefreshTokens(issuedRefreshTokens)
}

/**
 * 账号 → 用户偏好。
 *
 * ⚠️ 同样按「服务端视角」存：**跨页面跳转必须还在**。
 * 偏好是从服务端同步的，若跳转后就取不到，前端会把它当成「服务端没有偏好」
 * 并用默认值覆盖用户已经改过的设置。
 */
const PREFERENCES_STORE_KEY = 'dm:mock:account-preferences'

function readAccountPreferences(): Map<string, UserPreferences> {
  try {
    const raw = sessionStorage.getItem(PREFERENCES_STORE_KEY)
    const parsed = raw ? (JSON.parse(raw) as Record<string, UserPreferences>) : {}
    return new Map(Object.entries(parsed))
  } catch {
    return new Map()
  }
}

function writeAccountPreferences(preferences: Map<string, UserPreferences>): void {
  try {
    sessionStorage.setItem(PREFERENCES_STORE_KEY, JSON.stringify(Object.fromEntries(preferences)))
  } catch {
    // 同上。
  }
}

const accountPreferences = readAccountPreferences()

/**
 * 读某个账号的偏好（不存在时返回 `null`）。
 */
function preferencesOf(account: string): UserPreferences | null {
  return accountPreferences.get(account) ?? null
}

/**
 * 写某个账号的偏好。
 */
function setPreferencesOf(account: string, preferences: UserPreferences): void {
  accountPreferences.set(account, preferences)
  writeAccountPreferences(accountPreferences)
}

/**
 * 请求对应的账号。
 *
 * ⚠️ **身份从令牌本身还原，不查内存表**：
 * 内存表在整页跳转后就没了（模块被重新求值），于是每个带令牌的请求都会变成
 * 「未登录」——深链刷新后必然掉回登录页。令牌里本来就带着用户名
 * （见 `nextToken` 与 `accounts.ts` 的 `usernameFromAuthorization`），
 * 与真实后端「从令牌还原用户」的做法一致。
 */
function accountFor(request: Request): string | null {
  return usernameFromAuthorization(request.headers.get('Authorization'))
}

let tokenSeq = 0

/**
 * 签发令牌。
 *
 * ⚠️ **令牌里带用户名**：服务端必须能还原「当前是谁」，
 * 否则主机作用域的权限差异算不出来（见文件头的说明）。
 */
function nextToken(prefix: string, username: string): string {
  tokenSeq += 1
  return `${prefix}.mock.${username}.${tokenSeq}.${Math.random().toString(36).slice(2, 10)}`
}

/** `?role=` 是既有的走查开关（只看某个角色的界面）；省略即按账号本身算。 */
function readRole(request: Request): string | null {
  return new URL(request.url).searchParams.get('role')
}

/** 一次请求对应的身份。 */
interface MockIdentity {
  username: string
  /** 角色数组（后端是「用户与角色多对多」，因此这里也是数组） */
  roles: string[]
  /** **全局**有效权限集；主机作用域权限不在其中 */
  permissions: string[]
}

/**
 * 由账号夹具推导身份。
 *
 * `?role=` 优先（既有的走查开关：只看某个角色的界面）；
 * 否则按用户名取账号——**没登记过的用户名一律当 admin**，
 * 这是 mock「用户名任意」的既有约定。
 */
function identityOf(username: string, forcedRole: string | null): MockIdentity {
  if (forcedRole !== null) {
    const assignments: MockAccountAssignment[] = [{ role: forcedRole }]

    return {
      username: forcedRole === 'viewer' ? 'viewer' : DEFAULT_ROLE,
      roles: [forcedRole],
      permissions: permissionsOfAssignments(assignments)
    }
  }

  const account = accountOf(username)

  return {
    username: account.username,
    roles: [...new Set(account.assignments.map((item) => item.role))],
    permissions: permissionsOfAssignments(account.assignments)
  }
}

/**
 * 构造一次登录成功响应，并登记新签发的 refresh token。
 *
 * 结构严格对齐 `types/api.ts` 的 `LoginResult`：
 * 用户信息嵌在 `user` 里，且 `roles` 是**数组**、`permissions` 是全局权限集——
 * 写扁平结构或单值角色会让 `auth.store` 与菜单权限判定一起失准。
 */
function issueTokens(identity: MockIdentity, mustChangePassword = false) {
  const accessToken = nextToken('access', identity.username)
  const refreshToken = nextToken('refresh', identity.username)
  markIssued(refreshToken)
  const result: LoginResult = {
    accessToken,
    refreshToken,
    expiresIn: EXPIRES_IN,
    user: {
      id: `u-${identity.username}`,
      username: identity.username,
      roles: identity.roles,
      permissions: identity.permissions,
      mustChangePassword
    }
  }
  return ok(result)
}

/**
 * 是否需要强制改密（`?mustChange=1`）。
 *
 * 用查询参数而不是写死：强制改密页是**独立流程**，走查时需要能随时切进去，
 * 而把它默认打开会让其他页面的走查全部被踢到改密页。
 */
function readMustChange(request: Request): boolean {
  return new URL(request.url).searchParams.get('mustChange') === '1'
}

export function authHandlers(scenario: () => MockScenario) {
  // 路径统一用 `*/` 前缀通配：MSW 3 在 node 环境（vitest）下**不匹配**相对路径，
  // 而浏览器环境两者皆可。写死通配能让同一份 handler 在两边行为一致。
  return [
    http.post('*/api/v1/me/preferences/get', ({ request }) => {
      const account = accountFor(request)
      if (!account) return HttpResponse.json(fail(ErrorCode.Unauthenticated), { status: 401 })
      return HttpResponse.json(ok({ preferences: preferencesOf(account) }))
    }),
    http.post('*/api/v1/me/preferences/update', async ({ request }) => {
      const account = accountFor(request)
      if (!account) return HttpResponse.json(fail(ErrorCode.Unauthenticated), { status: 401 })
      const { initializeOnly, ...patch } =
        await request.json() as Partial<UserPreferences> & { initializeOnly?: boolean }
      const existing = preferencesOf(account)
      const preferences: UserPreferences = existing && initializeOnly
        ? existing
        : { themeMode: 'system', themeColor: 'blue', locale: 'zh-CN', pageSize: 20, ...existing, ...patch }
      setPreferencesOf(account, preferences)
      return HttpResponse.json(ok(preferences))
    }),
    // ===== 登录 =====
    http.post('*/api/v1/auth/login', async ({ request }) => {
      await delay(delayFor(scenario()))
      const body = (await request.json().catch(() => ({}))) as {
        username?: string
        password?: string
      }

      // 参数校验：缺字段 → 1000/400
      if (!body.username || !body.password) {
        return HttpResponse.json(fail(ErrorCode.ValidationFailed), {
          status: httpStatusOf(ErrorCode.ValidationFailed)
        })
      }

      // `unauthorized` 场景：验证凭据错误路径
      if (scenario() === 'unauthorized') {
        return HttpResponse.json(fail(ErrorCode.Unauthenticated), {
          status: httpStatusOf(ErrorCode.Unauthenticated)
        })
      }

      // 密码错误：后端对「用户不存在」与「密码错」返回**一致的响应**（防用户名枚举）
      if (body.password !== 'demo1234') {
        return HttpResponse.json(fail(ErrorCode.Unauthenticated), {
          status: httpStatusOf(ErrorCode.Unauthenticated)
        })
      }

      // 非 admin 用户的用户名，用于验证 requiresAdmin 路由拦截
      return HttpResponse.json(
        issueTokens(identityOf(body.username, readRole(request)), readMustChange(request))
      )
    }),

    // ===== 刷新（轮换）=====
    http.post('*/api/v1/auth/refresh', async ({ request }) => {
      await delay(delayFor(scenario()))
      const body = (await request.json().catch(() => ({}))) as { refreshToken?: string }

      if (!body.refreshToken) {
        return HttpResponse.json(fail(ErrorCode.ValidationFailed), {
          status: httpStatusOf(ErrorCode.ValidationFailed)
        })
      }

      // 重放检测：令牌不在集合内 = 已作废或从未签发
      if (!issuedRefreshTokens.has(body.refreshToken)) {
        return HttpResponse.json(fail(ErrorCode.RefreshTokenRevoked), {
          status: httpStatusOf(ErrorCode.RefreshTokenRevoked)
        })
      }

      // 轮换：旧令牌立即作废
      revokeIssued(body.refreshToken)

      // ⚠️ 刷新必须**还原成原来的那个用户**：早先的 mock 一律签发 admin，
      // 于是「只读账号静默刷新一次就变成了管理员」——与后端完全相反。
      const username = usernameFromToken(body.refreshToken) ?? DEFAULT_ROLE

      return HttpResponse.json(
        issueTokens(identityOf(username, readRole(request)), readMustChange(request))
      )
    }),

    // ===== 登出 =====
    http.post('*/api/v1/auth/logout', async ({ request }) => {
      const body = (await request.json().catch(() => ({}))) as { refreshToken?: string }
      if (body.refreshToken) revokeIssued(body.refreshToken)
      return HttpResponse.json(ok(null))
    }),

    // ===== 当前用户 =====
    http.post('*/api/v1/auth/me', async ({ request }) => {
      await delay(delayFor(scenario()))
      const forcedRole = readRole(request)
      // 当前用户从令牌里还原（页面刷新后前端只剩令牌，没有「我是谁」）
      const username =
        forcedRole === null
          ? usernameFromAuthorization(request.headers.get('Authorization')) ?? DEFAULT_ROLE
          : DEFAULT_ROLE
      const identity = identityOf(username, forcedRole)

      return HttpResponse.json(
        ok({
          id: `u-${identity.username}`,
          username: identity.username,
          roles: identity.roles,
          permissions: identity.permissions,
          mustChangePassword: readMustChange(request)
        })
      )
    }),

    // ===== 站点公开信息 =====
    // ⚠️ 这个端点**不需要登录**（顶栏与登录页都要读站点名），
    // 之前没有 mock ⇒ 请求穿透到真实后端 ⇒ 连接失败 ⇒ 全局错误 toast 弹在每张页面上，
    // 走查界面时它会盖住真正要看的东西。
    http.get('*/api/v1/site/info', () => {
      return HttpResponse.json(ok({ siteName: 'Whalefleet' }))
    })
  ]
}
