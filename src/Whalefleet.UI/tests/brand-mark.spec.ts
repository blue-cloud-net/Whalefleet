import { describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import { readFileSync } from 'node:fs'

import BrandMark from '../src/components/common/BrandMark.vue'

const fileUrl = (rel: string) => new URL(rel, import.meta.url)
const read = (rel: string) => readFileSync(fileUrl(rel), 'utf8')
const stripComments = (src: string) => src.replace(/<!--[\s\S]*?-->/g, '')

describe('I-3 品牌标', () => {
  it('顶栏和登录页使用与 favicon 相同的图片', () => {
    const mark = mount(BrandMark).get('img')
    expect(mark.attributes('src')).toBe(`${import.meta.env.BASE_URL}favicon.png`)
    expect(mark.attributes('alt')).toBe('')
    expect(mark.attributes('width')).toBe('24')
    expect(mark.attributes('height')).toBe('24')
    const largeMark = mount(BrandMark, { props: { size: 32 } }).get('img')
    expect(largeMark.attributes('width')).toBe('32')
    expect(largeMark.attributes('height')).toBe('32')
    expect(read('../index.html')).toContain('type="image/png" href="/favicon.png"')
  })

  it('前端图片与 I-3 原图一致，中英文 README 引用该原图', () => {
    const source = 'docs/brand/candidates/brand-I-3.png'
    const original = readFileSync(fileUrl(`../../../${source}`))
    const favicon = readFileSync(fileUrl('../public/favicon.png'))
    expect(favicon.equals(original)).toBe(true)

    for (const file of ['README.md', 'README.zh-CN.md']) {
      expect(read(`../../../${file}`)).toContain(`src="${source}"`)
    }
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
