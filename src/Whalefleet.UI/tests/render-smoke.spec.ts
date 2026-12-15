import { describe, expect, it, vi, beforeEach, afterEach } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createWebHistory, type RouteRecordRaw } from 'vue-router'
import ElementPlus from 'element-plus'
import { i18n } from '../src/locales'
import { useAuthStore } from '../src/stores/auth'
import type { ComposeVariablesResponse, CurrentUser } from '../src/types/api'

/**
 * 渲染冒烟（0.4.0 新增 / 改动组件）。
 *
 * ## 为什么必须有这个文件
 * `typecheck` 与 `lint` **抓不到**一类错误：模板里引用了一个 `<script setup>`
 * 根本没导出的函数。Vue 3 此时只在 console 里告警
 * （`Property "xxx" was accessed during render but is not defined on instance`），
 * 那一段内容**渲染成空白**，页面其余部分照常显示——没有任何异常抛出，
 * 退出码也是 0。AGENTS.md 陷阱 14 记的就是这个：症状是「整块内容空白且
 * v-loading 卡住」，几乎不可能靠读日志定位。
 *
 * 所以守卫的手段是**真的 mount 一次并检查 console 告警**，而不是静态分析。
 *
 * ## 为什么用**真实** i18n 而不是把 `t()` 桩成返回 key
 * 桩掉 `t` 就查不出「key 不存在」——而 vue-i18n 对缺失 key 也**只告警不报错**，
 * 界面上直接显示一串 key 路径（AGENTS.md 前端约定里明确禁止拼 key，同理也不能
 * 拼错）。用真实词条库 + 收集告警，才能把这两类静默失败一起拦住。
 */

// ===== API 层桩：渲染守卫不该发网络请求 =====
vi.mock('../src/api/repository', () => ({
  listRepositories: vi.fn(async () => []),
  addRepository: vi.fn(),
  removeRepository: vi.fn(async () => null),
  testRepository: vi.fn(async () => ({ reachable: true, authenticated: true, message: 'ok' }))
}))

vi.mock('../src/api/image', () => ({
  listImages: vi.fn(async () => ({ items: [], total: 0, pageIndex: 0, pageSize: 20 })),
  batchRemoveImages: vi.fn(async () => ({ requested: 0, succeeded: 0, failures: [] })),
  removeImage: vi.fn(async () => ({ untagged: [], deleted: [] })),
  pullImage: vi.fn(),
  buildImage: vi.fn(),
  pushImage: vi.fn()
}))

vi.mock('../src/api/auth', () => ({
  login: vi.fn(),
  logoutSession: vi.fn(),
  refreshSession: vi.fn()
}))

// ===== 0.15.0：环境变量与镜像自动更新端点 =====
vi.mock('../src/api/variables', () => ({
  listGlobalVariables: vi.fn(async () => [
    {
      name: 'GLOBAL_TAG',
      scope: 'global',
      hostName: null,
      composeName: null,
      isSecret: false,
      webhookOverridable: true,
      description: '默认标签',
      hasValue: true,
      valueMasked: '••••••'
    },
    {
      name: 'REGISTRY_PASSWORD',
      scope: 'global',
      hostName: null,
      composeName: null,
      isSecret: true,
      webhookOverridable: false,
      description: null,
      hasValue: true,
      valueMasked: '••••••'
    }
  ]),
  createGlobalVariable: vi.fn(),
  updateGlobalVariable: vi.fn(),
  removeGlobalVariable: vi.fn(async () => null),
  listComposeVariables: vi.fn(async (): Promise<ComposeVariablesResponse> => ({
    project: [
      {
        name: 'APP_TAG',
        scope: 'project',
        hostName: 'local',
        composeName: 'shop',
        isSecret: false,
        webhookOverridable: false,
        description: null,
        hasValue: true,
        valueMasked: '••••••'
      }
    ],
    inherited: [
      {
        name: 'GLOBAL_TAG',
        scope: 'global',
        hostName: null,
        composeName: null,
        isSecret: false,
        webhookOverridable: true,
        description: null,
        hasValue: true,
        valueMasked: '••••••'
      }
    ],
    undefined: ['IMAGE_TAG']
  })),
  createComposeVariable: vi.fn(),
  updateComposeVariable: vi.fn(),
  removeComposeVariable: vi.fn(async () => null)
}))

// ⚠️ **渲染守卫不该发网络请求**（本文件自己的约定）。
// `api/volume` / `api/network` / `api/notification` 之前从来没被 mock 过，
// 挂到用到它们的视图时 jsdom 会真的往 `http://127.0.0.1:3000` 发请求——
// 本机 3000 端口上恰好有东西在跑时，守卫拿到的数据就不可控。
vi.mock('../src/api/volume', () => ({
  listVolumes: vi.fn(async () => ({ items: [], total: 0, pageIndex: 0, pageSize: 20, warnings: [] })),
  inspectVolume: vi.fn(async () => ({ name: '', driver: '', mountPoint: '', scope: 'local', labels: {} })),
  createVolume: vi.fn(),
  removeVolume: vi.fn(),
  batchRemoveVolumes: vi.fn(),
  pruneVolumes: vi.fn()
}))

vi.mock('../src/api/network', () => ({
  listNetworks: vi.fn(async () => ({ items: [], total: 0, pageIndex: 0, pageSize: 20 })),
  inspectNetwork: vi.fn(async () => ({
    id: '',
    name: '',
    driver: '',
    scope: 'local',
    labels: {},
    containers: []
  })),
  createNetwork: vi.fn(),
  removeNetwork: vi.fn(),
  connectNetwork: vi.fn(),
  disconnectNetwork: vi.fn()
}))

vi.mock('../src/api/notification', () => ({
  listNotifications: vi.fn(async () => ({ items: [], total: 0, unread: 0, pageIndex: 0, pageSize: 20 })),
  markNotificationsRead: vi.fn(async () => 0),
  removeNotifications: vi.fn(async () => 0)
}))

vi.mock('../src/api/image-update', () => ({
  listImageUpdatePolicies: vi.fn(async () => []),
  createImageUpdatePolicy: vi.fn(),
  updateImageUpdatePolicy: vi.fn(),
  removeImageUpdatePolicy: vi.fn(async () => null),
  checkImageUpdatePolicy: vi.fn()
}))

