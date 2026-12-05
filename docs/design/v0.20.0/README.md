# Whalefleet 0.20 · 移动端设计图 v3

打开 [图册目录](./index.html) 浏览 11 组、81 个画面。根据 [移动端设计稿](../../v0.20.0-mobile-design.md)，
本轮整套重绘 v2 的导航与资源浏览，并补齐资源编辑、批量反馈和实时排障画面。各组 HTML 可离线打开。

| 组别 | 静态原型 | 画面数 | 2× 截图 |
|------|----------|--------|---------|
| 01 | [手机壳层与底栏](01-shell.html) | 10 | [PNG](shots/01-shell.png) |
| 02 | [容器列表与筛选](02-containers.html) | 11 | [PNG](shots/02-containers.png) |
| 03 | [容器详情四标签](03-container-detail.html) | 9 | [PNG](shots/03-container-detail.png) |
| 04 | [主机与总览](04-hosts.html) | 6 | [PNG](shots/04-hosts.png) |
| 05 | [镜像](05-images.html) | 5 | [PNG](shots/05-images.png) |
| 06 | [卷](06-volumes.html) | 4 | [PNG](shots/06-volumes.png) |
| 07 | [网络](07-networks.html) | 4 | [PNG](shots/07-networks.png) |
| 08 | [Compose](08-compose.html) | 4 | [PNG](shots/08-compose.png) |
| 09 | [浏览反馈](09-feedback.html) | 8 | [PNG](shots/09-feedback.png) |
| 10 | [资源编辑与批量反馈](10-operations.html) | 10 | [PNG](shots/10-operations.png) |
| 11 | [实时排障](11-troubleshooting.html) | 10 | [PNG](shots/11-troubleshooting.png) |

## 出图

Linux 使用 Edge 和 ImageMagick。可传一个或多个组名，省略组名时重出全部。

```bash
bash docs/design/v0.20.0/tools/shots.sh
bash docs/design/v0.20.0/tools/shots.sh 02-containers 10-operations
```

Windows 使用 PowerShell 7 和 Edge。

```powershell
pwsh docs/design/v0.20.0/tools/shots.ps1
```

主稿为 390 × 844 CSS px，02 组补 320 × 568 英文长名称与 844 × 390 横屏批量选择。
01 组补横屏导航，11 组补横屏键盘。样式和示例数据见 [出图规范](./SPEC.md)。
危险确认、离线快照、部分成功和连接中断使用示例状态。真实设备验收见 [移动端设计稿](../../v0.20.0-mobile-design.md#第三批任务清单)。
