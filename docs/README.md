# Whalefleet 文档

> 本文件是 `docs/` 的**总入口**（面向开发者与维护者）。各文档最初写给不同的读者，
> 这里的职责划分是为了让「同一件事」只有一个当前版本。

## 1. 当前事实从哪里看

| 想知道什么 | 看哪里 |
|---|---|
| **版本进展 / 哪些版本已完成** | [roadmap.md](./roadmap.md)（**唯一的状态权威**） |
| 当前功能清单与阶段标注 | [features.md](./features.md) |
| 现状、发布模型、仓库标识 | [overview.md](./overview.md) |
| 约束、构建/部署铁律、镜像发布通道 | [constraints.md](./constraints.md) |
| 架构与分层、多主机设计 | [architecture.md](./architecture.md) |
| 接口契约、错误码、实时通道 | [api-spec.md](./api-spec.md) |
| UI 布局与交互规范 | [ui-guidelines.md](./ui-guidelines.md) |
| 会话与鉴权规则 | [session-management.md](./session-management.md) |
| 待做的功能 / 要改进的能力 | [feature-additions.md](./feature-additions.md)、[feature-improvements.md](./feature-improvements.md)、[backlog.md](./backlog.md) |
| 构建、测试、踩坑与协作规则 | [AGENTS.md](../AGENTS.md) |
| 变更历史（中英双语） | [CHANGELOG.md](../CHANGELOG.md)、[CHANGELOG.zh-CN.md](../CHANGELOG.zh-CN.md) |

**状态只在 roadmap.md 判定**：版本标题与验收清单的图标是唯一结论；
版本资料中的进度、笔记、截图是过程记录，不另行宣布「已完成」。
实际完成度与图标不一致时，先修 roadmap。

## 2. 文档地图

### 长期文档（不随版本归档）

```text
docs/
├── overview.md / constraints.md / architecture.md
├── api-spec.md / ui-guidelines.md / session-management.md
├── features.md / roadmap.md / backlog.md
├── feature-additions.md / feature-improvements.md
├── v0.17.0-agent-design.md      # Agent 直连/Edge 设计稿
├── post-1.0.0-mcp-design.md     # 1.0.0 之后的功能设计
├── logo/                        # 品牌标识、候选原稿与使用说明
└── issues/                      # 本地 issue / 竞品调研底稿（有意不入库）
```

### 版本资料

| 目录 | 内容 |
|---|---|
| [v0.19.0/](./v0.19.0/) | 性能监控的交付方案、实施记录、容器占用规划与重设计 |
| [v0.20.0/](./v0.20.0/) | 移动端设计稿、进度与决策、基线、验收记录、静态原型 |

版本目录里的 `*-progress.md`、`baseline/` 与 `acceptance/` 是**当时的记录**：
保留日期与实际构建，不追改历史。当前还有哪些没做完，看 [roadmap.md](./roadmap.md) 对应章节。

### 关于 `docs/issues/`

`docs/issues/` 按仓库 `.gitignore` **不入库**，里面是本地审计与竞品调研底稿，
含尚未处理的 issue 与需要人工复核的证据，**无法由 Git 恢复**。
其中的追踪项只有进入 `roadmap.md` 或 `backlog.md` 后才算正式排期；
查询底稿时不要把它当作事实来源。

### 被移除的历史记录

`console-redesign-progress.md`（控制台改版实施记录）与 `issue-resolution.md`
（2026-11-02 issues 处理记录）属于已完成事项的过程材料，已从工作区移除；
需要回看时从 Git 历史找回。
