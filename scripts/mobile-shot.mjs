/**
 * 视口截图脚本（开发期辅助工具，不参与生产构建）。
 *
 * 用 CDP（Chrome DevTools Protocol）驱动 headless Chrome/Edge，
 * 以指定视口渲染页面并截图 —— 用来在**真实窄屏 / 真实宽屏**下检查布局，
 * 而不是靠推测「窄屏会不会挤」。
 *
 * ## 用法
 *
 * ```
 * node scripts/mobile-shot.mjs <url> <out.png> [width] [height] [full]
 * ```
 *
 * 位置参数仍然可用（向后兼容），但推荐用下面的具名参数：
 *
 * | 参数 | 作用 |
 * |------|------|
 * | `--width <px>` / `--height <px>` | 视口尺寸（默认 390 × 844） |
 * | `--full` | 整页截图（按内容高度撑开视口） |
 * | `--desktop` | 桌面呈现：`mobile: false` + 精细指针 |
 * | `--coarse` | 模拟粗指针（触屏），使 `(pointer: coarse)` 命中 |
 * | `--mock <场景>` | 给 URL 追加 `?mock=<场景>`，并等待 `window.__MOCK__.ready` |
 * | `--user <用户名>` | 走 mock 登录（密码固定 `demo1234`）并注入会话 |
 * | `--wait <ms>` | 导航完成后的稳定等待（默认 3000） |
 * | `--wait-for <选择器>` | 轮询直到该元素出现（超时 15s） |
 * | `--eval <表达式>` | 截图**前**在页面里执行的表达式 |
 * | `--probe <表达式>` | 截图**后**求值并并入 metrics 输出 |
| `--rotate <WxH>[,<WxH>…]` | 按顺序切换视口（模拟旋转），最后一档决定截图与度量 |
 *
 * 例：
 *
 * ```
 * # 手机视口、默认 mock 场景、admin 登录
 * node scripts/mobile-shot.mjs http://localhost:30130/hosts/local/containers shots/c-390.png \
 *   --width 390 --height 844 --mock default --user admin
 *
 * # 桌面基线（1280），不模拟触屏
 * node scripts/mobile-shot.mjs http://localhost:30130/overview shots/o-1280.png \
 *   --width 1280 --height 800 --desktop --mock default --user admin
 *
 * # 触屏横屏（1023 px，粗指针）——A2 启用条件的上半段
 * node scripts/mobile-shot.mjs http://localhost:30130/overview shots/o-1023.png \
 *   --width 1023 --height 768 --coarse --mock default --user admin
 * ```
 *
 * ⚠️ 需要一个开着 `--remote-debugging-port` 的 Chrome/Edge：
 *   `/usr/bin/microsoft-edge --headless=new --no-sandbox --remote-debugging-port=9333 about:blank`
 *   然后设置 `CDP_PORT=9333`（默认 9333）。
 *
 * ⚠️ 用 Node 内置的**全局** `WebSocket`，不引 `ws` 包：
 * 开发机的 node_modules 顶层软链可能断在网络共享上（`ws` 解析不到），
 * 而全局 WebSocket 是 Node 22 起就有的标准能力。
 *
 * ## 为什么 `--desktop` 与 `--coarse` 要分开
 *
 * 0.20.0 的手机呈现启用条件是
 * `视口 < 640 CSS px`，**或** `主指针为粗指针且视口 < 1024 CSS px`。
 * 也就是说「是不是手机」由**两个**媒体特性共同决定，缺一不可：
 *
 * - 只给宽度（`mobile: true`）无法验证「精细指针 639 ↔ 640」这条边界；
 * - 只给粗指针无法验证「粗指针 1023 ↔ 1024」这条边界。
 *
 * `Emulation.setDeviceMetricsOverride` 的 `mobile` 字段会连带影响
 * `pointer` / `hover` / 视口 meta 的处理，而 `Emulation.setTouchEmulationEnabled`
 * 才是让 `(pointer: coarse)` 真正命中的开关 —— 两者分开才能把两条边界都走到。
 * metrics 里因此固定输出 `matchMedia` 的实测值，**不靠推断**。
 */