// ===== 0.10.0：Compose 项目端点 =====
vi.mock('../src/api/compose', () => ({
  listComposeProjects: vi.fn(async () => ({ items: [], total: 0, pageIndex: 0, pageSize: 20 })),
  inspectComposeProject: vi.fn(async () => ({
    summary: {
      name: 'shop',
      managed: true,
      status: 'running',
      serviceCount: 1,
      containerCount: 1,
      runningCount: 1,
      networkCount: 1,
      volumeCount: 0,
      composeAvailable: true,
      webhookEnabled: false,
      webhookTokenHint: null,
      webhookLastUsedAt: null,
      updatedAt: null
    },
    composeContent: 'services:\n  app:\n    image: alpine:3.20\n',
    services: [],
    warnings: [],
    // ⚠️ **这两个字段不能省**：详情页要读 `detail.missingServices.length`，
    // 缺字段时模板会抛 `Cannot read properties of undefined`，
    // 而症状是「整页空白」——与「模板里引用了没导出的函数」一模一样，
    // 光看现象分不出是哪种原因。
    declaredServiceCount: 1,
    missingServices: []
  })),
  deployComposeProject: vi.fn(),
  updateComposeProject: vi.fn(),
  stopComposeProject: vi.fn(),
  removeComposeProject: vi.fn(),
  getComposeTask: vi.fn(async () => null),
  rotateComposeWebhook: vi.fn(),
  revokeComposeWebhook: vi.fn(),
  triggerComposeWebhook: vi.fn()
}))

// ===== 0.5.0：容器日志端点与实时通道 =====
// 日志页会真的去拉日志并建立 SignalR 连接；渲染守卫不该发网络请求，
// 也不该在 jsdom 里连 WebSocket。
vi.mock('../src/api/container', () => ({
  /**
   * 容器详情（inspect）。
   *
   * ⚠️ 这个 mock **必须存在**：终端页的卡片只在 `detail` 拿到之后才渲染
   * （拿不到就是「主机不可达」，不能给一张空壳卡片），
   * 而 `inspectContainer` 之前根本没有被 mock ⇒ `detail` 永远是 null
   * ⇒ 「容器终端页可独立渲染」这条用例只能验到页头，验不到终端本体。
   *
   * 字段给全是因为详情页会读它们：`effectivePermissions` 决定写操作是否禁用，
   * `state.status` 决定「能不能开终端」（`exited` ⇒ 禁用），
   * `mounts` / `networks` / `ports` 是 `.length` 的来源。
   * 用 `exited` 而不是 `running`：运行中会让终端组件去申请令牌并开 WebSocket，
   * jsdom 里拿不到，只会把「模板有没有告警」这条断言搅浑。
   */
  inspectContainer: vi.fn(async () => ({
    id: 'abc123',
    name: 'demo-web',
    created: '2026-10-20T10:00:00Z',
    image: 'nginx:1.27',
    imageId: 'sha256:deadbeef',
    effectivePermissions: ['container.read', 'container.write'],
    state: {
      status: 'exited',
      running: false,
      paused: false,
      restarting: false,
      startedAt: null,
      finishedAt: '2026-10-20T11:00:00Z',
      exitCode: 0,
      oomKilled: false,
      restartCount: 0
    },
    // ⚠️ `config` / `hostConfig` 必须**给全**：
    // `ContainerConfigDetail` 的字段都是必填（`labels` / `env` / `cmd` …），
    // 详情页会直接 `Object.keys(detail.config.labels)` ——
    // 少给一个字段就是 `Cannot convert undefined or null to object`。
    config: {
      image: 'nginx:1.27',
      cmd: [],
      entrypoint: [],
      env: ['TZ=UTC'],
      labels: { 'app': 'demo-web' },
      workingDir: '/',
      hostname: 'demo-web',
      user: '',
      tty: false
    },
    hostConfig: {
      logDriver: 'json-file',
      readOnlyRootFilesystem: false,
      restartPolicy: 'unless-stopped',
      autoRemove: false,
      networkMode: 'bridge',
      privileged: false,
      memoryLimitBytes: null,
      nanoCpus: null
    },
    mounts: [],
    networks: [],
    ports: []
  })),
  getContainerLogs: vi.fn(async () => ({
    containerId: 'smoke-container',
    lines: [
      { seq: 1, timestamp: '2026-10-20T10:00:00Z', line: 'hello from smoke' },
      { seq: 2, timestamp: '2026-10-20T10:00:01Z', line: 'second line' }
    ],
    truncated: false
  })),
  downloadContainerLogs: vi.fn(async () => ({ blob: new Blob(['x']), fileName: 'smoke.log' })),
  // 容器列表页（0.7.0 改造过模板）用得到这几个
  //
  // ⚠️ **`counts` 不能省**：页头的状态 chips 直接读它（`counts.all` 等）。
  // 缺了这个字段 → `counts.value` 变成 undefined → chips 的 computed 抛错，
  // 而症状是「渲染期一堆未捕获错误」，与真正的模板问题混在一起、极难分辨。
  listContainers: vi.fn(async () => ({
    items: [],
    total: 0,
    pageIndex: 0,
    pageSize: 20,
    counts: { all: 0, running: 0, stopped: 0, failed: 0, byProject: {} }
  })),
  getContainerHealth: vi.fn(async () => ({ items: [] })),
  startContainer: vi.fn(),
  stopContainer: vi.fn(),
  restartContainer: vi.fn(),
  removeContainer: vi.fn(),
  killContainer: vi.fn(),
  pauseContainer: vi.fn(),
  resumeContainer: vi.fn(),
  recreateContainer: vi.fn(),
  // 容器占用聚合（0.19.0 容器使用状态页）。
  //
  // ⚠️ 夹具必须复刻后端那些「容易被忽略」的语义：
  // ① 有一条**首帧未到**（各项为 null ⇒ 界面显示「采集中」）；
  // ② 采样覆盖率不足（sampledCount < runningCount ⇒ 界面要显示覆盖率提示）。
  // ⚠️ 夹具里的 runningCount = 5 远未到每主机上限（100）⇒ truncated 必须是 false：
  // 「被上限截断」是另一条路径，由单独的用例覆盖（runningCount > 100）。
  getContainerUsage: vi.fn(async () => ({
    containers: [
      {
        containerId: 'abc123',
        containerName: 'web',
        image: 'nginx:latest',
        state: 'running',
        cpuPercent: 12.5,
        memoryUsage: 268435456,
        memoryLimit: 536870912,
        networkRxBytesPerSecond: 1024,
        networkTxBytesPerSecond: 512,
        sampleTimestamp: '2026-12-10T00:00:00Z'
      },
      {
        containerId: 'def456',
        containerName: 'worker',
        image: 'redis:7',
        state: 'running',
        cpuPercent: null,
        memoryUsage: null,
        memoryLimit: null,
        networkRxBytesPerSecond: null,
        networkTxBytesPerSecond: null,
        sampleTimestamp: null
      }
    ],
    sampledCount: 2,
    runningCount: 5,
    // 匹配数 = 可见运行中容器数（不带筛选时两者相同）
    matchedRunningCount: 5,
    truncated: false,
    history: []
  }))
}))

