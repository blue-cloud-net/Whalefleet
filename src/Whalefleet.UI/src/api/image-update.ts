import { request } from '@/api'
import type {
  ContainerImageUpdateApplyResult,
  ContainerImageUpdateResult,
  ImageUpdateCheckResult,
  ImageUpdateMode,
  ImageUpdatePolicy
} from '@/types/api'

/**
 * 镜像自动更新策略端点（0.15.0，**主机作用域**）。
 *
 * 路径：`/api/v1/hosts/{hostId}/images/update-policies/*`。
 * 读用 `image.read`，写用 `image.write`（「立即检查」也算写：
 * `auto` 模式下它会真的拉镜像并重建容器）。
 *
 * ## 界面上的三条判据
 * - `state` 有**五档**，其中 `unknown` 与 `up-to-date` 必须分开展示：
 *   前者是「还没查过」（显示 —），后者是「查过、确实是最新的」。
 * - `baselineDigest` 为 `null` 表示**尚未建立基线**，此时不该报警——
 *   刚加上的策略一次都没查过，而首次检查只建立基线。
 * - 检查失败返回 **200**，原因在 `state=failed` + `message` 里。所以不要靠
 *   状态码判断成败，要看 `state`。
 */

/** 列出某台主机的全部策略。 */
export function listImageUpdatePolicies(hostId: string): Promise<ImageUpdatePolicy[]> {
  return request<ImageUpdatePolicy[]>({
    url: `/api/v1/hosts/${hostId}/images/update-policies/list`,
    method: 'post'
  })
}

/**
 * 新增策略。
 *
 * `reference` 省略标签时后端补 `latest`；**摘要引用（`repo@sha256:…`）会被拒绝**——
 * 摘要永不变化，跟踪它等于永远「已是最新」，属于误配置。
 */
export function createImageUpdatePolicy(
  hostId: string,
  payload: { reference: string; mode?: ImageUpdateMode; enabled?: boolean }
): Promise<ImageUpdatePolicy> {
  return request<ImageUpdatePolicy>({
    url: `/api/v1/hosts/${hostId}/images/update-policies/create`,
    method: 'post',
    data: payload
  })
}

/**
 * 修改策略的执行模式与启用状态。
 *
 * ⚠️ **镜像引用不可改**：改引用等于换一条策略（历史结论与基线摘要都失去意义）。
 * 要换镜像请删掉旧策略再新建，这样审计里能清楚看到「换过镜像」。
 */
export function updateImageUpdatePolicy(
  hostId: string,
  payload: { id: string; mode?: ImageUpdateMode; enabled?: boolean }
): Promise<ImageUpdatePolicy> {
  return request<ImageUpdatePolicy>({
    url: `/api/v1/hosts/${hostId}/images/update-policies/update`,
    method: 'post',
    data: payload
  })
}

/** 删除策略。 */
export function removeImageUpdatePolicy(hostId: string, id: string): Promise<void> {
  return request<void>({
    url: `/api/v1/hosts/${hostId}/images/update-policies/remove`,
    method: 'post',
    data: { id }
  })
}

/** 立即检查一条策略（`auto` 模式下会拉取并重建）。 */
export function checkImageUpdatePolicy(
  hostId: string,
  id: string
): Promise<ImageUpdateCheckResult> {
  return request<ImageUpdateCheckResult>({
    url: `/api/v1/hosts/${hostId}/images/update-policies/check`,
    method: 'post',
    data: { id }
  })
}


/**
 * 按容器实际使用的镜像检查更新（不修改任何东西）。
 *
 * 省略 `containerIds` 即「检查这台主机的全部容器」——服务端会按权限收窄，
 * 只检查当前用户看得见的那些。界面上「有 N 个容器有更新」是主机级口径，
 * 不是当前页的口径，所以这个「全机」模式才是页头那个数字的来源。
 *
 * 给了 `containerIds` 时每批最多 100 个——后端会逐个 inspect 容器与镜像，
 * 一次给太多会把守护进程打满。返回值**逐个容器一条**，
 * 不要按「整批成功 / 失败」处理：某一台仓库不可达不该让其余的结论作废。
 */
export function probeContainerImageUpdates(
  hostId: string,
  containerIds?: string[]
): Promise<ContainerImageUpdateResult[]> {
  return request<ContainerImageUpdateResult[]>({
    method: 'POST',
    url: `/api/v1/hosts/${encodeURIComponent(hostId)}/images/update-policies/probe-containers`,
    data: { containerIds: containerIds ?? null }
  })
}

/**
 * 拉取镜像最新版并重建容器（0.15.0，**会换掉容器**）。
 *
 * - 路径：`/api/v1/hosts/{hostId}/containers/update-image`。
 * - 每批最多 100 个容器 ID。
 * - **逐个容器给结果**：拉取失败的那台不会重建，其余的照常进行。
 * - 重建后**容器 ID 会变**，旧容器被改名成 `whalefleet-replaced-…` 保留（回滚的后手）。
 */
export function updateContainerImages(
  hostId: string,
  containerIds: string[]
): Promise<ContainerImageUpdateApplyResult[]> {
  return request<ContainerImageUpdateApplyResult[]>({
    method: 'POST',
    url: `/api/v1/hosts/${encodeURIComponent(hostId)}/containers/update-image`,
    data: { containerIds }
  })
}