import { writeFileSync } from 'node:fs'

// ===== 参数解析 =====

const argv = process.argv.slice(2)
const positional = []
/** @type {Map<string, string | true>} */
const flags = new Map()

for (let i = 0; i < argv.length; i += 1) {
  const arg = argv[i]
  if (!arg.startsWith('--')) {
    positional.push(arg)
    continue
  }
  const eq = arg.indexOf('=')
  if (eq > 0) {
    flags.set(arg.slice(2, eq), arg.slice(eq + 1))
    continue
  }
  const next = argv[i + 1]
  if (next !== undefined && !next.startsWith('--')) {
    flags.set(arg.slice(2), next)
    i += 1
  } else {
    flags.set(arg.slice(2), true)
  }
}

const [url, out, widthArg, heightArg, fullPageArg] = positional

if (!url || !out) {
  console.error(
    '用法：node scripts/mobile-shot.mjs <url> <out.png> [width] [height] [full] [具名参数见文件头]'
  )
  process.exit(1)
}

/** 读取一个「值型」参数；布尔型参数（无值）返回 undefined。 */
function flagValue(name) {
  const value = flags.get(name)
  return typeof value === 'string' ? value : undefined
}

const width = Number(flagValue('width') ?? widthArg ?? 390)
const height = Number(flagValue('height') ?? heightArg ?? 844)
const fullPage = flags.has('full') || fullPageArg === 'full'
const desktop = flags.has('desktop')
const coarse = flags.has('coarse')
const scenario = flagValue('mock')
const user = flagValue('user')
const settleMs = Number(flagValue('wait') ?? 3000)
const waitForSelector = flagValue('wait-for')
const evalBefore = flagValue('eval')
const probeExpr = flagValue('probe')
const logRequests = flagValue('log-requests')
/**
 * 旋转序列：`--rotate 1280x900,390x844` = 先转到 1280，再转回 390。
 *
 * ⚠️ 空串表示不旋转；每一段都必须是 `宽x高`。
 */
const rotateRaw = flagValue('rotate')
const resetStorage = flags.has('reset-storage')
const port = process.env.CDP_PORT ?? '9333'

/** 给 URL 追加一个 query 参数（保留已有 query）。 */
function withQuery(raw, key, value) {
  const parsed = new URL(raw)
  parsed.searchParams.set(key, value)
  return parsed.toString()
}

const targetUrl = scenario ? withQuery(url, 'mock', scenario) : url
const origin = new URL(url).origin

// ===== CDP 连接 =====

const res = await fetch(`http://127.0.0.1:${port}/json/new?${encodeURIComponent('about:blank')}`, {
  method: 'PUT'
})
const target = await res.json()
const ws = new WebSocket(target.webSocketDebuggerUrl)

let nextId = 0
const pending = new Map()

/**
 * 记录发出去的请求（`--log-requests <URL 子串>`）。
 *
 * A1 要记下「页面实际发出的列表查询」—— 请求体里的 pageIndex / pageSize /
 * state / sortBy / unpaged 才是真相，读代码推断出来的口径与真实请求经常对不上，
 * 而 A4 要把页码与排序搬进 URL，搬之前必须先知道现在到底发了什么。
 */
const requestLog = []

ws.addEventListener('message', (event) => {
  const msg = JSON.parse(event.data)

  if (msg.method === 'Network.requestWillBeSent') {
    const req = msg.params.request
    if (!logRequests || req.url.includes(logRequests)) {
      requestLog.push({ url: req.url, method: req.method, postData: req.postData ?? null })
    }
    return
  }

  const entry = pending.get(msg.id)
  if (!entry) return
  pending.delete(msg.id)
  if (msg.error) entry.reject(new Error(JSON.stringify(msg.error)))
  else entry.resolve(msg.result)
})

function send(method, params = {}) {
  const id = ++nextId
  return new Promise((resolve, reject) => {
    pending.set(id, { resolve, reject })
    ws.send(JSON.stringify({ id, method, params }))
  })
}