vi.mock('../src/realtime/connection', () => ({
  createHubConnection: vi.fn(() => ({
    on: vi.fn(),
    onreconnected: vi.fn(),
    // ⚠️ 必须补齐：`useContainerLogStream` 会调 `hub.onreconnecting(...)`
    // （重连中）与 `hub.onclose(...)`（连接关闭）。
    // 缺任何一个，真实调用都会抛 `TypeError: hub.xxx is not a function`，
    // 而它是**未捕获的 Promise 拒绝** ⇒ 报错会落到**后面**那条用例头上，
    // 症状是「毫不相干的用例突然失败」（本次就踩到过：
    // 「密码策略卡片」用例因为日志流的未捕获拒绝而莫名失败）。
    onreconnecting: vi.fn(),
    onclose: vi.fn(),
    start: vi.fn(async () => undefined),
    stop: vi.fn(async () => undefined),
    invoke: vi.fn(async () => ({ success: true, code: null, message: null }))
  })),
  hubUrl: vi.fn((path: string) => `/hubs/${path}`),
  hostHubPath: vi.fn((hostId: string, kind: string) => `hosts/${hostId}/${kind}`)
}))

// ===== 0.13.0：团队 / 用户 / 角色 / 安全策略 =====
vi.mock('../src/api/team', () => ({
  listTeams: vi.fn(async () => ({ items: [], total: 0, pageIndex: 0, pageSize: 20 })),
  getTeamDetail: vi.fn(),
  createTeam: vi.fn(),
  updateTeam: vi.fn(),
  removeTeam: vi.fn(),
  addTeamMembers: vi.fn(),
  removeTeamMembers: vi.fn(),
  assignTeamRole: vi.fn(),
  revokeTeamRole: vi.fn(),
  syncTeam: vi.fn()
}))

vi.mock('../src/api/user', () => ({
  listUsers: vi.fn(async () => ({ items: [], total: 0, pageIndex: 0, pageSize: 20 })),
  listUserSessions: vi.fn(async () => []),
  revokeUserSession: vi.fn(),
  revokeAllUserSessions: vi.fn(async () => 0),
  setUserEnabled: vi.fn(),
  deleteUser: vi.fn(),
  updatePassword: vi.fn()
}))

vi.mock('../src/api/role', () => ({
  listRoles: vi.fn(async () => [])
}))

vi.mock('../src/api/security-settings', () => ({
  getSecuritySettings: vi.fn(async () => ({
    minLength: 10,
    requireLetter: true,
    requireDigitOrSymbol: true,
    passwordExpiryDays: 0,
    mustChangeOnFirstLogin: true
  })),
  updateSecuritySettings: vi.fn()
}))

// ===== 0.19.0：主机指标与磁盘用量端点（状态页渲染时会拉） =====
vi.mock('../src/api/host', () => ({
  getHostDiskUsage: vi.fn(async () => null),
  getHostMetrics: vi.fn(async () => ({
    available: false,
    lastSeenAt: null,
    current: null,
    history: []
  }))
}))

// ===== element-plus 的消息组件是副作用调用，桩掉以免污染测试输出 =====
vi.mock('element-plus', async (importOriginal) => {
  const actual = await importOriginal<typeof import('element-plus')>()

  return {
    ...actual,
    ElMessage: Object.assign(vi.fn(), {
      success: vi.fn(),
      error: vi.fn(),
      warning: vi.fn(),
      info: vi.fn()
    }),
    ElMessageBox: Object.assign(vi.fn(), { confirm: vi.fn() })
  }
})

/** 收集渲染期的 console 告警（Vue 的「未定义属性」只走这里）。 */
let warnings: string[] = []
let warnSpy: ReturnType<typeof vi.spyOn>
let errorSpy: ReturnType<typeof vi.spyOn>

/**
 * 把 console 参数安全地转成文本。
 *
 * ⚠️ **不能直接 `String(arg)`**：Vue 有时会把「组件实例 / 代理对象」当参数传出来，
 * 而代理对象的 `toString` 可能不可调用——`String()` 于是抛
 * `Cannot convert object to primitive value`，**守卫测试自己先炸掉**，
 * 结果是「看不见真正要报的告警」。这里逐个 try，失败时退回 `Object.prototype.toString`。
 */
function safeText(value: unknown): string {
  if (typeof value === 'string') return value
  if (value instanceof Error) return `${value.name}: ${value.message}`
  try {
    return String(value)
  } catch {
    return Object.prototype.toString.call(value)
  }
}

beforeEach(() => {
  warnings = []
  // 固定语言：断言的是**渲染出来的文案**而不是 key（真实 i18n 会把 key 翻成文字），
  // 语言的确定性与断言的确定性必须绑定。
  i18n.global.locale.value = 'zh-CN'
  warnSpy = vi.spyOn(console, 'warn').mockImplementation((...args) => {
    warnings.push(args.map(safeText).join(' '))
    if (process.env.DUMP_WARNINGS) console.info('[WARN]', ...args.map(safeText))
  })
  errorSpy = vi.spyOn(console, 'error').mockImplementation((...args) => {
    warnings.push(args.map(safeText).join(' '))
    if (process.env.DUMP_WARNINGS) console.info('[ERROR]', ...args.map(safeText))
  })
})

afterEach(() => {
  warnSpy.mockRestore()
  errorSpy.mockRestore()
  vi.clearAllMocks()
})

/** 与「模板引用了不存在的标识符」有关的告警模式。 */
const TEMPLATE_BUG_PATTERNS = [
  /was accessed during render but is not defined on instance/,
  /is not a function/,
  /Failed to resolve component/,
  /not found in the following locale resource/,
  /Cannot read propert(y|ies) of undefined/,
  /Cannot read propert(y|ies) of null/
]

/** 把命中的渲染期缺陷原样返回，好让断言消息里能看到全文。 */
function templateBugs(): string[] {
  return warnings.filter((line) => TEMPLATE_BUG_PATTERNS.some((p) => p.test(line)))
}

