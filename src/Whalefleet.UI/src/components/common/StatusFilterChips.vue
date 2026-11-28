<script setup lang="ts">
/**
 * 状态筛选 chips（控制台改版）。
 *
 * 一排带计数的药丸，点一下就切到那一档。
 *
 * ## 为什么把「状态下拉」换成 chips
 *
 * 下拉框把「当前是哪一档」和「有哪些档」藏在一层折叠里：
 * 想看「失败」有几个，得先点开下拉才知道那个选项存在。
 * 而这一页最重要的判断恰恰是**「有多少个不正常的」**——
 * 把四档和它们的数字并排摆出来，那个数字才第一次被看见。
 *
 * ## 为什么计数必须在药丸上而不是别处
 *
 * 计数是**分面**的：它统计的是「状态筛选之前」的集合，
 * 因此点「运行中」之后，其余三档的数字仍然在（否则筛选条就失去了对照意义）。
 * 数字与药丸在一处，用户才会把两者读成「同一批容器的四种切法」。
 *
 * ## 为什么组件本身**不含业务判断**
 *
 * 它只负责「画一排药丸、点哪个把哪个写回 v-model」：
 * - 档位有哪些、文案是什么、数字是多少 → **调用方给**（`items`）；
 * - 「失败」怎么判定 → 后端的契约，不是组件的事。
 *
 * 组件因此可以脱离容器列表页复用（镜像、卷页将来也能用）。
 *
 * ## `active` 与 `v-model` 必须**同源**
 *
 * `items[].active` 决定药丸的高亮，`v-model` 是当前档位。
 * 两者若由不同来源派生，就会出现「高亮的那一档和实际筛选的那一档不是同一个」——
 * 而那种错看起来完全正常（药丸高亮是对的，列表也是对的，只有两者对不上），
 * 几乎不可能靠点几下发现。因此调用方必须用**同一个值**派生两者。
 */
export interface StatusChipItem {
  /** 档位标识（与后端 `ContainerStateFilter` 一致） */
  key: string
  /** 显示文案（调用方翻译好传进来——组件不引 i18n，也不想知道档位的含义） */
  label: string
  /** 该档的数量 */
  count: number
  /** 是否是当前选中的那一档 */
  active: boolean
}

defineProps<{
  /** 药丸列表（顺序即显示顺序） */
  items: StatusChipItem[]
}>()

/** 当前选中的档位；点击某个药丸即写入它的 `key`。 */
const model = defineModel<string>({ required: true })
</script>

<template>
  <!--
    `role="group"`：这是一组互斥的筛选按钮，不是一个导航或一个菜单。
    `flex-wrap`：窄屏上药丸换行，而不是把整行撑出横向滚动条。
  -->
  <div class="flex flex-wrap items-center gap-1.5" role="group">
    <button
      v-for="item in items"
      :key="item.key"
      type="button"
      class="app-chip cursor-pointer"
      :class="
        item.active
          ? 'bg-brand-50 text-brand-600 ring-brand-300 font-medium dark:bg-brand-500/15 dark:text-brand-400 dark:ring-brand-500/40'
          : 'bg-surface-sunken text-content-muted ring-line-subtle hover:bg-surface-hover hover:text-content-strong'
      "
      :aria-pressed="item.active"
      @click="model = item.key"
    >
      <span>{{ item.label }}</span>

      <!--
        计数用等宽数字（`app-tabular`）：药丸里的数字要能上下对齐，
        否则「12」和「8」宽度不同，一排药丸看着是歪的。
      -->
      <span class="app-tabular opacity-80">{{ item.count }}</span>
    </button>
  </div>
</template>
