# 品牌标识

2026-12-03 选定 **I-3** 作为 Whalefleet 的 App Logo。它采用蓝色渐变徽章、白鲸和鲸身内的 W。各处统一使用 I-3 的原始配色。

<img src="./candidates/brand-I-3.png" alt="Whalefleet App Logo，I-3" width="160" />

## 原始设计图

| 版本 | 用途 |
| --- | --- |
| [I-1](./candidates/brand-I-1.png) | 原稿留档 |
| [I-2](./candidates/brand-I-2.png) | 原稿留档 |
| [I-3](./candidates/brand-I-3.png) | 现用 App Logo，定稿原图 |
| [F-1](./candidates/brand-F-1.png) | 上一版矢量品牌标的轮廓来源 |

## 使用位置

| 位置 | 文件或组件 |
| --- | --- |
| 中英文 README | 直接引用 [I-3 原图](./candidates/brand-I-3.png) |
| 控制台顶栏、登录页 | [BrandMark.vue](../../src/Whalefleet.UI/src/components/common/BrandMark.vue)，分别显示为 24 px 和 32 px |
| 浏览器标签页 | [favicon.png](../../src/Whalefleet.UI/public/favicon.png)，与 I-3 原图逐字节相同，也供 BrandMark 使用 |

Docker 构建前端时只复制前端工程目录。更新定稿时同步前端的 `public/favicon.png`，并运行 `tests/brand-mark.spec.ts` 检查图片与原稿一致。
