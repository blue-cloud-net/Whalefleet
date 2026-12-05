import { inject, onBeforeUnmount, provide, shallowRef, watch, watchEffect, type InjectionKey, type Ref } from 'vue'
import { inspectContainer } from '@/api/container'
import type { ContainerHealthStatus } from '@/types/api'

/**
 * 容器详情页的**共享上下文**（0.20.0 移动端适配）。
 *
 * 这里放两样东西：
 *
 * 1. **身份**（名称 / 镜像 / 状态 / 有效权限）——详情壳的页头与各子页面都要用，
 *    而它们之间只差一次 `inspect` 请求：各自查一次就是两份状态可能不一致。
 * 2. **手机端动作注册表**——手机端没有常驻动作按钮行，页头只有一个「⋯」菜单；
 *    菜单里的条目由**当前子页面**登记（详情页登记生命周期动作，日志页登记下载 / 刷新），
 *    壳只负责渲染。动作与实现放在一起（子页面），壳不重复实现一遍。
 *
 * ## 为什么两者放在同一个文件
 * 它们共享同一条「详情页上下文」的生命周期（同一个容器、同一份权限），
 * 而且**契约必须与它的宿主放在一起**——拆成两个文件时，
 * provide 的一端与 inject 的一端迟早会对不上（而这种错不会报错，只是菜单空着）。
 */

/** 容器的身份信息（详情壳页头与各子页面共用）。 */
export interface ContainerIdentity {
  /** 容器名 */
  name: string
  /** 镜像名 */
  image: string
  /** 有效权限（容器作用域；全局权限不在其中） */
  effectivePermissions: string[]
  /** Docker 原始状态文本，如 `running` / `exited` */
  status: string
  /** 健康检查状态 */
  health: ContainerHealthStatus
}

/**
 * 读取容器身份。
 *
 * @param hostId 主机标识（主机名）。
 * @param containerId 容器标识。
 * @param enabled 是否真的去查。桌面端不需要壳的身份（详情页自己有完整的 `detail`），
 *   关掉即省掉一次请求。
 */
export function useContainerIdentity(
  hostId: Ref<string>,
  containerId: Ref<string>,
  enabled: Readonly<Ref<boolean>> = shallowRef(true)
) {
  const identity = shallowRef<ContainerIdentity | null>(null)

  watch([hostId, containerId, enabled], async ([host, id, activeView], _, onCleanup) => {
    identity.value = null
    if (!host || !id || !activeView) return

    let active = true
    onCleanup(() => { active = false })

    try {
      const result = await inspectContainer(host, id)
      // ⚠️ **过期响应隔离**：换了主机 / 容器后，先到的那个响应必须被丢弃——
      // 否则会出现「页头写着上一个容器的名字」。
      if (!active) return
      identity.value = {
        name: result.name,
        image: result.image,
        effectivePermissions: result.effectivePermissions,
        status: result.state.status,
        health: result.state.healthStatus
      }
    } catch {
      // 日志和文件可独立加载。
    }
  }, { immediate: true })

  return identity
}

/**
 * 详情页的动作项（手机端收进页头「⋯」菜单）。
 *
 * ⚠️ **必须带文字**：纯图标的菜单项在手机上没法读（图标要靠猜）。
 */
export interface ContainerDetailAction {
  /** 菜单项文字 */
  label: string
  /** 执行动作 */
  run: () => void | Promise<void>
  /** 禁用（置灰但仍可读） */
  disabled?: boolean
  /** 禁用原因（菜单项右侧的小字） */
  disabledReason?: string
  /** 危险动作（删除等）：文字与图标转 `--status-down` */
  danger?: boolean
  /** 菜单项图标（Carbon 类名，如 `i-carbon-trash-can`） */
  icon?: string
  /** 与上一项之间加分隔线 */
  divided?: boolean
}

/**
 * 动作注册表：子页面登记自己的动作，详情壳负责渲染。
 *
 * ⚠️ **登记带 owner**：切换标签时新旧子页面会交替挂载 / 卸载，
 * 而「后挂载的先卸载」并不保证（Vue 的卸载顺序不保证与挂载顺序相反）。
 * 不带 owner 的话，先离开的页面会把后登记的动作一起清空——菜单就空了。
 */
export interface ContainerDetailActionSlot {
  /** 当前登记的动作 */
  readonly actions: Ref<ContainerDetailAction[]>
  /** 登记（覆盖式） */
  set(owner: symbol, actions: ContainerDetailAction[]): void
  /** 清空（只清属于自己的那一份） */
  clear(owner: symbol): void
}

/** 动作注册表的注入键。 */
export const containerDetailActionSlotKey: InjectionKey<ContainerDetailActionSlot> =
  Symbol('containerDetailActionSlot')

/**
 * 详情壳：创建并提供动作注册表。
 *
 * ⚠️ 必须在 `setup` 里调用（`provide` 只在组件初始化期间有效）。
 */
export function provideContainerDetailActions(): ContainerDetailActionSlot {
  const actions = shallowRef<ContainerDetailAction[]>([])
  let owner: symbol | null = null

  const slot: ContainerDetailActionSlot = {
    actions,
    set(nextOwner, list) {
      owner = nextOwner
      actions.value = list
    },
    clear(nextOwner) {
      if (owner !== nextOwner) return
      owner = null
      actions.value = []
    }
  }

  provide(containerDetailActionSlotKey, slot)

  return slot
}

/**
 * 子页面：拿到动作注册表。
 *
 * @returns 不在详情壳里时返回 `null`（此时没有「⋯」菜单可登记）。
 */
export function useContainerDetailActions(): ContainerDetailActionSlot | null {
  return inject(containerDetailActionSlotKey, null)
}

/**
 * 子页面：把自己的动作登记到详情壳的「⋯」菜单。
 *
 * 动作列表是响应式的——容器的状态或权限一变，菜单里的置灰与禁用原因跟着变。
 * 组件卸载时自动取消登记。
 *
 * @param actions 动作列表。
 */
export function useRegisterContainerDetailActions(
  actions: Readonly<Ref<ContainerDetailAction[]>>
): void {
  const slot = useContainerDetailActions()
  if (!slot) return

  const owner = Symbol('containerDetailActions')

  watchEffect(() => {
    slot.set(owner, actions.value)
  })

  onBeforeUnmount(() => slot.clear(owner))
}
