import { describe, expect, it } from 'vitest'
import { readFileSync } from 'node:fs'
import { join } from 'node:path'

/**
 * 手机端「顶部语言」与「概览页密度」的守卫（0.20.0 真机走查后新增）。
 *
 * ## 为什么必须守它
 *
 * 这两条都**不会编译失败、也不会报错**，坏掉时只有「看着不一样」：
 *
 * - **动态区的吸顶条**：活动区三个子页曾各挂一条全局吸顶条（`text-lg` 的「动态」+
 *   一排标签），而其它手机页的标题是内容区里的大标题。两条标题并排 ⇒ 顶部像另一个产品。
 *   没有任何工具会告诉你「你多了一个页头」。
 * - **概览页的密度**：主机卡少两行、性能卡少一段、详情页少了容器列表，
 *   都不会报错——只是信息量悄悄掉回原样。
 *
 * ## 守的规则
 * ① `MobileNavigation.vue` 里不再有活动区的吸顶条（`mobile-tabs` / 活动区标题）；
 * ② 动态区的三个子页**都**挂了 `MobileActivityTabs`（漏一个 ⇒ 那个页进不去兄弟页）；
 * ③ 手机端主机卡给出「机器性能」与「Docker 情况」两行；
 * ④ 主机详情页的手机分支给出「机器性能 / Docker 情况 / 容器列表」三段。
 */

const SRC = join(process.cwd(), 'src')

function read(relativePath: string): string {
  return readFileSync(join(SRC, relativePath), 'utf8')
}

describe('手机端顶部语言统一', () => {
  it('全局页头不再渲染活动区的吸顶条', () => {
    const nav = read('layouts/MobileNavigation.vue')

    // 吸顶条的痕迹：`.mobile-tabs` 样式与「动态」标题（标题只准出现在底栏那一项里）
    expect(nav).not.toContain('mobile-tabs')
    expect(nav).not.toMatch(/<h1[^>]*>\s*\{\{\s*t\('mobile\.activity'\)\s*\}\}\s*<\/h1>/)
  })

  it('动态区三个子页都挂了活动标签', () => {
    const pages = [
      'views/NotificationsView.vue',
      'views/AuditLogsView.vue',
      'views/MobileRecentLogsView.vue'
    ]

    for (const page of pages) {
      const source = read(page)
      expect(source, page).toContain('MobileActivityTabs')
      expect(source, page).toContain('#below-heading')
    }
  })

  it('活动标签组件按权限过滤（审计要 audit.read）', () => {
    const tabs = read('components/common/MobileActivityTabs.vue')

    expect(tabs).toContain('mobileActivityTabs')
    expect(tabs).toContain('tab.permission')
  })
})

describe('概览页密度与主机详情页', () => {
  it('手机端主机卡给出机器性能与 Docker 情况两行', () => {
    const card = read('components/business/HostCard.vue')

    expect(card).toContain('mobile.hosts.performance')
    expect(card).toContain('mobile.hosts.docker')
    expect(card).toContain('performanceLabel')
    expect(card).toContain('dockerLabel')
  })

  it('主机详情页的手机分支给出性能 / Docker 情况 / 容器列表三段', () => {
    const dashboard = read('views/HostDashboardView.vue')

    expect(dashboard).toContain('mobile.hosts.performance')
    expect(dashboard).toContain('mobile.hosts.docker')
    // 容器列表：进容器详情 + 预览条数
    expect(dashboard).toContain('host-container-inspect')
    expect(dashboard).toContain('CONTAINER_PREVIEW_SIZE')
  })

  it('概览页的主机卡点进的是主机详情页', () => {
    const card = read('components/business/HostCard.vue')

    expect(card).toContain("name: 'host-dashboard'")
  })
})
