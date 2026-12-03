# 品牌标识

2026-12-03 选定 **I-3** 作为 Whalefleet 的 App Logo。它采用蓝色渐变徽章、白鲸和鲸身内的 W。各处统一使用 I-3 的原始配色。

<img src="./candidates/brand-I-3.png" alt="Whalefleet App Logo，I-3" width="160" />

## 原始设计图

| 版本 | 用途 |
| --- | --- |
| [I-1](./candidates/brand-I-1.png) | 原稿留档 |
| [I-2](./candidates/brand-I-2.png) | 原稿留档 |
| [I-3](./candidates/brand-I-3.png) | 现用 App Logo，定稿原图 |

## 使用位置

| 位置 | 文件或组件 |
| --- | --- |
| 中英文 README | 直接引用 [I-3 原图](./candidates/brand-I-3.png) |
| 控制台顶栏、登录页 | [BrandMark.vue](../../src/Whalefleet.UI/src/components/common/BrandMark.vue)，分别显示为 24 px 和 32 px，加载与透明底 PNG 一致的 [app-logo.png](../../src/Whalefleet.UI/public/app-logo.png) |
| 浏览器标签页 | [favicon.ico](../../src/Whalefleet.UI/public/favicon.ico)，由 [透明底 PNG](./app-logo-transparent.png) 生成，包含 16、32 和 48 px 图层 |

## 生成透明底 Logo 和 favicon

以 [I-3 原图](./candidates/brand-I-3.png) 为输入，对 1024 × 1024 原图的四角做连通区域填充。画布白底变为透明，徽章内部的白鲸保持不透明。以下命令从仓库根目录运行。

```sh
magick docs/logo/candidates/brand-I-3.png \
  -alpha set -fuzz 10% -fill none \
  -draw 'alpha 0,0 floodfill alpha 1023,0 floodfill alpha 0,1023 floodfill alpha 1023,1023 floodfill' \
  docs/logo/app-logo-transparent.png

cp docs/logo/app-logo-transparent.png src/Whalefleet.UI/public/app-logo.png

magick docs/logo/app-logo-transparent.png \
  -define icon:auto-resize=48,32,16 src/Whalefleet.UI/public/favicon.ico
```

Docker 构建前端时只复制前端工程目录。品牌守卫 `tests/brand-mark.spec.ts` 检查前端图片与透明底 PNG 一致。
