import { describe, expect, it } from 'vitest'
import { readdirSync, readFileSync, statSync } from 'node:fs'
import { join, relative } from 'node:path'

/**
 * 行内动作按钮的**跨页一致性**守卫。
 *
 * ## 为什么单独守它
 * 行内动作按钮的外观分散在十来个页面里，而「长得一样」这件事**没有编译期保证**：
 * 每个页面各自写 `<IconActionButton>`，漏一个 `appearance="outlined"` 只是
 * 「那一行的按钮圆一点、小一点」——**不报错、不告警、测试也全绿**。
 *
 * 用户看到的是「镜像页是方框、卷页是圆点」这种对不上，
 * 而排查它要同时打开十几个文件。
 *
 * ## 守的规则
 * ① **行内动作必须用 `appearance="outlined"`**（方形描边）——
 *    批量动作（`show-label`）是工具条上的标准带框按钮，**不算行内动作**，
 *    它刻意长得不一样（见 `IconActionButton` 的注释）。
 * ② **prop 名必须是 `label` / `tone`**：写成 `:title` / `danger` 时它们会落成
 *    普通 attribute ⇒ **既没有 tooltip 也没有 `aria-label`**，
 *    且危险色不生效。而 `pnpm typecheck` 是空跑（见 AGENTS.md 陷阱 39），
 *    这个错误能一直藏着。
 * ③ **行内按钮不许用 `size="medium"`**：`outlined` 形态自己钉死 28px，
 *    `size` 对它无效——留着会让人以为尺寸还归 `size` 管。
 * ④ **表格行动作格里不许出现 `el-button`**（含文字按钮与裸图标按钮）——
 *    详见下面那条用例自己的说明。
 * ⑤ **「只有图标、没有文字」的 `el-button` 不许出现**，除非在例外表里登记过——
 *    详见下面「裸图标按钮」那条用例。
 */

/** 源码根目录。 */
const SRC_ROOT = join(process.cwd(), 'src')

/** 参与检查的目录（行内动作只出现在视图与业务组件里）。 */
const SCAN_DIRS = ['views', 'components/business']

/**
 * 「裸图标 `el-button`」的例外表（文件 → 允许的图标）。
 *
 * 只收**页面级**的图标按钮：刷新、显示列、面包屑导航。
 * 它们不在行内动作族里，因此不套 `IconActionButton` 的方形描边。
 *
 * ⚠️ **按「文件 + 图标」登记，不按图标名单列**：
 * 同一个 `i-carbon-renew`，在工具条里是页面级刷新（豁免），
 * 在行里就可能是行内动作（不豁免）。写成名单会把两处一起放过。
 */
const ICON_ONLY_BUTTON_EXCEPTIONS: Record<string, string[]> = {
  'views/ComposeDetailView.vue': ['i-carbon-renew'],
  'views/ComposesView.vue': ['i-carbon-renew'],
  'views/ContainersView.vue': ['i-carbon-renew', 'i-carbon-settings-adjust', 'i-carbon-column'],
  'views/HostsView.vue': ['i-carbon-renew', 'i-carbon-add-alt'],
  'views/ImagesView.vue': ['i-carbon-renew'],
  'views/NetworksView.vue': ['i-carbon-renew'],
  'views/VolumesView.vue': ['i-carbon-renew'],
  'components/business/FileBrowser.vue': ['i-carbon-arrow-up'],
  'components/business/HostHero.vue': ['i-carbon-renew'],
  // 「更多」下拉的触发器：它**必须**是根节点为单一元素的 `el-button`——
  // EP 的 `el-dropdown` 用 `ElOnlyChild` 取插槽第一个节点并挂 forwardRef 指令，
  // 组件是多根 fragment 时指令挂不上去 ⇒ **菜单永远点不开**（AGENTS.md 陷阱 56）。
  // 因此它不能是 `IconActionButton`，只能自己套同一份外观类名。
  'components/business/ContainerRowActions.vue': ['i-carbon-overflow-menu-horizontal']
}

/** 递归收集 `.vue` 文件。 */
function collectVueFiles(dir: string): string[] {
  const full = join(SRC_ROOT, dir)
  const out: string[] = []
  for (const entry of readdirSync(full)) {
    const path = join(full, entry)
    if (statSync(path).isDirectory()) out.push(...collectVueFiles(join(dir, entry)))
    else if (path.endsWith('.vue')) out.push(path)
  }
  return out
}

/**
 * 去掉 HTML 注释。
 *
 * ⚠️ **必须去掉**：注释里会写「与容器列表**同一套外观**（`appearance="outlined"`）」
 * 这类说明文字，不去掉就会被当成真的属性——断言会假绿。
 */
function stripComments(source: string): string {
  return source.replace(/<!--[\s\S]*?-->/g, '')
}