const sleep = (ms) => new Promise((r) => setTimeout(r, ms))

await new Promise((resolve, reject) => {
  ws.addEventListener('open', resolve, { once: true })
  ws.addEventListener('error', reject, { once: true })
})

/** 在页面里求值并取回值（支持 Promise）。 */
async function evaluate(expression) {
  const result = await send('Runtime.evaluate', {
    expression,
    returnByValue: true,
    awaitPromise: true
  })
  if (result.exceptionDetails) {
    throw new Error(`页面内求值失败：${JSON.stringify(result.exceptionDetails).slice(0, 600)}`)
  }
  return result.result?.value
}

/** 轮询直到表达式返回真值；超时返回 false（不抛，交给调用方决定）。 */
async function waitUntil(expression, timeoutMs = 15000, intervalMs = 200) {
  const deadline = Date.now() + timeoutMs
  while (Date.now() < deadline) {
    try {
      if (await evaluate(expression)) return true
    } catch {
      // 页面还在导航 / 上下文被销毁：下一轮再试
    }
    await sleep(intervalMs)
  }
  return false
}

/** 应用视口与指针模拟。 */
async function applyDeviceMetrics(overrideHeight = height) {
  await send('Emulation.setDeviceMetricsOverride', {
    width,
    height: overrideHeight,
    deviceScaleFactor: 2,
    mobile: !desktop
  })
  // 触屏模拟是让 `(pointer: coarse)` 命中的开关；桌面基线必须显式关掉，
  // 否则 headless 环境里可能残留上一次 target 的设置。
  // `maxTouchPoints` 只在启用时合法（CDP 要求 1–16），关闭时不能带 0。
  await send(
    'Emulation.setTouchEmulationEnabled',
    coarse ? { enabled: true, maxTouchPoints: 5 } : { enabled: false }
  )
}

await applyDeviceMetrics()
await send('Page.enable')
await send('Runtime.enable')
await send('Network.enable')

// ===== 会话与 mock 就绪 =====

/**
 * 登录态注入。
 *
 * ⚠️ **令牌必须在访问目标 URL 之前写入**：
 * 先打开目标页 → 未登录 → 路由守卫把它踢到 /login（URL 变了）→
 * 此时再 reload 只会停在 /login，登录后落到默认落地页（总览），
 * 截出来根本不是要看的那个页面。
 * 正确顺序：先打开同源的一个页面写入 localStorage，再导航到目标 URL。
 *
 * `--user` 走的是 **mock 登录端点**（密码固定 `demo1234`），而不是伪造一个
 * 令牌：伪造的 `user.permissions` 是空集，`isAdmin` 判据是权限集而不是角色名，
 * 会被路由守卫当成无权限用户挡在门外 —— 截出来的不是「管理员看到的页面」。
 * 走真登录才能顺带验证 `viewer` 这类只读账号的呈现。
 *
 * `WF_TOKEN` 仍保留：接真后端时 mock 登录端点不存在，只能直接写令牌。
 */
