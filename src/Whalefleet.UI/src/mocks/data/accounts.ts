import { MOCK_PERMISSION_DEFINITIONS, MOCK_ROLES_DEFAULT } from './permissions'

/**
 * mock 的**身份与授权模型**。
 *
 * ## 为什么需要这一份
 * 移动端要复现三种操作基线：可写、只读、**只在一台主机上有写权限**。
 * 第三种最关键——主机作用域权限**不在全局权限集里**：
 * 前端判断「这台主机上我能不能改」看的是**资源上的 `effectivePermissions`**
 * （见 `types/api.ts` 的 `ContainerSummary`），而不是登录用户的全局权限集。
 * 因此 mock 必须能按「当前登录用户 + 当前主机」算出与后端一致的权限集，
 * 否则「只在这台机器上有权限」这条路径在 mock 模式下根本走不到。
 *
 * ## 规则逐条抄自后端实现（不是抄文档）
 * 1. `PermissionChecker.GetEffectivePermissionsAsync`：
 *    全局分配在所有主机上生效；**主机分配只在该主机上生效**。
 * 2. 同一方法的第二条规则：**主机分配只认 Host 域权限**
 *    （`Permission.ScopeOf(permission) == Host`）；全局分配两条域都认。
 * 3. `ContainerPermissionChecker.GetPermissionsAsync`：
 *    容器上的有效权限**只可能是 `container.read` / `container.write`**
 *    （管理员也只给这两项），且以主机权限为上限。
 */

/** 一条角色分配：省略 `host` 即全局分配。 */
export interface MockAccountAssignment {
  role: string
  /** 主机名（后端对外的主机标识就是主机名）；省略 = 全局分配 */
  host?: string
}

/** 一个可登录的 mock 账号。 */
export interface MockAccount {
  username: string
  assignments: MockAccountAssignment[]
}

/**
 * mock 账号表。
 *
 * ⚠️ **与 `data/permissions.ts` 的角色分配夹具刻意不联动**：
 * 那份是「管理员在授权界面里看到的东西」（可增删、可撤销），
 * 这份是「登录后服务端算出来的有效权限」。
 * 联动的话，往授权界面随手加一条分配就会改掉所有既有走查的权限，
 * 而授权界面本身不是移动端要验证的东西。
 */
export const MOCK_ACCOUNTS: MockAccount[] = [
  // 可写：全局管理员，24 项权限全开。
  { username: 'admin', assignments: [{ role: 'admin' }] },
  // 只读：全局只读，6 项权限，没有任何 `*.write`。
  { username: 'viewer', assignments: [{ role: 'viewer' }] },
  // 只在 local 上可写：全局只读 + local 上的运维角色。
  // ⚠️ 主机分配**只贡献 Host 域权限**，所以在 prod-01 上这些写权限一个都没有。
  { username: 'host-scoped', assignments: [{ role: 'viewer' }, { role: 'operator', host: 'local' }] }
]

const ROLE_PERMISSIONS = new Map(MOCK_ROLES_DEFAULT.map((role) => [role.name, role.permissions]))

/** 角色 → 权限集；角色不存在时给空集（**宁可为空也不给全套**）。 */
export function rolePermissions(roleName: string): string[] {
  return ROLE_PERMISSIONS.get(roleName) ?? []
}

/** 权限 → 作用域（host / global）。未登记的权限按 host 处理（更保守）。 */
export function permissionScope(permission: string): 'host' | 'global' {
  const found = MOCK_PERMISSION_DEFINITIONS.find((item) => item.name === permission)

  return found?.scope === 'global' ? 'global' : 'host'
}

/**
 * 取账号。
 *
 * ⚠️ **没登记过的用户名一律当 admin**：这是 mock「用户名任意、口令固定」的既有约定。
 * 但**登记过的账号按自己的分配算**——`viewer` 是只读、`host-scoped` 只在 local 上可写。
 */
export function accountOf(username: string): MockAccount {
  const known = MOCK_ACCOUNTS.find((item) => item.username === username)

  if (known) return known

  return { username, assignments: [{ role: 'admin' }] }
}

/** 全局有效权限集（后端 `GetEffectivePermissionsAsync(userId, null)`）。 */
export function permissionsOfAssignments(assignments: MockAccountAssignment[]): string[] {
  const result = new Set<string>()

  for (const assignment of assignments) {
    if (assignment.host !== undefined) continue

    for (const permission of rolePermissions(assignment.role)) {
      result.add(permission)
    }
  }

  return [...result]
}

/** 某台主机上的有效权限集（后端 `GetEffectivePermissionsAsync(userId, hostId)`）。 */
export function hostPermissionsOf(username: string, hostName: string): string[] {
  const result = new Set<string>()

  for (const assignment of accountOf(username).assignments) {
    // 主机分配只在该主机上生效
    if (assignment.host !== undefined && assignment.host !== hostName) continue

    for (const permission of rolePermissions(assignment.role)) {
      // 主机分配只认 Host 域权限；全局分配两条域都认
      if (assignment.host === undefined || permissionScope(permission) === 'host') {
        result.add(permission)
      }
    }
  }

  return [...result]
}

/**
 * 容器上的有效权限。
 *
 * ⚠️ **只可能是 `container.read` / `container.write`**：
 * 后端 `ContainerPermissionChecker` 只把这两个权限投影到资源上
 * （管理员也只给这两项），其余权限一律不出现在 `effectivePermissions` 里。
 * 照抄这条才不会让「容器上有 host.read」这种不存在的权限集蒙混过关。
 */
export function containerPermissionsOf(username: string, hostName: string): string[] {
  return hostPermissionsOf(username, hostName).filter(
    (permission) => permission === 'container.read' || permission === 'container.write'
  )
}

/** 当前用户能否在某台主机上改容器。 */
export function canWriteContainers(username: string, hostName: string): boolean {
  return containerPermissionsOf(username, hostName).includes('container.write')
}

/** 当前用户能否在某台主机上改卷（文件写入需要它）。 */
export function canWriteVolumes(username: string, hostName: string): boolean {
  return hostPermissionsOf(username, hostName).includes('volume.write')
}

/** 当前用户能否看见某台主机（可见性 = 该主机上有 `host.read`）。 */
export function canSeeHost(username: string, hostName: string): boolean {
  return hostPermissionsOf(username, hostName).includes('host.read')
}

/**
 * 从 `Authorization` 头里取回当前登录的用户名。
 *
 * 令牌格式：`access.mock.<username>.<序号>.<随机>`。
 * ⚠️ 真实后端把用户主键放进 access token，mock 放用户名——
 * 目的相同（让服务端知道「当前是谁」），且不必再造一套假的 JWT。
 */
export function usernameFromAuthorization(header: string | null | undefined): string | null {
  if (!header) return null

  const match = /^Bearer\s+(?:access|refresh)\.mock\.([^.]+)\./i.exec(header.trim())

  return match?.[1] ?? null
}

/** 从令牌原文里取回用户名（refresh 时用来还原「是谁在刷新」）。 */
export function usernameFromToken(token: string | null | undefined): string | null {
  if (!token) return null

  const match = /^(?:access|refresh)\.mock\.([^.]+)\./i.exec(token.trim())

  return match?.[1] ?? null
}