describe('行内动作按钮的跨页一致性', () => {
  const files = SCAN_DIRS.flatMap(collectVueFiles).sort()

  it('扫到了若干页面（防止路径写错导致空跑）', () => {
    expect(files.length).toBeGreaterThan(10)
  })

  /**
   * 表格**行动作格里不许出现 `el-button`**。
   *
   * ## 为什么单独守这一条
   * 上面三条规则只约束 `<IconActionButton>` **已经用到的地方**——
   * 而「这一页压根没用 IconActionButton，直接写了个 `<el-button text>删除</el-button>`」
   * 恰好完全绕开它们：页面上多出一行文字按钮，而三条断言全绿。
   *
   * 这正是全站推广时真实漏掉的形态：告警规则页 / 通知页 / 标签管理 / 会话管理 /
   * 文件浏览 / 网络详情用的是**文字按钮或裸图标**，行为与容器列表一致、
   * 外观却是另一套（没有描边框、高度 24px、悬停才显形），一排读起来像两种控件。
   *
   * ## 为什么是「不许出现」而不是「必须带某个 class」
   * 行动作格的唯一正解就是 `IconActionButton`（它自带 tooltip / `aria-label`、
   * 自绘 28px 描边）。直接写 `el-button` 时**没有任何属性组合**能长得和它一样
   * ——`text` 会清掉边框（`.el-button.is-text{border:0}`），
   * `plain` 走 EP 的中性色而不是我们的 token，`size` 又管不到 outlined 的尺寸。
   * 与其枚举「哪种写法算合格」，不如把入口收成一个。
   */
  it.each(files)('%s 的表格行动作格不用裸 el-button', (file) => {
    const source = stripComments(readFileSync(file, 'utf-8'))
    const violations: string[] = []

    // ⚠️ 先摘掉**自闭合**的列（`<el-table-column prop="x" />`）：
    // 它们没有 `</el-table-column>`，留着会让下面的非贪婪配对跨列吞内容，
    // 把「下一列里的按钮」算到「这一列」头上。
    const withoutSelfClosing = source.replace(/<el-table-column\b[^>]*?\/>/g, '')

    // 列不嵌套（本项目没有分组表头），因此非贪婪配对是安全的。
    const columnPattern = /<el-table-column\b([^>]*)>([\s\S]*?)<\/el-table-column>/g
    let column: RegExpExecArray | null
    while ((column = columnPattern.exec(withoutSelfClosing)) !== null) {
      const [, attrs, body] = column
      // 只看**行动作列**：判据是列头文案里带 `actions`（`common.actions` /
      // `container.col.actions` / `network.detail.actions`）。
      // ⚠️ 不能连「所有行插槽」一起禁：主机的**标签列**里有一个 `+` 按钮，
      // 它是单元格内容的一部分（紧跟在一排 tag chip 后面），不是行动作；
      // 把它换成 28px 方框反而会和旁边的 chip 对不齐。
      // 靠列头文案而不是「第几列」，是因为列会随权限增删前后移动。
      if (!/actions/i.test(attrs)) continue
      // 只看**行插槽**：表头插槽（`#header`）里放按钮是合法的（列设置、刷新等）。
      if (!/#default="\{ row[^"]*\}"/.test(body)) continue
      if (!/<el-button\b/.test(body)) continue

      const line = withoutSelfClosing.slice(0, column.index).split('\n').length
      violations.push(`第 ${line} 行起的行动作格里用了 el-button，应改用 IconActionButton`)
    }

    expect(violations).toEqual([])
  })

  it.each(files)('%s 的行内动作都用「方形描边」', (file) => {
    const source = stripComments(readFileSync(file, 'utf-8'))
    const violations: string[] = []

    // 匹配每个 <IconActionButton ... /> 标签
    const tagPattern = /<IconActionButton\b([\s\S]*?)(?:\/>|>)/g
    let match: RegExpExecArray | null
    while ((match = tagPattern.exec(source)) !== null) {
      const attrs = match[1]
      const line = source.slice(0, match.index).split('\n').length

      // 批量动作是**工具条上**的标准带框按钮（图标 + 文字），
      // 它刻意与行内动作长得不一样，不参与本规则。
      if (/\bshow-?label\b/.test(attrs)) continue

      if (!/appearance="outlined"/.test(attrs)) {
        violations.push(`第 ${line} 行：行内动作缺 appearance="outlined"`)
      }
    }

    expect(violations).toEqual([])
  })

  it.each(files)('%s 的行内按钮 prop 名是 label / tone，不是 title / danger', (file) => {
    const source = stripComments(readFileSync(file, 'utf-8'))
    const violations: string[] = []

    const tagPattern = /<IconActionButton\b([\s\S]*?)(?:\/>|>)/g
    let match: RegExpExecArray | null
    while ((match = tagPattern.exec(source)) !== null) {
      const attrs = match[1]
      const line = source.slice(0, match.index).split('\n').length

      // ⚠️ `:title` / `danger` 都不是组件的 prop ⇒ 落成普通 attribute
      // ⇒ 没有 tooltip、没有 aria-label、危险色不生效。
      if (/(^|\s):?title=/.test(attrs)) {
        violations.push(`第 ${line} 行：用了 title，应为 label`)
      }
      if (/(^|\s)danger(\s|=|$)/.test(attrs)) {
        violations.push(`第 ${line} 行：用了 danger，应为 tone="danger"`)
      }
    }

    expect(violations).toEqual([])
  })

  it.each(files)('%s 的行内按钮不用 size="medium"', (file) => {
    const source = stripComments(readFileSync(file, 'utf-8'))
    const violations: string[] = []

    const tagPattern = /<IconActionButton\b([\s\S]*?)(?:\/>|>)/g
    let match: RegExpExecArray | null
    while ((match = tagPattern.exec(source)) !== null) {
      const attrs = match[1]
      const line = source.slice(0, match.index).split('\n').length

      // ⚠️ `outlined` 形态自己钉死 28px（`row-action-style.ts` 里的 `!w-7 !h-7`），
      // `size` 对它**完全无效**——留着会让人以为尺寸还归 `size` 管，
      // 哪天把 `size` 改小就会以为「按钮变小了」，而实际没变。
      if (/\bsize="medium"/.test(attrs)) {
        violations.push(`第 ${line} 行：outlined 形态不该带 size="medium"`)
      }
    }

    expect(violations).toEqual([])
  })

  /**
   * 「只有图标、没有文字」的 `el-button` 不许出现在视图与业务组件里。
   *
   * ## 为什么单独守这一条
   * ①②③ 只管 `<IconActionButton>` **已经用到的地方**，
   * ④ 只管**表格行动作格**——而「压根没用 `IconActionButton`、
   * 直接写了个 `<el-button text><span class="i-carbon-trash-can"/></el-button>`」
   * 在**卡片行 / 表单行 / 列表行**里恰好把两条都绕过去了：
   * 它编译通过、测试全绿，只是在一排方框按钮旁边多出一个裸圆点。
   *
   * 0.16.0 全站推广时，这种形态在主机卡片、环境变量 / 端口 / 挂载编辑器、
   * 容器角色分配里各留了几处——**正是「实施到一半」的来源**：
   * 表格改完了，表格外面的行内动作没改。
   *
   * ## 判据
   * ① 按钮里有 Carbon 图标（`<span class="i-carbon-…">` 或 `icon="i-carbon-…"`）；
   * ② **没有可见文字**（没有 `{{ }}` 插值，去掉标签后也没有文字）；
   * ③ 该图标不在本页的例外表里。
   *
   * ## 例外表
   * 只收**页面级**的图标按钮（刷新 / 显示列 / 面包屑导航）——
   * 它们刻意与行内动作长得不一样，因此不进 `IconActionButton`。
   * 例外按「文件 + 图标」列，**不按图标名单列**：同一个 `i-carbon-renew`，
   * 在工具条里是页面级刷新，在行里就可能是行内动作。
   */
  it.each(files)('%s 的裸图标按钮只用 IconActionButton（页面级图标按钮须登记例外）', (file) => {
    const source = stripComments(readFileSync(file, 'utf-8'))
    const violations: string[] = []

    // 空态（EmptyState）里的按钮是「重试 / 清除筛选」这类状态区按钮，
    // 不属于行内动作族：从扫描范围里摘掉。
    const scanned = source.replace(/<EmptyState[\s\S]*?<\/EmptyState>/g, '<EmptyState />')

    const buttonPattern = /<el-button\b([^>]*)>([\s\S]*?)<\/el-button>/g
    let match: RegExpExecArray | null
    while ((match = buttonPattern.exec(scanned)) !== null) {
      const attrs = match[1]
      const inner = match[2]
      const line = scanned.slice(0, match.index).split('\n').length

      // ① 图标：内容里的 `i-carbon-…`，或 `icon="i-carbon-…"` 属性
      const icons = new Set<string>()
      for (const m of inner.matchAll(/i-carbon-[a-z0-9-]+/g)) icons.add(m[0])
      for (const m of attrs.matchAll(/icon="(i-carbon-[a-z0-9-]+)"/g)) icons.add(m[1])
      if (icons.size === 0) continue

      // ② 有没有可见文字：插值或去掉标签后的残留文字
      const residue = inner
        .replace(/<[^>]*>/g, '')
        .replace(/\{\{[\s\S]*?\}\}/g, '')
        .trim()
      if (residue.length > 0 || /\{\{/.test(inner)) continue

      const key = relative(SRC_ROOT, file).replace(/\\/g, '/')
      const allowed = ICON_ONLY_BUTTON_EXCEPTIONS[key] ?? []
      const offenders = [...icons].filter((icon) => !allowed.includes(icon))
      if (offenders.length > 0) {
        violations.push(
          `第 ${line} 行：裸图标按钮（${offenders.join('、')}）应改用 IconActionButton，` +
            `或把它登记进 ICON_ONLY_BUTTON_EXCEPTIONS`
        )
      }
    }

    expect(violations).toEqual([])
  })
})