const needsWarmup = Boolean(user || scenario || process.env.WF_TOKEN)
if (needsWarmup) {
  await send('Page.navigate', { url: withQuery(`${origin}/login`, 'mock', scenario ?? 'on') })
  await sleep(1200)

  if (scenario || user) {
    // service worker 首次注册后可能需要一次重载才真正接管请求，
    // `browser.ts` 已用 `/__mock__/ping` 探测并暴露在 `window.__MOCK__.ready`。
    const ready = await waitUntil('window.__MOCK__?.ready === true', 20000)
    if (!ready) {
      console.error('⚠️ mock 未在 20s 内就绪（window.__MOCK__.ready !== true），继续但结果可能不可信')
    }
  }

  // `--reset-storage`：清掉上一轮留下的 localStorage（用户偏好、视图模式、每页条数）。
  //
  // ⚠️ 视图模式与每页条数都是**持久化的用户偏好**，而 headless 浏览器用的是跨次运行
  // 共享的 profile —— 不清掉的话，上一轮点过「分组」或「全部」，下一轮就悄悄带着它跑，
  // 量出来的基线根本不是默认形态。基线必须可复现，所以默认不清、要用时显式打开。
  if (resetStorage) {
    await evaluate('localStorage.clear()')
  }

  if (user) {
    const loginResult = await evaluate(`(async () => {
      const res = await fetch('/api/v1/auth/login', {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify({ username: ${JSON.stringify(user)}, password: 'demo1234' })
      })
      const body = await res.json()
      if (!body || body.success !== true) return 'LOGIN_FAILED ' + JSON.stringify(body)
      const d = body.data
      localStorage.setItem('whalefleet:auth', JSON.stringify({
        accessToken: d.accessToken,
        refreshToken: d.refreshToken,
        user: d.user
      }))
      return 'OK user=' + d.user.username + ' roles=' + (d.user.roles || []).join(',') +
        ' permissions=' + (d.user.permissions || []).length
    })()`)
    console.log('login:', loginResult)
    if (typeof loginResult === 'string' && loginResult.startsWith('LOGIN_FAILED')) {
      console.error('⚠️ mock 登录失败，后续截图可能是登录页')
    }
  } else if (process.env.WF_TOKEN) {
    await evaluate(`localStorage.setItem('whalefleet:auth', ${JSON.stringify(
      JSON.stringify({
        accessToken: process.env.WF_TOKEN,
        refreshToken: process.env.WF_REFRESH ?? '',
        user: {
          id: '90a265b7-e6f5-4393-b2b8-e1ee1f186e6b',
          username: 'admin',
          roles: ['admin'],
          permissions: [],
          mustChangePassword: false
        }
      })
    )})`)
  }
}

// ===== 导航、等待、截图 =====

await send('Page.navigate', { url: targetUrl })
await sleep(settleMs)

if (waitForSelector) {
  const found = await waitUntil(
    `!!document.querySelector(${JSON.stringify(waitForSelector)})`,
    15000
  )
  if (!found) console.error(`⚠️ 等待选择器超时：${waitForSelector}`)
}

if (evalBefore) {
  const value = await evaluate(evalBefore)
  if (value !== undefined) console.log('eval:', JSON.stringify(value))
  await sleep(400)
}

if (fullPage) {
  const { cssContentSize } = await send('Page.getLayoutMetrics')
  await applyDeviceMetrics(Math.ceil(cssContentSize.height))
  await sleep(600)
}

/**
 * 旋转序列。
 *
 * ⚠️ 必须走 CDP 的 `Emulation.setDeviceMetricsOverride`：
 * 改 `window.innerWidth` **不会**触发 `matchMedia` 的 change 事件，
 * `useMobileLayout()` 也就不会更新 ⇒ 测不到「手机 → 桌面 → 手机」这一圈。
 *
 * ⚠️ 每转一档都要等一会儿：媒体查询的 change 事件 → Vue 的 watch → 重渲染
 * 是异步的，转完立刻截图会拍到**还没换完**的中间态。
 */
if (rotateRaw) {
  const steps = rotateRaw
    .split(',')
    .map((part) => part.trim())
    .filter(Boolean)
    .map((part) => {
      const m = /^(\d+)x(\d+)$/.exec(part)
      if (!m) throw new Error(`--rotate 的格式必须是 宽x高，收到：${part}`)
      return { width: Number(m[1]), height: Number(m[2]) }
    })

  for (const step of steps) {
    await send('Emulation.setDeviceMetricsOverride', {
      width: step.width,
      height: step.height,
      deviceScaleFactor: 2,
      mobile: !desktop
    })
    await sleep(900)
    console.log(`rotated -> ${step.width}x${step.height}`)
  }
}

const { data } = await send('Page.captureScreenshot', { format: 'png' })
writeFileSync(out, Buffer.from(data, 'base64'))

// ===== 度量 =====

