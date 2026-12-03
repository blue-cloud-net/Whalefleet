import type {
  ContainerImageUpdateReason,
  ContainerImageUpdateResult,
  ContainerImageUpdateState
} from '@/types/api'

/**
 * 容器镜像更新的「图标 + 语义 + 文案」描述（0.15.0）。
 *
 * ## 为什么是图标而不是一段文字
 * 镜像更新是**每个容器都要回答的问题**，写成一列文字会把整张表撑宽 160px，
 * 而绝大多数容器的答案都是「已是最新」——一列重复的绿字既占地方又不提供信息。
 * 图标把答案压成一个 16px 的标记，扫一眼就能看出「哪几个不一样」。
 *
 * ## 五档而不是三档
 * 「查不到」必须与「检查失败」分开：
 * - `undeterminable`（查不到）：镜像固定在摘要上、本地镜像没有仓库摘要、
 *   仓库要认证或不可达——**这不是错误**，换个方式才能判定。
 * - `failed`（检查失败）：检查本身出错。
 * 合成一档的后果是列表上出现一片红色，用户从此不再信任这个标记——
 * 而它恰恰是唯一能提示「该处理了」的信号。
 *
 * ## 本文件只返回 i18n key
 * 文案不进这里：同一个含义会出现在列表、页头汇总、抽屉、详情页四处，
 * 把文案写死在这四处必然漏改一处的语言版本。返回 key 让词条表成为唯一出处。
 */

/** 语义色调，与 `StatusBadge` 共用同一套（ok / warn / idle / down）。 */
export type ImageUpdateTone = 'ok' | 'warn' | 'idle' | 'down'

/** 一个状态的完整描述。 */
export interface ImageUpdateDescriptor {
  /** 状态图标（Carbon 类名）。 */
  icon: string
  /** 语义色调。 */
  tone: ImageUpdateTone
  /** 主文案 i18n key（列表徽标、抽屉表格里显示的那一句）。 */
  labelKey: string
  /** 说明文案 i18n key；带 `{reason}` 占位。 */
  hintKey: string
  /** 说明里要不要带原因——只有「查不到 / 出错」两档需要。 */
  withReason: boolean
  /** 是否表示「有可用更新」。页头汇总与抽屉的批量动作只数它。 */
  actionable: boolean
}

/** 五档状态的描述表。 */
const DESCRIPTORS: Record<ContainerImageUpdateState, ImageUpdateDescriptor> = {
  unchecked: {
    icon: 'i-carbon-circle-dash',
    tone: 'idle',
    labelKey: 'container.imageUpdate.unchecked',
    hintKey: 'container.imageUpdate.hint.unchecked',
    withReason: false,
    actionable: false
  },
  current: {
    icon: 'i-carbon-checkmark-outline',
    tone: 'ok',
    labelKey: 'container.imageUpdate.current',
    hintKey: 'container.imageUpdate.hint.current',
    withReason: false,
    actionable: false
  },
  available: {
    icon: 'i-carbon-warning-alt',
    tone: 'warn',
    labelKey: 'container.imageUpdate.available',
    hintKey: 'container.imageUpdate.hint.available',
    withReason: false,
    actionable: true
  },
  undeterminable: {
    icon: 'i-carbon-subtract',
    tone: 'idle',
    labelKey: 'container.imageUpdate.undeterminable',
    hintKey: 'container.imageUpdate.hint.undeterminable',
    withReason: true,
    actionable: false
  },
  failed: {
    icon: 'i-carbon-error',
    tone: 'down',
    labelKey: 'container.imageUpdate.failed',
    hintKey: 'container.imageUpdate.hint.failed',
    withReason: true,
    actionable: false
  }
}

/**
 * 未知状态兜底成「未检查」——宁可少提示，也不要显示一个看不懂的图标。
 *
 * `reason` 不参与描述本身（原因只出现在说明文案里），
 * 但保留这个形参是为了让调用点读起来是「把结论整份传进来」，
 * 不用在模板里再解一次结构。
 */
export function describeImageUpdateState(
  state: ContainerImageUpdateState | null | undefined
): ImageUpdateDescriptor {
  return DESCRIPTORS[state ?? 'unchecked'] ?? DESCRIPTORS.unchecked
}

/** 原因 → i18n key。未知原因回退到 `none`，不显示原始英文短语。 */
export function imageUpdateReasonKey(reason: ContainerImageUpdateReason | null | undefined): string {
  const keys: Record<ContainerImageUpdateReason, string> = {
    none: 'container.imageUpdate.reason.none',
    'digest-pinned': 'container.imageUpdate.reason.digestPinned',
    'no-repo-digest': 'container.imageUpdate.reason.noRepoDigest',
    'no-image-reference': 'container.imageUpdate.reason.noImageReference',
    'registry-not-found': 'container.imageUpdate.reason.registryNotFound',
    'registry-unauthorized': 'container.imageUpdate.reason.registryUnauthorized',
    'registry-rate-limited': 'container.imageUpdate.reason.registryRateLimited',
    'registry-unreachable': 'container.imageUpdate.reason.registryUnreachable',
    'probe-failed': 'container.imageUpdate.reason.probeFailed'
  }

  return keys[reason ?? 'none'] ?? keys.none
}

/** 各档状态的计数。 */
export interface ImageUpdateSummary {
  total: number
  unchecked: number
  current: number
  available: number
  undeterminable: number
  failed: number
}

/**
 * 更新中心的一行：容器 + 它的更新结论。
 *
 * 结论是「按容器」而不是「按行」的——它跟着**镜像**走，
 * 而一个镜像可能被好几个容器共用（同一个 tag 起三份），
 * 因此结论按容器 ID 存，名字只是附带的显示信息。
 */
export interface ImageUpdateRow {
  /** 容器 ID。 */
  id: string
  /** 容器名。 */
  name: string
  /** 容器用的镜像引用。 */
  image: string
  /** 该容器的更新结论。 */
  result: ContainerImageUpdateResult
}

/** 汇总一批检查结果。 */
export function summarizeImageUpdates(results: ContainerImageUpdateResult[]): ImageUpdateSummary {
  const summary: ImageUpdateSummary = {
    total: results.length,
    unchecked: 0,
    current: 0,
    available: 0,
    undeterminable: 0,
    failed: 0
  }

  for (const result of results) {
    if (result.state === 'current') summary.current += 1
    else if (result.state === 'available') summary.available += 1
    else if (result.state === 'undeterminable') summary.undeterminable += 1
    else if (result.state === 'failed') summary.failed += 1
    else summary.unchecked += 1
  }

  return summary
}

/**
 * 摘要短形态：`sha256:1a2b3c4d…` → `sha256:1a2b3c4d`。
 *
 * 完整的 64 位摘要在界面上没法读，而两个摘要的**前缀不同**就足以让人
 * 判断「本地与远端不是同一个」。
 */
export function shortDigest(digest: string | null | undefined): string {
  if (!digest) return ''
  const separator = digest.indexOf(':')
  if (separator < 0) return digest.slice(0, 12)
  return `${digest.slice(0, separator + 1)}${digest.slice(separator + 1, separator + 13)}`
}