const routes: RouteRecordRaw[] = [
  { path: '/', name: 'overview', component: { template: '<div />' } },
  { path: '/teams', name: 'teams', component: { template: '<div />' } },
  { path: '/users', name: 'users', component: { template: '<div />' } },
  { path: '/repositories', name: 'repositories', component: { template: '<div />' } },
  {
    path: '/hosts/:hostId/images',
    name: 'host-images',
    component: { template: '<div />' }
  },
  {
    path: '/hosts/:hostId/images/:id/inspect',
    name: 'host-image-inspect',
    component: { template: '<div />' }
  },
  {
    path: '/hosts/:hostId/containers',
    name: 'host-containers',
    component: { template: '<div />' }
  },
  {
    path: '/hosts/:hostId/status',
    name: 'host-status',
    component: { template: '<div />' }
  },
  {
    path: '/hosts/:hostId/composes',
    name: 'host-composes',
    component: { template: '<div />' }
  },
  {
    path: '/hosts/:hostId/composes/:name',
    name: 'host-compose-detail',
    component: { template: '<div />' }
  },
  {
    // ⚠️ 容器详情是**嵌套路由**（0.20.0）：概览 / 日志 / 终端 / 文件四个标签
    // 都挂在 `ContainerDetailLayout` 下面。
    // 路由表里没有它们 ⇒ `route.params.hostId` / `params.id` 都是空
    // ⇒ 页面里的 `load()` 直接 early-return，冒烟用例只能验到页头。
    //
    // ⚠️ 这里用的是**真实的壳与真实的页面**（不是 `<div/>` 桩）：
    // 壳页头的「⋯」菜单内容**由子页面登记**（`useRegisterContainerDetailActions`），
    // 用桩页面的话菜单永远是空的，「只有一个 ⋯」这条断言就验不到东西。
    path: '/hosts/:hostId/containers/:id',
    component: () => import('../src/layouts/ContainerDetailLayout.vue'),
    children: [
      {
        path: 'inspect',
        name: 'host-container-inspect',
        component: () => import('../src/views/ContainerInspectView.vue')
      },
      {
        path: 'logs',
        name: 'host-container-logs',
        component: () => import('../src/views/ContainerLogsView.vue')
      },
      {
        path: 'terminal',
        name: 'host-container-terminal',
        component: { template: '<div />' }
      },
      {
        path: 'files',
        name: 'host-container-files',
        component: { template: '<div />' }
      }
    ]
  }
]

/**
 * 造一个「什么都能写」的鉴权 store。
 *
 * ⚠️ 走 `setSession` 而不是直接改 state：`CurrentUser` 的字段必须一次给齐，
 * 少一个字段会让权限判定拿到 `undefined`，测试就成了在测一个不存在的用户形态。
 */
function seedAuth(permissions: string[]): void {
  const user: CurrentUser = {
    id: '00000000-0000-0000-0000-000000000001',
    username: 'smoke',
    displayName: null,
    isDefault: false,
    permissions,
    lastLoginAt: null
  }

  useAuthStore().setSession({
    accessToken: 'access-token',
    refreshToken: 'refresh-token',
    user
  } as never)
}

interface MountOptions {
  permissions?: string[]
  props?: Record<string, unknown>
  /** 初始路由；主机作用域的视图靠它拿到 `route.params.hostId` */
  path?: string
}

/**
 * 挂载并等路由就绪。
 *
 * ⚠️ **`ElementPlus` 必须作为插件注册**：否则 `el-table` / `el-dialog` 全部解析失败，
 * Vue 会把它们当**原生自定义元素**直接渲染子树 —— 于是 `el-table-column` 的
 * `#default="{ row }"` 拿到 `undefined` 而抛
 * `Cannot destructure property 'row' of undefined`。那个错看起来像业务代码坏了，
 * 实际是测试环境没装插件，与被测组件无关。
 */
async function mountSmoke(component: unknown, options: MountOptions = {}): Promise<VueWrapper> {
  const pinia = createPinia()

  setActivePinia(pinia)
  seedAuth(options.permissions ?? ['repository.read', 'repository.write', 'image.write'])

  const router = createRouter({ history: createWebHistory(), routes })

  // ⚠️ 必须**先 push 再 isReady**：`isReady()` 等的是「首次导航完成」，
  // 而首次导航是由 app.use(router) 触发的——此时 app 还不存在，于是永远不 resolve，
  // 测试直接超时。先 push 一次就把导航启动了。
  await router.push(options.path ?? '/')
  await router.isReady()

  return mount(component as never, {
    global: { plugins: [pinia, router, i18n, ElementPlus] },
    props: options.props
  })
}

/**
 * 让 `useMobileLayout()` 在挂载期间返回 true。
 *
 * ## 为什么需要它
 * `useMobileLayout` 读的是 `window.matchMedia(MOBILE_MEDIA_QUERY)`，
 * 而 jsdom 的 `matchMedia` **恒返回 false** ⇒ 组件永远走桌面分支。
 * 手机分支于是**一条用例都覆盖不到**——而它恰恰是 0.20.0 的全部工作量。
 *
 * 只让**含 `max-width: 639px`** 的查询命中，主题的 `prefers-color-scheme`
 * 查询不受影响（否则会顺带把主题切到暗色，干扰断言）。
 */
async function withMobileLayout<T>(run: () => Promise<T>): Promise<T> {
  const original = window.matchMedia
  window.matchMedia = ((query: string) => ({
    matches: query.includes('max-width: 639px'),
    media: query,
    onchange: null,
    addEventListener: () => {},
    removeEventListener: () => {},
    addListener: () => {},
    removeListener: () => {},
    dispatchEvent: () => false
  })) as typeof window.matchMedia

  try {
    return await run()
  } finally {
    window.matchMedia = original
  }
}

describe('仓库配置页渲染冒烟（0.4.0）', () => {
  it('有权时正常渲染，且不是空白页', async () => {
    const RepositoriesView = (await import('../src/views/RepositoriesView.vue')).default
    const wrapper = await mountSmoke(RepositoriesView)

    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    // 空白页也是「无告警」的失败形态，所以必须单独断言内容非空
    expect(wrapper.text()).toContain('新增配置')
    wrapper.unmount()
  })

  it('只有 repository.read 时不渲染写操作（新增 / 测试按钮消失）', async () => {
    const RepositoriesView = (await import('../src/views/RepositoriesView.vue')).default
    const wrapper = await mountSmoke(RepositoriesView, { permissions: ['repository.read'] })

    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    // 无写权限时不该出现新增按钮与测试按钮
    expect(wrapper.text()).not.toContain('新增配置')
    expect(wrapper.text()).not.toContain('测试连接')
    wrapper.unmount()
  })
})

