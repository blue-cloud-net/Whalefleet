import { describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import { fileURLToPath } from 'node:url'
import { readFileSync } from 'node:fs'

import BrandMark from '../src/components/common/BrandMark.vue'
import {
  BRAND_BADGE_PATH,
  BRAND_VIEWBOX,
  BRAND_WHALE_PATH,
  BRAND_W_PATH
} from '../src/utils/brand-mark'

/**
 * 品牌标守卫。
 *
 * ## 为什么要有这个文件
 * 品牌资产有三个「会静默坏掉」的地方：
 *
 * 1. **底板颜色写死** → 切主题（蓝/绿/紫）时徽章不跟着变。
 *    症状很轻：界面没报错，只是徽章永远是蓝的，只有切到绿色主题时
 *    才看得出来「它不属于这个主题」。
 * 2. **W 从镂空退化成实心色块** → 底色换主题色时 W 还是旧色，
 *    变成「蓝底 + 深蓝 W」，在 24px 下几乎看不见 W。
 * 3. **资源图标被误伤** → 换品牌时顺手把 `i-carbon-cube` 全局替换掉，
 *    容器列表的图标也一起没了。
 *
 * 这三件事都不会让构建失败，所以必须有守卫。
 */

const read = (rel: string) =>
  readFileSync(fileURLToPath(new URL(rel, import.meta.url)), 'utf8')

/**
 * 去掉 HTML 注释后再比对。
 * 注释里提到 `i-carbon-cube` 是允许的（那是给人看的说明文字），
 * 真正要拦的是**模板里把它当类名用**。
 */
const stripComments = (src: string) => src.replace(/<!--[\s\S]*?-->/g, '')

describe('BrandMark 组件', () => {
  it('渲染出带 viewBox 的正方形 svg', () => {
    const wrapper = mount(BrandMark)
    const svg = wrapper.find('svg')
    expect(svg.exists()).toBe(true)
    expect(svg.attributes('viewBox')).toBe(BRAND_VIEWBOX)
    // 视口必须是正方形（硬要求：能放进系统桌面图标那种方框）
    const [, , w, h] = BRAND_VIEWBOX.split(' ').map(Number)
    expect(w).toBe(h)
  })

  it('默认 24px（顶栏），可显式指定尺寸', () => {
    expect(mount(BrandMark).attributes('width')).toBe('24')
    expect(mount(BrandMark).attributes('height')).toBe('24')
    const big = mount(BrandMark, { props: { size: 32 } })
    expect(big.attributes('width')).toBe('32')
    expect(big.attributes('height')).toBe('32')
  })

  it('底板用 currentColor —— 才能跟随主题色', () => {
    const paths = mount(BrandMark).findAll('path')
    expect(paths).toHaveLength(2)
    expect(paths[0].attributes('d')).toBe(BRAND_BADGE_PATH)
    expect(paths[0].attributes('fill')).toBe('currentColor')
    // 主题令牌由 .text-brand-500 落到 color 上，currentColor 才能取到
    expect(mount(BrandMark).classes()).toContain('text-brand-500')
  })

  it('体内 W 是镂空（evenodd + W 作为第二个子路径），不是实心色块', () => {
    const whale = mount(BrandMark).findAll('path')[1]
    expect(whale.attributes('fill')).toBe('#ffffff')
    expect(whale.attributes('fill-rule')).toBe('evenodd')
    const d = whale.attributes('d') ?? ''
    expect(d).toContain(BRAND_WHALE_PATH)
    expect(d).toContain(BRAND_W_PATH)
  })

  it('界面内的品牌标不写死品牌色（写死就跟随不了主题）', () => {
    const html = mount(BrandMark).html()
    expect(html).not.toMatch(/#245B99/i)
    expect(html).not.toMatch(/#4FA3FF/i)
  })
})

describe('品牌标几何数据', () => {
  it('三条路径都是合法闭合 path，且没有 NaN', () => {
    for (const p of [BRAND_BADGE_PATH, BRAND_WHALE_PATH, BRAND_W_PATH]) {
      expect(p.length).toBeGreaterThan(0)
      expect(p.startsWith('M')).toBe(true)
      expect(p.endsWith('Z')).toBe(true)
      expect(p).not.toContain('NaN')
      expect(p).not.toContain('undefined')
    }
  })

  it('徽章铺满视口（正方形，贴合桌面图标惯例）', () => {
    const nums = BRAND_BADGE_PATH.match(/-?\d+(\.\d+)?/g)!.map(Number)
    expect(Math.min(...nums)).toBeGreaterThanOrEqual(0)
    expect(Math.max(...nums)).toBeLessThanOrEqual(32)
  })
})

describe('favicon.svg', () => {
  const favicon = read('../public/favicon.svg')

  it('是正方形视口', () => {
    expect(favicon).toContain(`viewBox="${BRAND_VIEWBOX}"`)
  })

  it('用定稿的 J2 渐变配色', () => {
    expect(favicon).toContain('#245B99')
    expect(favicon).toContain('#4FA3FF')
    expect(favicon).toContain('linearGradient')
  })

  it('与组件共用同一份几何数据（两边不许漂移）', () => {
    expect(favicon).toContain(BRAND_BADGE_PATH)
    expect(favicon).toContain(BRAND_WHALE_PATH)
    expect(favicon).toContain(BRAND_W_PATH)
  })

  it('W 同样是镂空', () => {
    expect(favicon).toContain('fill-rule="evenodd"')
  })
})

describe('docs/brand/logo.svg（文档用静态版）', () => {
  const logo = read('../../../docs/brand/logo.svg')

  it('与组件共用同一份几何数据（文档与界面不许漂移）', () => {
    expect(logo).toContain(BRAND_BADGE_PATH)
    expect(logo).toContain(BRAND_WHALE_PATH)
    expect(logo).toContain(BRAND_W_PATH)
  })

  it('是正方形视口，且用定稿的 J2 渐变配色', () => {
    expect(logo).toContain(`viewBox="${BRAND_VIEWBOX}"`)
    expect(logo).toContain('linearGradient')
    expect(logo).toContain('#245B99')
    expect(logo).toContain('#4FA3FF')
  })

  it('W 同样是镂空', () => {
    expect(logo).toContain('fill-rule="evenodd"')
  })
})

describe('品牌位接入', () => {
  it('顶栏与登录页不再把立方体当产品图标', () => {
    for (const file of ['../src/layouts/AppLayout.vue', '../src/views/LoginView.vue']) {
      const src = stripComments(read(file))
      expect(src, file).not.toContain('i-carbon-cube')
      expect(src, file).toContain('BrandMark')
    }
  })

  it('资源位（容器等）的立方体图标保持不变', () => {
    const protectedFiles = [
      '../src/router/index.ts',
      '../src/utils/commands.ts',
      '../src/views/ContainersView.vue',
      '../src/views/ContainerInspectView.vue',
      '../src/views/ContainerLogsView.vue',
      '../src/views/HostDashboardView.vue',
      '../src/views/ComposeDetailView.vue',
      '../src/components/business/HostCard.vue'
    ]
    for (const file of protectedFiles) {
      expect(read(file), file).toContain('i-carbon-cube')
    }
    // UnoCSS safelist 里的图标名也要留着，否则被 purge 掉
    expect(read('../uno.config.ts')).toContain("'i-carbon-cube'")
  })
})
