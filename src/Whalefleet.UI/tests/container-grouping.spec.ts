import { describe, expect, it } from 'vitest'
import { groupContainers } from '../src/utils/container-grouping'

/**
 * 容器列表的**按项目分组**。
 *
 * 这组逻辑决定「组行上那个数字说的是谁」——
 * 而组摘要一旦说错，用户会照着它去操作一批并不存在的容器。
 * 因此这里守三件事：
 * ① 独立容器不能被吞掉；
 * ② 组摘要优先用服务端给的跨页计数；
 * ③ 组序稳定（不随容器启停跳动）。
 */

/** 造一行容器（只需要分组用得到的字段）。 */
function row(
  id: string,
  composeProject: string | null,
  state = 'running'
): { id: string; composeProject: string | null; state: string } {
  return { id, composeProject, state }
}

describe('groupContainers', () => {
  it('列表视图下不分组，全部平铺', () => {
    const rows = [row('a', 'shop'), row('b', 'blog'), row('c', null)]

    const result = groupContainers(rows, 'list')

    expect(result.groups).toHaveLength(0)
    expect(result.standalone.map((item) => item.id)).toEqual(['a', 'b', 'c'])
  })

  it('分组视图：按项目分出组，独立容器单列', () => {
    const rows = [
      row('a1', 'shop'),
      row('a2', 'shop'),
      row('b1', 'blog'),
      row('c1', null)
    ]

    const result = groupContainers(rows, 'group')

    expect(result.standalone.map((item) => item.id)).toEqual(['c1'])
    expect(result.groups.map((group) => group.project)).toEqual(['blog', 'shop'])

    const shop = result.groups.find((group) => group.project === 'shop')
    expect(shop?.children.map((item) => item.id)).toEqual(['a1', 'a2'])
    expect(shop?.key).toBe('shop')
  })

  it('空白项目名等同「没有项目」，不会凭空多出一个空名组', () => {
    const rows = [row('a', '   '), row('b', ''), row('c', null)]

    const result = groupContainers(rows, 'group')

    expect(result.groups).toHaveLength(0)
    expect(result.standalone).toHaveLength(3)
  })

  it('组摘要优先用服务端的按项目计数（跨页真实）', () => {
    // 本页只有该项目的 2 个容器，服务端说它其实有 5 个、其中 3 个在跑。
    // 若按本页统计，组行会显示「2 of 2 running」——一个看着正常、实则误导的数字。
    const rows = [row('a1', 'shop'), row('a2', 'shop')]

    const result = groupContainers(rows, 'group', {
      shop: { total: 5, running: 3 }
    })

    const shop = result.groups[0]
    expect(shop?.total).toBe(5)
    expect(shop?.running).toBe(3)
    // 子行仍然是本页的那两个
    expect(shop?.children).toHaveLength(2)
  })

  it('服务端没给这个项目时回落到本页统计', () => {
    const rows = [row('a1', 'shop'), row('a2', 'shop', 'exited')]

    const result = groupContainers(rows, 'group', { blog: { total: 1, running: 1 } })

    const shop = result.groups[0]
    expect(shop?.total).toBe(2)
    expect(shop?.running).toBe(1)
  })

  it('运行数含已暂停与重启中（运行类）', () => {
    const rows = [
      row('a1', 'shop', 'running'),
      row('a2', 'shop', 'paused'),
      row('a3', 'shop', 'restarting'),
      row('a4', 'shop', 'exited')
    ]

    const result = groupContainers(rows, 'group')

    expect(result.groups[0].running).toBe(3)
    expect(result.groups[0].total).toBe(4)
  })

  it('组序按项目名字典序（不随容器启停跳动）', () => {
    const rows = [row('a', 'zoo'), row('b', 'alpha'), row('c', 'mid')]

    const result = groupContainers(rows, 'group')

    expect(result.groups.map((group) => group.project)).toEqual(['alpha', 'mid', 'zoo'])
  })

  it('空列表给出空结果，不报错', () => {
    const result = groupContainers([], 'group')

    expect(result.standalone).toEqual([])
    expect(result.groups).toEqual([])
  })
})