describe('三个对话框渲染冒烟（0.4.0）', () => {
  it('Registry 表单对话框', async () => {
    const Dialog = (await import('../src/components/business/RepositoryFormDialog.vue')).default
    const wrapper = await mountSmoke(Dialog, { props: { modelValue: true } })

    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    expect(wrapper.text()).toContain('新增仓库配置')
    wrapper.unmount()
  })

  it('构建对话框', async () => {
    const Dialog = (await import('../src/components/business/BuildImageDialog.vue')).default
    const wrapper = await mountSmoke(Dialog, { props: { modelValue: true, hostId: 'prod-01' } })

    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    // 上下文选择器与「上传 tar」提示必须真的渲染出来
    expect(wrapper.text()).toContain('选择 tar 文件')
    expect(wrapper.text()).toContain('tar -cf context.tar .')
    wrapper.unmount()
  })

  it('推送对话框（有标签的镜像）', async () => {
    const Dialog = (await import('../src/components/business/PushImageDialog.vue')).default
    const wrapper = await mountSmoke(Dialog, {
      props: {
        modelValue: true,
        hostId: 'prod-01',
        image: {
          id: 'sha256:abc',
          repoTags: ['harbor.local:5000/app:v1', 'harbor.local:5000/app:latest'],
          repoDigests: [],
          created: '2026-10-01T00:00:00Z',
          size: 1,
          sharedSize: 0,
          containerCount: 0
        }
      }
    })

    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    expect(wrapper.text()).toContain('harbor.local:5000/app:v1')
    // 多标签必须提示「只推第一个」，否则用户以为两个都会推上去
    expect(wrapper.text()).toContain('推送只推第一个标签')
    wrapper.unmount()
  })

  it('推送对话框（悬空镜像：不出标签，也不该崩）', async () => {
    const Dialog = (await import('../src/components/business/PushImageDialog.vue')).default
    const wrapper = await mountSmoke(Dialog, {
      props: {
        modelValue: true,
        hostId: 'prod-01',
        image: {
          id: 'sha256:deadbeef',
          repoTags: [],
          repoDigests: [],
          created: '2026-10-01T00:00:00Z',
          size: 1,
          sharedSize: 0,
          containerCount: 0
        }
      }
    })

    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    expect(wrapper.text()).toContain('悬空镜像没有标签')
    wrapper.unmount()
  })

  it('推送对话框（image 为 null：少一个 ?. 就会在这里炸）', async () => {
    const Dialog = (await import('../src/components/business/PushImageDialog.vue')).default
    const wrapper = await mountSmoke(Dialog, {
      props: { modelValue: true, hostId: 'prod-01', image: null }
    })

    await wrapper.vm.$nextTick()

    // ⚠️ `stackedTagCount(image?.repoTags)` 这类可选链是这里最容易写错的地方
    expect(templateBugs(), '渲染期告警').toEqual([])
    expect(wrapper.text()).toContain('该镜像没有标签')
    wrapper.unmount()
  })
})

describe('镜像列表页渲染冒烟（0.4.0 改过模板）', () => {
  it('空列表时正常渲染，且「构建镜像」入口存在', async () => {
    const ImagesView = (await import('../src/views/ImagesView.vue')).default
    const wrapper = await mountSmoke(ImagesView, { path: '/hosts/prod-01/images' })

    await wrapper.vm.$nextTick()
    // 等一次微任务让 listImages 的 promise 落定（onMounted 里 load 了一次）
    await Promise.resolve()
    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    // 这次给 ImagesView 加了按钮与对话框 import，改过的模板行必须能真的渲染
    expect(wrapper.text()).toContain('构建镜像')
    expect(wrapper.text()).toContain('拉取镜像')
    wrapper.unmount()
  })
})

describe('容器列表页渲染冒烟（0.7.0 改过模板）', () => {
  it('空列表时正常渲染，搜索框与状态筛选都在', async () => {
    const ContainersView = (await import('../src/views/ContainersView.vue')).default
    const wrapper = await mountSmoke(ContainersView, { path: '/hosts/prod-01/containers' })

    await wrapper.vm.$nextTick()
    // 等 listContainers 的 promise 落定（watch 里 immediate 调了一次 load）
    await Promise.resolve()
    await Promise.resolve()
    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    // ⚠️ **必须断言表格真的渲染出来了**：模板里的 `v-model="search.keyword"` 若忘了解包，
    // 脚本里的 `search.keyword.trim()` 会抛 `undefined (reading 'trim')`，
    // 而那个错**不是渲染期告警**——它被 catch 进错误态，整页变成「重试」按钮。
    // 只查 console 告警会漏掉它，必须查「表格在不在」。
    expect(wrapper.find('.el-table').exists(), '容器表格应已渲染（没进错误态）').toBe(true)
    // 工具条上的搜索框必须在（模板改过最容易在这里炸）。
    // ⚠️ 搜索框的占位符**不是文本内容**（它在 placeholder 属性里），
    // 因此只能查元素而不是查文字。
    expect(wrapper.find('input[placeholder="搜索名称 / 镜像 / ID"]').exists()).toBe(true)
    // **状态筛选在页头**（控制台改版：从工具条搬上来了）：四个 chip + 一个视图切换。
    // ⚠️ chip 是 `aria-pressed` 的按钮，视图切换是 `role="radiogroup"`——
    // 用角色查而不是用文案查，文案会改、角色是契约。
    expect(wrapper.findAll('button[aria-pressed]').length, '四个状态 chip').toBe(4)
    expect(wrapper.find('[role="radiogroup"]').exists(), '视图切换').toBe(true)
    // 批量按钮**常驻**：没勾选任何行时它们也在（只是禁用）
    expect(wrapper.find('[aria-label="启动"]').exists()).toBe(true)
    expect(wrapper.find('[aria-label="停止"]').exists()).toBe(true)
    expect(wrapper.find('[aria-label="重启"]').exists()).toBe(true)
    expect(wrapper.find('[aria-label="删除"]').exists()).toBe(true)
    wrapper.unmount()
  })

  it('容器详情页渲染冒烟（0.7.0 改过模板）', async () => {
    const InspectView = (await import('../src/views/ContainerInspectView.vue')).default
    const wrapper = await mountSmoke(InspectView, {
      path: '/hosts/prod-01/containers/demo/inspect',
      props: { containerId: 'demo' }
    })

    await wrapper.vm.$nextTick()
    await Promise.resolve()
    await Promise.resolve()
    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    wrapper.unmount()
  })

  it('批量动作条渲染冒烟（0.7.0 新组件）', async () => {
    const BatchActions = (await import('../src/components/business/ContainerBatchActions.vue')).default
    const wrapper = await mountSmoke(BatchActions, {
      props: { states: ['running', 'exited'] }
    })

    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    // 四个高频动作常驻（图标 + 文字）
    expect(wrapper.text()).toContain('启动')
    expect(wrapper.text()).toContain('停止')
    expect(wrapper.text()).toContain('重启')
    expect(wrapper.text()).toContain('删除')
    wrapper.unmount()
  })

  it('终止对话框渲染冒烟（0.7.0 新组件）', async () => {
    const KillDialog = (await import('../src/components/business/ContainerKillDialog.vue')).default
    const wrapper = await mountSmoke(KillDialog, {
      props: {
        modelValue: true,
        hostId: 'prod-01',
        targets: [{ id: 'abc', name: 'web-frontend' }]
      }
    })

    await wrapper.vm.$nextTick()
    await Promise.resolve()
    await Promise.resolve()
    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    // ⚠️ `el-dialog` **默认不传送到 body**（`append-to-body` 默认 false），
    // 因此对话框内容在 `wrapper.text()` 里——只有下拉选项会被传送到 body。
    expect(wrapper.text()).toContain('web-frontend')
    // 信号下拉的选项在 body 里（EP 的 popper 默认 teleport）
    expect(document.body.textContent ?? '').toContain('SIGKILL')
    wrapper.unmount()
  })

  it('编辑并重建对话框渲染冒烟（0.7.0 新组件）', async () => {
    const EditDialog = (await import('../src/components/business/ContainerEditDialog.vue')).default
    const wrapper = await mountSmoke(EditDialog, {
      props: { modelValue: true, hostId: 'prod-01', containerId: 'abc' }
    })

    await wrapper.vm.$nextTick()
    await Promise.resolve()
    await Promise.resolve()
    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    wrapper.unmount()
  })

  it('新建容器对话框：三个编辑器与镜像下拉都能渲染', async () => {
    const Dialog = (await import('../src/components/business/CreateContainerDialog.vue')).default
    const wrapper = await mountSmoke(Dialog, { props: { modelValue: true, hostId: 'prod-01' } })

    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    // ⚠️ 对话框带 `append-to-body`：内容被传送到 body，
    // `wrapper.text()` 里**看不到**它——必须查 document.body。
    const body = document.body.textContent ?? ''
    // 三个编辑器的「表格 / 批量粘贴」切换必须都在
    expect(body).toContain('批量粘贴')
    expect(body).toContain('端口映射')
    expect(body).toContain('环境变量')
    expect(body).toContain('卷挂载')
    wrapper.unmount()
  })
})

