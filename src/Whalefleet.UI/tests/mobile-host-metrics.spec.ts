import { describe, expect, it } from 'vitest'
import { readFileSync } from 'node:fs'
import { join } from 'node:path'

/**
 * 宿主机指标的**手机端口径守卫**（0.20.0 移动端适配 · 批次 D1 / D2）。
 *
 * ## 为什么必须守它
 *
 * rebase 到 0.19 之后，手机端与桌面端的性能口径**分叉**了：
 *
 * - 手机状态页写着一句假话：「宿主机级 CPU / 内存 / 网络 **不支持**」——
 *   而 0.19 之后 Agent 与平台本地采集早已提供真实读数；
 * - 手机概览页只有静态规格（核数 / 内存总量），桌面却是真实读数 + 短趋势。
 *
 * 这两句都**不会编译失败、也不会报错**：
 * 「不支持」是普通词条，「概览页用哪个组件」也只是模板里的一行。
 * 坏掉时只有用户看得到——而看得到的方式是「这台机器采不到性能」这种**假信息**。
 *
 * ## 守的规则
 * ① **状态页**挂的是手机版指标列表（`MobileHostMetrics`），
 *    且不再出现「不支持 / 实时指标」这类占位文案；
 * ② **概览页**挂的是与桌面同源的 `HostPerformanceCards`，
 *    防止它退回「只有静态规格」的旧口径。
 *
 * ⚠️ 规则 ② **只管概览页**：手机状态页按 A1 用的是**手机版指标列表**，
 * 不是 `HostPerformanceCards`——两个页面各用各的形态是有意的
 * （状态页若也用卡片网格，手机上两个页面就成了复制品）。
 */

const SRC = join(process.cwd(), 'src')

function read(relativePath: string): string {
  return readFileSync(join(SRC, relativePath), 'utf8')
}

/**
 * 去掉注释再比对。
 *
 * ⚠️ 必须去注释：本文件自己就写着「不支持」这三个字，
 * 而守卫规则要检查的正是**模板与脚本**里还有没有那句占位文案。
 * 不去注释的话，规则会因为**本文件的注释**而失败。
 */
function stripComments(source: string): string {
  return source.replace(/<!--[\s\S]*?-->/g, '').replace(/\/\*[\s\S]*?\*\//g, '')
}

describe('手机端宿主机指标口径', () => {
  it('状态页挂的是手机版指标列表，且没有「不支持」占位', () => {
    const source = stripComments(read('views/HostStatusView.vue'))

    expect(source).toContain('MobileHostMetrics')

    // 占位文案的三种形态都不许回来
    expect(source).not.toContain('status.unsupported')
    expect(source).not.toContain('status.realtimeHint')
    expect(source).not.toContain('不支持')
  })

  it('概览页手机分支用与桌面同源的 HostPerformanceCards', () => {
    const source = read('views/HostDashboardView.vue')

    expect(source).toContain('HostPerformanceCards')
    // 降级判定用「有没有真实读数」，不是「状态是不是 ok」——
    // 「更新中断」时旧读数仍要显示，退回静态规格反而丢信息。
    expect(source).toContain('hasRealMetrics')
  })

  it('手机版指标列表与概览页都给出「为什么是 —」的出口', () => {
    const metrics = read('components/business/MobileHostMetrics.vue')
    const dashboard = read('views/HostDashboardView.vue')

    // 状态文案与桌面同源（`useHostMetricsStatus`），不另写一套
    expect(metrics).toContain('useHostMetricsStatus')
    expect(dashboard).toContain('useHostMetricsStatus')

    // 「配置帮助」入口：状态不正常时才出现
    expect(metrics).toContain('MetricsHelpLink')
    expect(dashboard).toContain('MetricsHelpLink')
  })

  it('「配置帮助」只挂在状态不正常的时候', () => {
    const link = read('components/business/MetricsHelpLink.vue')

    expect(link).toContain("metrics.state !== 'ok'")
    // `loading` 不算「不正常」：还在读的时候该等，不是该配置
    expect(link).toContain("metrics.state !== 'loading'")
    // 站内跳转，而不是开新标签页（手机上没有页脚需要留着）
    expect(link).toContain("name: 'host-metrics-help'")
  })

  it('反代配置在手机端有入口（同一个组件，与桌面同源）', () => {
    const container = read('views/ContainerInspectView.vue')
    const compose = read('views/ComposeDetailView.vue')

    expect(container).toContain('ReverseProxyDialog')
    expect(compose).toContain('ReverseProxyDialog')
  })
})