/**
 * 顺带量一下**横向溢出**与关键元素的实际宽度。
 *
 * 移动端最常见的残留问题是「某一处比视口宽」——截图上看着只是被裁掉，
 * 但页面其实能横向拖动，表格随之被拖出视野。
 * `scrollWidth > clientWidth` 就是页面级横向溢出的判据。
 *
 * 另外固定输出两个媒体特性的**实测**值：0.20.0 的手机呈现由它们共同决定，
 * 靠 `mobile: true` 推断「应该是手机」会在边界用例上骗人。
 */
/**
 * 先把探针**单独**求值一次。
 *
 * ⚠️ **不能**把探针嵌进 metrics 的 `JSON.stringify({...})` 里：
 * `Runtime.evaluate` 的 `awaitPromise` 只对**顶层**结果生效，
 * 而顶层是 metrics 那个对象（不是 Promise）⇒ 嵌套的 Promise 被序列化成 `{}`，
 * 于是**任何自包 async 的探针都静默返回空对象**，看起来像「页面里什么都没量到」。
 */
let probeValue = null
if (probeExpr) {
  probeValue = await evaluate(
    `(() => { try { return (${probeExpr}) } catch (e) { return 'PROBE_ERROR ' + e.message } })()`
  )
}

const metrics = await evaluate(`JSON.stringify({
  viewport: { width: window.innerWidth, height: window.innerHeight, dpr: window.devicePixelRatio },
  media: {
    narrow: window.matchMedia('(max-width: 639px)').matches,
    coarse: window.matchMedia('(pointer: coarse)').matches,
    hover: window.matchMedia('(hover: hover)').matches,
    coarseAndBelow1024: window.matchMedia('(pointer: coarse) and (max-width: 1023px)').matches
  },
  mock: window.__MOCK__ ? { enabled: window.__MOCK__.enabled, scenario: window.__MOCK__.scenario, ready: window.__MOCK__.ready } : null,
  scrollWidth: document.documentElement.scrollWidth,
  clientWidth: document.documentElement.clientWidth,
  bodyScrollWidth: document.body.scrollWidth,
  overflow: document.documentElement.scrollWidth - document.documentElement.clientWidth,
  nodes: document.querySelectorAll('*').length,
  brand: (() => {
    const el = document.querySelector('header button span.font-semibold')
    if (!el) return null
    const r = el.getBoundingClientRect()
    return { text: el.textContent.trim(), width: Math.round(r.width), scrollWidth: el.scrollWidth, truncated: el.scrollWidth > el.clientWidth + 1 }
  })(),
  toolbar: (() => {
    const bar = document.querySelector('.app-list-toolbar__filters')?.parentElement
    if (!bar) return null
    const kids = Array.from(bar.children).map(el => {
      const r = el.getBoundingClientRect()
      return {
        tag: el.tagName,
        cls: String(el.className || '').slice(0, 60),
        x: Math.round(r.x),
        y: Math.round(r.y),
        w: Math.round(r.width),
        h: Math.round(r.height),
        text: (el.textContent || '').trim().slice(0, 18)
      }
    })
    return { barWidth: Math.round(bar.getBoundingClientRect().width), kids }
  })(),
  widest: Array.from(document.querySelectorAll('body *'))
    .map(el => ({ el, r: el.getBoundingClientRect() }))
    .filter(x => x.r.width > document.documentElement.clientWidth + 1)
    .slice(0, 5)
    .map(x => ({
      tag: x.el.tagName,
      cls: (x.el.className && x.el.className.baseVal !== undefined ? x.el.className.baseVal : String(x.el.className || '')).slice(0, 80),
      width: Math.round(x.r.width)
    })),
  probe: ${JSON.stringify(probeValue)}
})`)

if (requestLog.length > 0) {
  console.log(`requests (${requestLog.length}):`)
  for (const item of requestLog) {
    console.log('  ' + item.method + ' ' + item.url + (item.postData ? ' body=' + item.postData : ''))
  }
}

console.log(`saved ${out} (${width}x${height}${fullPage ? ' full' : ''}${desktop ? ' desktop' : ''}${coarse ? ' coarse' : ''})`)
if (metrics) {
  console.log('metrics:', metrics)
}

await fetch(`http://127.0.0.1:${port}/json/close/${target.id}`)
ws.close()
process.exit(0)