describe('0.5.0 实时通道组件渲染冒烟', () => {
  it('日志视口（虚拟滚动）渲染出序号与正文', async () => {
    const LogViewport = (await import('../src/components/business/LogViewport.vue')).default

    const wrapper = await mountSmoke(LogViewport, {
      props: {
        lines: [
          { seq: 1, timestamp: '2026-10-20T10:00:00Z', line: 'hello from smoke' },
          { seq: 2, timestamp: '2026-10-20T10:00:01Z', line: 'second line' }
        ],
        mutation: { version: 1, kind: 'reset', count: 2 },
        follow: true,
        paused: false,
        hasMore: false,
        loadingOlder: false,
        wrap: true,
        showTimestamp: true,
        dropped: 0
      }
    })

    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    expect(wrapper.text()).toContain('hello from smoke')
    expect(wrapper.text()).toContain('second line')
    wrapper.unmount()
  })

  it('日志视口：丢了行时要提示', async () => {
    const LogViewport = (await import('../src/components/business/LogViewport.vue')).default

    const wrapper = await mountSmoke(LogViewport, {
      props: {
        lines: [{ seq: 1, timestamp: null, line: 'only one' }],
        mutation: { version: 1, kind: 'reset', count: 1 },
        follow: true,
        paused: false,
        hasMore: false,
        loadingOlder: false,
        wrap: true,
        showTimestamp: false,
        dropped: 7
      }
    })

    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    expect(wrapper.text()).toContain('已丢弃 7 行')
    wrapper.unmount()
  })

  it('通知铃铛渲染出未读标记', async () => {
    const NotificationBell = (await import('../src/components/common/NotificationBell.vue')).default

    const wrapper = await mountSmoke(NotificationBell)

    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    // 无未读时不该有红点；有通知时要有。
    expect(wrapper.find('.bg-danger').exists()).toBe(false)

    const { useNotificationStore } = await import('../src/stores/notifications')
    useNotificationStore().pushContainerDied({
      hostId: 'local',
      containerId: 'abc123',
      containerName: 'web',
      exitCode: 137,
      outOfMemory: true,
      occurredAt: '2026-10-20T10:00:00Z'
    })

    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    expect(wrapper.find('.bg-danger').exists()).toBe(true)
    wrapper.unmount()
  })

  it('通知铃铛能渲染Compose 任务失败通知', async () => {
    const NotificationBell = (await import('../src/components/common/NotificationBell.vue')).default

    const wrapper = await mountSmoke(NotificationBell)

    await wrapper.vm.$nextTick()

    const { useNotificationStore } = await import('../src/stores/notifications')
    useNotificationStore().pushComposeProjectTaskFailed({
      hostName: 'local',
      composeName: 'shop',
      operation: 'deploy',
      errorCode: 1901,
      message: '拉取镜像失败',
      occurredAt: '2026-10-20T10:00:00Z'
    })

    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    expect(wrapper.find('.bg-danger').exists()).toBe(true)
    wrapper.unmount()
  })

  it('Compose 项目列表页渲染出工具条与空态', async () => {
    const ComposesView = (await import('../src/views/ComposesView.vue')).default

    const wrapper = await mountSmoke(ComposesView, { path: '/hosts/prod-01/composes' })

    await wrapper.vm.$nextTick()
    await Promise.resolve()
    await Promise.resolve()
    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    // 空白页也是「无告警」的失败形态，所以必须断言内容非空
    expect(wrapper.text()).toContain('部署编排项目')
    wrapper.unmount()
  })

  it('Compose 项目详情页渲染出标题、容器区与 Webhook 卡片', async () => {
    const ComposeDetailView = (await import('../src/views/ComposeDetailView.vue')).default

    const wrapper = await mountSmoke(ComposeDetailView, { path: '/hosts/prod-01/composes/shop' })

    await wrapper.vm.$nextTick()
    await Promise.resolve()
    await Promise.resolve()
    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    // 标题带项目名：裸项目名看不出「这是个编排」
    expect(wrapper.text()).toContain('编排详情')
    expect(wrapper.text()).toContain('shop')
    // 容器区（复用容器列表的那张表）
    expect(wrapper.text()).toContain('容器')
    expect(wrapper.text()).toContain('Webhook')
    wrapper.unmount()
  })

  it('编排应用对话框渲染出两个选项', async () => {
    const Dialog = (await import('../src/components/business/ComposeApplyDialog.vue')).default

    const wrapper = await mountSmoke(Dialog, {
      props: { visible: true, mode: 'deploy' }
    })

    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    // ⚠️ 对话框带 `append-to-body`（手机端要脱离页面容器的层叠上下文）：
    // 内容被传送到 body，`wrapper.text()` 里**看不到**它——必须查 document.body。
    // 与上面「新建容器对话框」那条用例是同一个道理。
    const body = document.body.textContent ?? ''
    // ⚠️ 这两个选项的副作用不可逆且不可见，必须真的摆给用户看
    expect(body).toContain('拉取最新镜像')
    expect(body).toContain('清理多余的容器')
    wrapper.unmount()
  })

  it('容器日志页渲染出工具条与日志内容', async () => {
    const ContainerLogsView = (await import('../src/views/ContainerLogsView.vue')).default

    const wrapper = await mountSmoke(ContainerLogsView, {
      path: '/hosts/prod-01/containers/abc123/logs'
    })

    await wrapper.vm.$nextTick()
    // 等日志请求的 promise 落定
    await Promise.resolve()
    await Promise.resolve()
    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    // 工具条上的开关必须在（模板改过最容易在这里炸）
    expect(wrapper.text()).toContain('实时跟随')
    expect(wrapper.text()).toContain('自动换行')
    expect(wrapper.text()).toContain('下载日志')
    wrapper.unmount()
  })

  it('容器终端页可独立渲染（0.10.1 从详情页拆成独立路由）', async () => {
    const ContainerTerminalView = (await import('../src/views/ContainerTerminalView.vue')).default

    const wrapper = await mountSmoke(ContainerTerminalView, {
      path: '/hosts/prod-01/containers/abc123/terminal'
    })

    await wrapper.vm.$nextTick()
    await Promise.resolve()
    await Promise.resolve()
    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    // 页头标题与卡片说明都在（模板改过最容易在这里炸）
    expect(wrapper.text()).toContain('终端')
    expect(wrapper.text()).toContain('交互式 shell')
    wrapper.unmount()
  })
})

