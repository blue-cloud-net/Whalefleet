# 品牌标识

> **定稿**：2026-12-01，方案 **F-1**（正方形徽章 + 白鲸 + 体内 W 镂空）。
> 本文档是品牌标的**唯一口径**：造型、配色、落点、再生成方式与使用禁忌。
> 评审过程材料（候选图、提取器）保留在同目录，供追溯。

## 成品

<div align="center">
  <img src="./logo.svg" alt="Whalefleet 品牌标" width="160" />
</div>

> SVG 直接由 GitHub 渲染（矢量、可无限放大）；本地预览用浏览器打开 `logo.svg` 即可。

| 版本 | 文件 | 用在哪 |
|------|------|--------|
| **静态版**（定稿配色） | [`logo.svg`](./logo.svg) | 文档 / README / 外部材料 |
| **界面版**（跟随主题） | `src/Whalefleet.UI/src/components/common/BrandMark.vue` | 顶栏、登录页 |
| **标签页图标** | `src/Whalefleet.UI/public/favicon.svg` | 浏览器标签页（`index.html` 引用 `/favicon.svg`） |

三者的**几何数据同源**（见 [唯一真源](#唯一真源与再生成)），差别只在底板颜色：
静态版与 favicon 用定稿的 **J2 渐变**，界面版用 `currentColor` 跟随主题令牌。

## 构成

| 部件 | 说明 |
|------|------|
| **徽章底板** | **超椭圆**（n=3.4，拟合残差 rms 0.02px），4 段三次贝塞尔表达（系数 k=0.848）。**不是圆角矩形**——原图是 squircle，用标准 `rx` 圆角矩形会看出差异 |
| **鲸体** | 纯白 `#ffffff`，轮廓从 `docs/brand/candidates/brand-F-1.png` 逐像素提取（84 个控制点） |
| **体内 W** | **真镂空**：用 `fill-rule="evenodd"` 把 W 作为鲸体路径的**第二个子路径**填进同一个 `path`，因此 W 透出的是底板颜色（59 个控制点） |

> 徽章铺满 32×32 视口（正方形），符合桌面图标的通行惯例。

## 颜色

| 用途 | 取值 | 说明 |
|------|------|------|
| 界面底板 | `currentColor` → `--brand-500` | 主题令牌：**蓝** `64 158 255` / **绿** `103 194 58` / **紫** `122 64 184`。定义在 `src/Whalefleet.UI/src/styles/main.css`，UnoCSS 侧映射为 `rgb(var(--brand-N) / <alpha-value>)` |
| 鲸身 | `#ffffff`（写死） | 与主题无关 |
| 静态版 / favicon | J2 渐变 `#245B99 → #4FA3FF` | 定稿配色，供文档与浏览器标签页使用 |

> ⚠️ **别给鲸身加 `text-white` 之类的类**——鲸身的白是写死的，只有底板跟随主题。
> ⚠️ **别把底板色写死成十六进制**：写死就跟随不了主题色（症状很轻：界面不报错，
> 只是徽章永远是蓝的，切到绿色主题时才发现它不属于这个主题）。

## 落点清单

| 位置 | 用法 | 尺寸 |
|------|------|------|
| 顶栏品牌位（点击回 `/overview`） | `<BrandMark :size="24" />` | 24px |
| 登录页品牌位（放在 56px 瓦片内） | `<BrandMark :size="32" />` | 32px |
| 浏览器标签页 | `public/favicon.svg` | 16px 起 |
| 文档 / README | `docs/brand/logo.svg` | 128px（宽） |

## 唯一真源与再生成

- **几何唯一真源**：`src/Whalefleet.UI/src/utils/brand-mark.ts`
  （`BRAND_BADGE_PATH` / `BRAND_WHALE_PATH` / `BRAND_W_PATH` / `BRAND_VIEWBOX`）
- **提取器**：`docs/brand/extract-brand-mark.html`
  ——白色掩膜 + 洪泛隔离鲸体 → 有向边追踪（必定闭合的轮廓环）→ 等弧长重采样（1.5px）
  → 环形高斯平滑（半径 10 / σ 5）→ RDP 精简（ε=1.2）→ Catmull-Rom 转闭合三次贝塞尔
- **评审材料**：[`index.html`](./index.html)（候选评审页）+ [`candidates/`](./candidates/)（64 张候选图）
- **改形状的流程**：换候选 PNG → 重跑提取器 → 更新 `brand-mark.ts`
  → 重新导出 `public/favicon.svg` 与 `docs/brand/logo.svg`
  → 跑 `pnpm test`（`tests/brand-mark.spec.ts` 守卫几何漂移与主题跟随）

## 使用规则

1. **界面内的品牌标一律用 `BrandMark` 组件**，不要复制内联 SVG。
   路径数据有 7KB，复制三份就意味着「改一次造型要改三个地方」——而路径一旦抄错，
   症状是「某个页面少了一块鲸」，极难联想到是内联 SVG 抄错了。
2. **底板颜色交给 `currentColor`**（组件根节点已带 `text-brand-500`），不写死颜色。
3. **资源图标不是品牌位**：容器 / 镜像 / 卷 / 网络的 `i-carbon-*` 图标保持不变——
   换品牌时不要顺手全局替换（守卫见 `tests/brand-mark.spec.ts`）。
4. **对外材料统一用 `docs/brand/logo.svg`**，不要从候选图里随手挑一张。

## 相关文档

| 文档 | 说明 |
|------|------|
| [docs/ui-guidelines.md](../ui-guidelines.md) | 顶栏品牌位与通用组件的布局约定 |
| [docs/overview.md](../overview.md) | 项目概述与文档矩阵 |