describe('容器详情壳的手机端形态（0.20.0）', () => {
  it('详情壳页头给出容器名、四个标签与唯一的「⋯」', async () => {
    // 挂 `<RouterView/>`：让真实的壳与真实的概览页一起渲染，
    // 概览页会把自己的动作登记到壳的「⋯」菜单里。
    const wrapper = await withMobileLayout(() => mountSmoke(
      { template: '<RouterView />' },
      { path: '/hosts/prod-01/containers/abc123/inspect' }
    ))

    await wrapper.vm.$nextTick()
    await Promise.resolve()
    await Promise.resolve()
    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    // 页头要有容器名（`inspectContainer` 的 mock 返回 demo-web）
    expect(wrapper.text()).toContain('demo-web')
    // 四个标签：概览 / 日志 / 终端 / 文件
    const tabs = wrapper.findAll('.mobile-detail-tabs a')
    expect(tabs).toHaveLength(4)
    // 页头**只有一个**「⋯」入口（动作全收在这里）
    expect(wrapper.findAll('.mobile-detail-more')).toHaveLength(1)
    wrapper.unmount()
  })

  it('容器概览页手机端：页头交给壳，概览是单一滚动流', async () => {
    const wrapper = await withMobileLayout(() => mountSmoke(
      { template: '<RouterView />' },
      { path: '/hosts/prod-01/containers/abc123/inspect' }
    ))

    // 详情是**异步**取的（inspectContainer → Promise），
    // 一次 flushPromises 把微任务队列排空，再补两拍让渲染跟上。
    await flushPromises()
    await wrapper.vm.$nextTick()
    await flushPromises()
    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    // 手机端的页头由壳渲染 ⇒ 页面里**不应**再有桌面那套 PageHeader
    expect(wrapper.findComponent({ name: 'PageHeader' }).exists()).toBe(false)
    // 概览首屏的内容要在（状态 / 镜像 / 端口）
    expect(wrapper.text()).toContain('nginx:1.27')
    wrapper.unmount()
  })

  it('容器日志页手机端：工具条与日志正文都在', async () => {
    const LogsView = (await import('../src/views/ContainerLogsView.vue')).default

    const wrapper = await withMobileLayout(() => mountSmoke(LogsView, {
      path: '/hosts/prod-01/containers/abc123/logs'
    }))

    await wrapper.vm.$nextTick()
    await Promise.resolve()
    await Promise.resolve()
    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    expect(wrapper.text()).toContain('hello from smoke')
    wrapper.unmount()
  })
})

describe('团队页与账号安全组件渲染冒烟（0.13.0）', () => {
  it('团队页：空列表也把「只收窄不授予」说清楚', async () => {
    const TeamsView = (await import('../src/views/TeamsView.vue')).default
    const wrapper = await mountSmoke(TeamsView, { permissions: ['team.read', 'team.write'], path: '/teams' })

    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    expect(wrapper.text()).toContain('团队')
    // 这句话是产品语义，不是装饰：缺了它用户会以为「加进团队就有权限了」。
    expect(wrapper.text()).toContain('只收窄权限、不自动授予')
    wrapper.unmount()
  })

  it('团队页：只有 team.read 时不渲染「新建团队」', async () => {
    const TeamsView = (await import('../src/views/TeamsView.vue')).default
    const wrapper = await mountSmoke(TeamsView, { permissions: ['team.read'], path: '/teams' })

    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    expect(wrapper.text()).not.toContain('新建团队')
    wrapper.unmount()
  })

  it('密码策略卡片：有 user.write 时渲染策略项', async () => {
    const Card = (await import('../src/components/business/SecuritySettingsCard.vue')).default
    const wrapper = await mountSmoke(Card, { permissions: ['user.write'] })

    // 策略在 onMounted 里异步读回，等两拍才看得到卡片头
    await wrapper.vm.$nextTick()
    await Promise.resolve()
    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    expect(wrapper.text()).toContain('密码策略')
    wrapper.unmount()
  })

  it('会话对话框：表头与空态都要渲染（表格是异步渲染的）', async () => {
    const Dialog = (await import('../src/components/business/UserSessionsDialog.vue')).default
    const wrapper = await mountSmoke(Dialog, {
      permissions: ['user.read', 'user.write'],
      props: {
        modelValue: true,
        user: {
          id: '00000000-0000-0000-0000-0000000000b1',
          username: 'readonly-li',
          roles: ['viewer'],
          creationTime: '2026-10-01T00:00:00Z',
          isDisabled: false,
          mustChangePassword: false
        }
      }
    })

    // el-table 的表体是异步渲染的：只 await 一拍拿到的是空字符串。
    await wrapper.vm.$nextTick()
    await Promise.resolve()
    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    expect(wrapper.text()).toContain('会话管理')
    wrapper.unmount()
  })
})

describe('环境变量与镜像自动更新渲染冒烟（0.15.0）', () => {
  it('全局变量卡片：遮罩值渲染出来，且密钥不显示「可被覆盖」', async () => {
    const Card = (await import('../src/components/business/GlobalVariablesCard.vue')).default
    const wrapper = await mountSmoke(Card, { permissions: ['variable.read', 'variable.write'] })

    await wrapper.vm.$nextTick()
    await Promise.resolve()
    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    expect(wrapper.text()).toContain('全局变量')
    expect(wrapper.text()).toContain('GLOBAL_TAG')
    // 值永不回显：表格里只该出现遮罩串
    expect(wrapper.text()).toContain('••••••')
    expect(wrapper.text()).toContain('Webhook 可覆盖')
    wrapper.unmount()
  })

  it('全局变量卡片：只有 variable.read 时不渲染写操作', async () => {
    const Card = (await import('../src/components/business/GlobalVariablesCard.vue')).default
    const wrapper = await mountSmoke(Card, { permissions: ['variable.read'] })

    await wrapper.vm.$nextTick()
    await Promise.resolve()
    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    expect(wrapper.text()).not.toContain('新增变量')
    wrapper.unmount()
  })

  it('项目变量卡片：未定义变量必须提前告警', async () => {
    const Card = (await import('../src/components/business/ComposeVariablesCard.vue')).default
    const wrapper = await mountSmoke(Card, {
      permissions: ['compose.read', 'compose.write'],
      props: { hostId: 'local', composeName: 'shop' }
    })

    await wrapper.vm.$nextTick()
    await Promise.resolve()
    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    // 后端遇到未定义变量直接报 1908（不会替换成空串），因此必须在部署前提醒
    expect(wrapper.text()).toContain('IMAGE_TAG')
    expect(wrapper.text()).toContain('继承的全局变量')
    wrapper.unmount()
  })

  it('镜像自动更新卡片：未跟踪时给出跟踪入口', async () => {
    const Card = (await import('../src/components/business/ImageAutoUpdateCard.vue')).default
    const wrapper = await mountSmoke(Card, {
      permissions: ['image.read', 'image.write'],
      props: { hostId: 'local', repoTags: ['nginx:1.27'] }
    })

    await wrapper.vm.$nextTick()
    await Promise.resolve()
    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    expect(wrapper.text()).toContain('自动更新')
    expect(wrapper.text()).toContain('跟踪此标签')
    wrapper.unmount()
  })
})

describe('0.19.0 容器使用状态页渲染冒烟', () => {
  it('容器占用面板渲染出表头、容器名、「采集中」与覆盖率提示', async () => {
    const Panel = (await import('../src/components/business/ContainerUsagePanel.vue')).default

    const wrapper = await mountSmoke(Panel, { props: { hostId: 'prod-01' } })

    // 表格是异步渲染的：只 await 一拍拿到的是空字符串
    await wrapper.vm.$nextTick()
    await Promise.resolve()
    await Promise.resolve()
    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    expect(wrapper.text()).toContain('容器名')
    expect(wrapper.text()).toContain('CPU %')
    // 采样到的容器
    expect(wrapper.text()).toContain('web')
    // ⚠️ 首帧未到的容器必须显示「采集中」而不是 0% 或 —
    expect(wrapper.text()).toContain('采集中')
    // ⚠️ 采样覆盖率不足必须说出口，否则「采样了 2 个」会被读成「全机 2 个」
    expect(wrapper.text()).toContain('已纳入采样')
    wrapper.unmount()
  })

  it('达到每主机采样上限时如实提示「已达上限」', async () => {
    const { getContainerUsage } = await import('../src/api/container')

    // 可见的运行中容器超过每主机上限（100）⇒ 被上限截断。
    // ⚠️ 这一条与「覆盖率不足」是**两回事**：截断必须说「已达上限」，
    // 而不是把「采样了一部分」说成「全机就这些」。
    vi.mocked(getContainerUsage).mockResolvedValueOnce({
      containers: [
        {
          containerId: 'abc123',
          containerName: 'web',
          image: 'nginx:latest',
          state: 'running',
          cpuPercent: 12.5,
          memoryUsage: 268435456,
          memoryLimit: 536870912,
          networkRxBytesPerSecond: 1024,
          networkTxBytesPerSecond: 512,
          sampleTimestamp: '2026-12-10T00:00:00Z'
        }
      ],
      sampledCount: 1,
      runningCount: 120,
      matchedRunningCount: 120,
      truncated: true,
      history: []
    })

    const Panel = (await import('../src/components/business/ContainerUsagePanel.vue')).default

    // 用另一台主机：store 对同一主机的重复 start 会短路，不会再发请求
    const wrapper = await mountSmoke(Panel, { props: { hostId: 'prod-02' } })

    await wrapper.vm.$nextTick()
    await Promise.resolve()
    await Promise.resolve()
    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    expect(wrapper.text()).toContain('已达每主机采样上限')
    wrapper.unmount()
  })

  it('主机状态页渲染出两个页签', async () => {
    const HostStatusView = (await import('../src/views/HostStatusView.vue')).default

    const wrapper = await mountSmoke(HostStatusView, { path: '/hosts/prod-01/status' })

    await wrapper.vm.$nextTick()
    await Promise.resolve()
    await Promise.resolve()
    await wrapper.vm.$nextTick()

    expect(templateBugs(), '渲染期告警').toEqual([])
    // 两个页签都要在：宿主侧与容器侧的口径不同，必须分开摆
    expect(wrapper.text()).toContain('主机指标')
    expect(wrapper.text()).toContain('容器占用')
    wrapper.unmount()
  })
})