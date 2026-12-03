# MCP 服务器设计（1.0.0 之后）

> 状态：设计稿，尚未实施。**本稿排在 `1.0.0` 之后**（原定 `0.18.0`）——
> 版本目标、发布顺序与竞品结论见 [路线图](./roadmap.md#100-之后明确非目标)。
>
> **为什么后移**：工具面必须对着**冻结后**的 API 写（`0.18.0` – `0.20.0` 之间 API 仍在动，
> 工具契约跟着改等于重写），且写操作需要形状稳定的权限面；`1.0.0-rc.N` 阶段只修 bug，
> 此时引入一个「能改生产容器」的新入口会扩大冻结期的风险面。
> **后移的是交付时间，不是设计**——下面的取舍、契约与验收都按原样成立。

## 结论

排在 `1.0.0` 之后的这一版把 Whalefleet 现有的 Docker 管理能力以 **MCP 服务器**形态暴露给 AI 客户端。
首版只做服务端：不内置 LLM、不做对话界面、不新增部署单元，也**不把 Docker socket 交给 MCP 工具**——
每个工具最终都调用 `Whalefleet.Application` 的既有用例服务，因此权限、审计、错误码与 Web 界面完全同一套。

方案可以压成四句话：

1. **同进程、单端点、无状态**。MCP 与 `/api/v1` 同一个 ASP.NET Core 进程、同一个端口，
   唯一端点是 `/mcp`，只使用 Streamable HTTP，不提供 stdio。
2. **PAT 是唯一的 MCP 凭据**。浏览器登录态（JWT）不能直接调 `/mcp`；PAT 只能由登录用户在设置页创建，
   明文只出现一次，服务端只存 Argon2id 哈希。
3. **工具目录是单一事实源**。`tools/list`、`tools/call`、`/api/v1/mcp/info` 和前端展示都读同一份
   `McpToolCatalog`；是否下发、是否可执行由「工具组开关 + `Mcp:AllowWrite` + 用户权限」三重判定。
4. **默认只读、默认脱敏、默认只信本机 Host**。首版只启用只读组；写工具必须显式开两道闸；
   容器与镜像的 env 值一律遮蔽；`Host` 不在白名单直接 421，连 SPA 回退都碰不到。

## 范围

### 目标

- 让 VS Code GitHub Copilot agent mode、Claude Desktop 等支持 Streamable HTTP 的 MCP 客户端
  通过 `/mcp` 查看主机与容器、读取日志、执行受控的启停操作。
- 复用现有权限模型：`host.read` / `container.read` / `container.write` 等，
  不引入第二套角色或第二套授权表。
- 在设置页提供 PAT 自助管理，以及 MCP 端点、工具数量、写开关和客户端配置片段的展示。
- 让运维方可以一键关掉整个 MCP，或单独关掉写工具/诊断工具，而不必改代码。

### 非目标

| 非目标 | 原因 |
|---|---|
| stdio 传输与独立 MCP 容器 | 同进程可以零额外部署，并直接复用平台认证与审计；独立宿主会复制一套授权。 |
| 在平台内运行 LLM 或对话界面 | 平台只提供工具面，模型由客户端负责。 |
| MCP 规范中的 OAuth 2.1 授权流程 | 自托管单租户场景用 PAT 足够；引入 OAuth 会显著扩大认证面。 |
| MCP resources / prompts / sampling / elicitation / roots | 首版只做 tools，先把「能不能安全地调工具」做对。 |
| 流式工具输出与长任务 | 首版的工具都是短请求；Compose 部署、镜像构建等留给后续。 |
| 用 PAT 调用 `/api/v1` | PAT 只在 `/mcp` 生效，避免把「为 AI 设计的长期凭据」变成通用 API 凭据。 |

### 与既有规划的关系

本稿把 [路线图](./roadmap.md#100-之后明确非目标)、
[架构说明](./architecture.md#mcp-层100-之后)、
[功能清单](./features.md#ai-接入mcp) 和
[API 规格](./api-spec.md#mcp-与访问令牌100-之后) 中的结论落成可实施的细节；
不改变其中的取舍，只补「落在哪些文件、按什么顺序做、怎么验」。

## 关键取舍

| 选择 | 备选 | 为什么选它 |
|---|---|---|
| 同进程 `/mcp` | 独立 MCP 容器 / stdio 子进程 | 内网自托管多一个容器就多一套升级、端口和凭据；同进程还能直接使用 `IPermissionChecker` 与审计。代价是 MCP 不能独立升级、不能脱离主进程重启。 |
| 无状态 Streamable HTTP | 有状态会话 + SSE | 每个工具调用都是短请求，无状态不需要会话粘滞，反代和重启都简单；代价是不能推送进度、不能依赖会话内状态。 |
| 手写工具目录 | 从 OpenAPI 自动生成 | 自动生成会把「内部 DTO 形状」固化成对外契约，也无法表达「按用户权限过滤」「主机名在 body 里」。手写只暴露精选能力，语义可以写清楚。 |
| PAT 专用认证 | 复用浏览器 JWT / 给 JWT 加长有效期 | 浏览器令牌带 sid、会随登出/改密失效，AI 客户端无法处理；把 JWT 有效期拉长会扩大浏览器令牌泄露的后果。 |
| 只读默认 | 开箱即写 | AI 客户端会自主决定调用工具；默认给写权限等于让模型直接操作生产容器。写必须有明确的人工开关。 |
| `AllowWrite` + 工具组双闸 | 只用一个总开关 | 总开关管「所有写」，工具组管「诊断/日志」这类敏感读；两者正交，排障时可以只开诊断而不开写。 |
| 按权限裁剪 `tools/list` | 列出全部、调用时再拒 | 模型看到不能用的工具会反复尝试；看不见的能力才是真正不可用的能力。 |
| 主机在工具入参中、每次查库授权 | 复用 `CurrentHostMiddleware` | `/mcp` 没有 `hostId` 路由段，中间件拿不到主机；工具必须在自己的参数里收 `host` 并显式 `ResolveAsync + EnsurePermissionAsync`。 |

## 总体架构

```mermaid
flowchart LR
    C[MCP 客户端] -->|HTTPS + Bearer PAT| P[ASP.NET Core 管道]
    P --> A[PAT 认证中间件]
    A --> S[AccountSession 跳过]
    S --> M[MapMcp /mcp]
    M --> L[ListToolsHandler]
    M --> T[McpToolCatalog]
    T --> D[McpToolDispatcher]
    D --> V[Application 用例服务]
    V --> PERM[IPermissionChecker]
    V --> AUD[IAuditLogger]
    V --> DOCKER[Docker SDK / Agent]
    B[浏览器] -->|JWT| API[/api/v1]
    API --> PAT[PAT 管理用例]
    PAT --> DB[(SQLite)]
```

### 代码落点

| 位置 | 内容 | 约束 |
|---|---|---|
| `src/Whalefleet.Api/Mcp/` | `McpRoutes`、工具类、`McpToolCatalog`、`McpToolDispatcher`、`McpHostValidator`、主机解析、脱敏器、MCP 错误映射 | 入站适配器，与 `Controllers/` 平级；**不得**直接引用 `Infrastructure`，也不得直接调 Docker SDK |
| `src/Whalefleet.Api/Middleware/` | `PersonalAccessTokenAuthenticationMiddleware`（或等价的认证处理器 + 中间件） | 只作用于 `/mcp`；必须在 `UseAuthentication` 之后、`UseAuthorization` 之前 |
| `src/Whalefleet.Api/Security/` | PAT claims 构造、`AuthenticationType` 常量 | claims 至少含 `sub` / `unique_name` / `pat_id` |
| `src/Whalefleet.Api/Configuration/` | `McpOptions`、`McpOptionsValidator` | 配置键 `Mcp:*`；启动时校验，非法值直接失败 |
| `src/Whalefleet.Api/Controllers/` | `PersonalAccessTokensController`（或 `AuthController` 的三个 action）、`McpInfoController` | 只做 HTTP 映射；业务在 Application |
| `src/Whalefleet.Core/Auth/` | `PersonalAccessToken` 实体、`IPersonalAccessTokenRepository` | 仓储契约跟 `IRefreshTokenRepository` 一样放 `Core`；实体自带 `Revoke` / `MarkUsed` 行为 |
| `src/Whalefleet.Application/Auth/` | `PersonalAccessTokenService`、DTO、令牌生成/校验 | 不依赖 ASP.NET Core；哈希与随机数走既有抽象 |
| `src/Whalefleet.Infrastructure/Persistence/` | `SqlitePersonalAccessTokenRepository`、`0018_personal_access_tokens.sql` | Dapper 映射复用现有约定；迁移版本从 0017 连续 |
| `src/Whalefleet.UI/src/` | `api/access-tokens.ts`、`api/mcp.ts`、两张 `SectionCard`、类型与 i18n | 复用设置页卡片范式，不新增路由 |

### 请求生命周期

1. 客户端带 `Authorization: Bearer wfpat_…` 请求 `/mcp`。
2. `McpHostValidator` 先校验 `Host` 是否在白名单内；不匹配直接 421，**在校验令牌之前**
   拒绝，避免把凭据交给一个伪造 Host 的请求。
3. `PersonalAccessTokenAuthenticationMiddleware` 解析令牌 → 查 `personal_access_tokens` →
   Argon2id 校验 → 构造 `ClaimsPrincipal`（`AuthenticationType = "PersonalAccessToken"`）。
4. `AccountSessionMiddleware` 看到 `AuthenticationType` 是 PAT，跳过 sid 校验；
   JWT 请求仍按原规则校验 sid。
5. `MapMcp` 处理 JSON-RPC；`tools/list` 读 `McpToolCatalog`，`tools/call` 经 dispatcher
   解析主机、校验工具启用状态、调用 Application 服务。
6. Application 服务内部继续做 `IPermissionChecker` 与审计，返回现有 DTO 或抛 `BusinessException`。
7. MCP 层把结果转成 `content` + `structuredContent`；异常转成 `isError: true`，
   并保留业务错误码。

## 认证：个人访问令牌

### 令牌形态

```text
wfpat_<tokenId:32 位十六进制>_<secret:base64url(32 字节)>
```

- `wfpat_` 用于人眼识别与日志扫描；`tokenId` 是实体 `Guid` 的 32 位 `N` 形式，也是不可变的查询键；
  `secret` 是真正的凭据。
- 数据库的 `id` 沿用其他表的「小写 36 位 Guid」存储约定；令牌字符串里的 `tokenId` 用 `N` 形式，
  认证时 `Guid.ParseExact(..., "N")` 后按主键查询。
- 数据库只存 secret 的 Argon2id PHC 字符串，**不存明文**。
- `token_prefix` 只取 `wfpat_` + `tokenId` 前 6 位，用于界面辨识，不包含 secret。
- 不能只靠「哈希后查行」：Argon2id 每次盐不同，无法按哈希等值查询；必须先按 `tokenId` 查行，
  再校验 secret。

### 数据模型

```sql
CREATE TABLE personal_access_tokens (
    id              TEXT    NOT NULL PRIMARY KEY,   -- Guid 小写 36 位；令牌里用其 32 位 N 形式
    user_id         TEXT    NOT NULL,
    name            TEXT    NOT NULL,
    token_prefix    TEXT    NOT NULL,
    secret_hash     TEXT    NOT NULL,               -- Argon2id PHC
    expires_at      TEXT    NOT NULL,               -- UTC；首版不允许永不过期
    last_used_at    TEXT    NULL,
    revoked_at      TEXT    NULL,
    creation_time   TEXT    NOT NULL,
    creator_id      TEXT    NOT NULL
);

CREATE INDEX ix_personal_access_tokens_user ON personal_access_tokens(user_id);
CREATE UNIQUE INDEX ux_personal_access_tokens_user_name_active
    ON personal_access_tokens(user_id, name COLLATE NOCASE)
    WHERE revoked_at IS NULL;
```

约定：

- 一行只属于一个用户；列表、撤销都按 `user_id` 过滤，**不能**跨用户查看。
- `revoked_at` 非空即视为撤销；已撤销的令牌保留行，用于审计与「这个令牌曾经存在」的解释。
- 名称在同一用户的**未撤销**令牌内唯一；撤销后可以复用名称。
- 首版**不提供永不过期**：创建时必须给过期时间，默认 90 天，最长 365 天。
- 时间统一存 UTC 文本，复用现有 `DateTime` 映射与格式化约定，不新造一套时间格式。

### 对外接口

全部挂在 `api/v1/auth/tokens`，沿用 RPC 风格，全部 `POST`，全部要求**浏览器登录态**
（`[Authorize]`，不接受 PAT 管理 PAT）。

| 端点 | 请求 | 响应 | 说明 |
|---|---|---|---|
| `POST /api/v1/auth/tokens/list` | `{}` | `ApiResult<IReadOnlyList<PersonalAccessTokenItem>>` | 只返回当前用户的令牌；按创建时间倒序 |
| `POST /api/v1/auth/tokens/create` | `{ "name": "...", "expiresAt": "..." }` | `ApiResult<CreatePersonalAccessTokenResult>` | `token` 明文只在此响应出现一次 |
| `POST /api/v1/auth/tokens/revoke` | `{ "tokenId": "..." }` | `ApiResult`（`data: null`） | 幂等；已撤销再撤销仍成功；别人的 id 返回 1107 |

`PersonalAccessTokenItem`：

```json
{
  "id": "…",
  "name": "VS Code Copilot",
  "prefix": "wfpat_1a2b3c",
  "createdAt": "2026-12-03T10:00:00Z",
  "lastUsedAt": null,
  "expiresAt": "2027-03-03T10:00:00Z",
  "status": "active"
}
```

`status` 为 `active` / `expired` / `revoked`；`revoked` 优先于 `expired`（先撤销、后到期的令牌
永远显示为已撤销）。`revokedAt` 不单独暴露，前端只需要状态与时间。

`CreatePersonalAccessTokenResult`：

```json
{
  "item": { "…": "同上" },
  "token": "wfpat_…"
}
```

校验规则（全部返回 `1000`）：

- `name` 去空白后 1–64 字符，禁止控制字符。
- 每个用户最多 20 个未撤销令牌。
- `expiresAt` 必须晚于当前时间 5 分钟，且不超过 365 天；不传则默认 90 天。
- 请求体字段名是 `tokenId`，不是 `id`；JSON 里多余字段不报错，前端必须写对。

### 认证链路

这是本设计**最容易做错**的一段，必须按下面顺序实现：

1. `Program.cs` 保持默认 JWT scheme 不变，避免影响浏览器登录与现有 `[Authorize]`。
2. 注册 PAT 认证处理器（scheme 名建议 `PersonalAccessToken`），只负责「解析 Bearer → 查行 → 校验 → 构造 principal」。
3. 在 `UseAuthentication()` **之后**、`UseAuthorization()` **之前**插入
   `PersonalAccessTokenAuthenticationMiddleware`，且只对 `McpRoutes.Prefix` 生效。
4. 中间件认证成功后**显式写入 `HttpContext.User`**；认证失败直接写 JSON-RPC 错误并短路，
   不要交给后续的 SPA 回退。
5. `AccountSessionMiddleware.ShouldValidate` 增加一条：
   `if (context.User.Identity?.AuthenticationType == PersonalAccessTokenAuthentication.Scheme) return false;`
   ——按**认证类型**跳过，不按路径无条件跳过，否则将来 PAT 接进 `/api` 会绕过会话校验。
6. `/mcp` 端点用 PAT scheme 的授权策略兜底（`RequireAuthorization` + `AuthenticationSchemes`），
   防止未来管道调整后匿名请求直达 `MapMcp`。该策略不查角色，只要求「已由 PAT 认证」；
   真正的资源权限仍在每个工具里查。

> ⚠️ 不要把 PAT 注册成全局默认 scheme，也不要把 `AccountSessionMiddleware` 改成「所有 `/mcp` 都跳过」。
> 前者会让 `[Authorize]` 的默认行为在浏览器接口上发生变化；后者会在 PAT 被误用到其他路径时留下空洞。

### 令牌校验与缓存

- 先校验 `wfpat_` 前缀、段数与 `tokenId` 的 32 位十六进制格式；**格式不合法、查无行、
  用户不存在都归为 `1107`**，不区分「格式错」与「不存在」，避免把认证端点变成令牌探测器。
- 每次请求都按 `tokenId` 查行：撤销、过期、用户禁用必须**下一次调用立即生效**。
- Argon2id 校验成本约 64 MiB / 数十毫秒；可在进程内做短缓存，键为 `SHA-256(完整令牌)`，
  值为「行版本（`revoked_at` / `expires_at` / 用户状态）+ 校验结果」，TTL ≤ 30 秒。
- 缓存**不能**跳过查行；查行后版本不一致就重新校验。这样撤销仍然是「下一次请求」生效，
  最坏只多一次数据库读，不需要重启进程。
- `last_used_at` 每 60 秒最多更新一次，避免每个工具调用都写库；更新失败不影响请求。
- 用户被禁用、删除或改密时，可在用户服务里顺手撤销该用户全部 PAT；即使漏了，
  认证时的用户状态检查也会拒绝。

### 生命周期

| 事件 | 行为 |
|---|---|
| 创建 | 生成 id 与 secret，落库哈希；响应返回一次明文；审计记录「创建 PAT + 名称」，不记录明文 |
| 使用 | 更新 `last_used_at`（节流）；审计由被调用的应用服务负责 |
| 撤销 | 写 `revoked_at`；立即失效；重复撤销幂等 |
| 过期 | 认证返回 1106；列表显示 `expired` |
| 用户禁用/删除 | 认证拒绝（1108 或 1100）；建议同时撤销该用户全部 PAT |
| 服务重启 | 无会话状态；PAT 继续有效，除非已撤销/过期 |

## MCP 端点

### 传输与会话

- 只支持 **Streamable HTTP**，端点固定 `/mcp`，与 `/api/v1` 同进程同端口。
- 使用官方 `ModelContextProtocol.AspNetCore` **2.x 稳定版**（截至 2026-12 调研为 2.4.0；
  实施时锁定当时最新的 2.x，不使用 0.x preview）。
- 传输模式显式设为 `HttpServerSessionMode.Stateless`：不发放 `Mcp-Session-Id`，
  不接受依赖会话的 GET SSE / DELETE 语义，每个请求独立认证。
- 协议版本由 SDK 协商（2.x 对应 MCP `2026-07-28`）；服务端不在业务代码里手写版本判断。
- SDK 负责规范要求的 `Origin` 校验（无效 Origin 返回 403）；Host 白名单是本项目额外加的
  DNS-rebinding 防线，两者都要保留。
- 不提供 stdio、不提供 SSE 推送、不提供采样/引导。

注册形态（示意，具体扩展方法以锁定的 SDK 版本为准）：

```csharp
builder.Services
    .AddMcpServer()
    .WithHttpTransport(options =>
    {
        options.SessionMode = HttpServerSessionMode.Stateless;
    })
    .WithToolsFromAssembly(typeof(McpToolCatalog).Assembly);

app.UseAuthentication();
app.UseMiddleware<PersonalAccessTokenAuthenticationMiddleware>();
app.UseMiddleware<AccountSessionMiddleware>();
app.UseAuthorization();
// … SPA、CurrentHost …
app.MapMcp(McpRoutes.Prefix); // "/mcp"
```

### 管道位置

`/mcp` 必须同时满足三件事：

1. 在 `UseAuthentication` 之后，PAT 中间件才能读到 `Authorization` 并写入 `User`。
2. 在 `UseAuthorization` 之前，端点策略才能看到已认证的 principal。
3. 在 SPA 回退的**排除表**里。否则请求 `/mcp` 会拿到 `200 + index.html`，
   客户端表现为「协议解析失败」，日志里却全是 200。

`SpaFallbackExtensions` 的前缀表增加 `McpRoutes.Prefix`，与 `/api`、`/healthz`、`/hubs`、
`/ws` 并列。即使 `Mcp:Enabled=false`，也要排除——此时应得到明确的 404，而不是 HTML。

`CurrentHostMiddleware` 不需要改：`/mcp` 没有 `hostId` 路由段，它会放行；
主机解析与授权由工具自己完成。

### 客户端配置

VS Code（`.vscode/mcp.json`）：

```json
{
  "servers": {
    "whalefleet": {
      "type": "http",
      "url": "https://whalefleet.example.com/mcp",
      "headers": {
        "Authorization": "Bearer <PAT>"
      }
    }
  }
}
```

Claude Desktop（`claude_desktop_config.json`，需客户端版本支持远程 HTTP）：

```json
{
  "mcpServers": {
    "whalefleet": {
      "type": "http",
      "url": "https://whalefleet.example.com/mcp",
      "headers": {
        "Authorization": "Bearer <PAT>"
      }
    }
  }
}
```

注意：

- 片段里的 `<PAT>` 是占位符，**不要把真实令牌写进前端默认值或文档示例**。
- 如果客户端不支持自定义 `Authorization` 头，首版不支持该客户端；不要退化成
  `?token=` 查询参数——URL 会进访问日志、代理日志和浏览器历史。
- 反向代理必须透传原始 `Host`（nginx `proxy_set_header Host $host;`），否则 Host 白名单会误判。

### 错误形状

MCP 的传输层错误仍用 JSON-RPC 2.0：

```json
{
  "jsonrpc": "2.0",
  "id": null,
  "error": {
    "code": -32001,
    "message": "个人访问令牌已撤销",
    "data": { "code": 1105 }
  }
}
```

映射规则：

| 场景 | HTTP | JSON-RPC code | data.code |
|---|---|---|---|
| 无 `Authorization` / 不是 Bearer | 401 | `-32001` | `1100` |
| 令牌不存在 | 401 | `-32001` | `1107` |
| 令牌已撤销 | 401 | `-32001` | `1105` |
| 令牌已过期 | 401 | `-32001` | `1106` |
| Host 不在白名单 | 421 | `-32000` | 无 |
| 请求体不是合法 JSON-RPC | 400 | `-32600` | 无 |
| 方法不存在 | 200 | `-32601` | 无 |
| 限流 | 429 | `-32000` | 无 |

`-32001` 是服务端自定义的「认证失败」；标准 JSON-RPC 没有专门的认证错误码。
认证失败的响应**不**走 `ApiResult`，因为调用方是 MCP 客户端而不是浏览器。
401 响应同时带 `WWW-Authenticate: Bearer`，便于客户端区分「没带令牌」与「令牌无效」。

## 工具面

### 设计原则

1. **一个工具只做一件事**。`stop_container` 不顺手删容器，`inspect_container` 不顺手启停。
2. **入参窄、出参精选**。不把 `ContainerDetail` 原样序列化；只给模型决策需要的字段。
3. **主机名是唯一主机标识**。入参字段叫 `host`，值是 `DockerHost.Name`（不区分大小写），
   **不是** `hosts.id` 的 Guid。
4. **不暴露内部 ID 作为主要标识**。容器用 ID 或名称；镜像用引用或 ID；卷/网络用名称。
5. **写工具必须能被人类看懂**。工具描述写清「会中断服务」「不会删除数据」，不要只写参数。
6. **结构化输出优先**。返回 JSON 对象 + `structuredContent`，同时保留一份文本 `content` 兼容旧客户端。

### 首版工具清单

分组：`read`（默认开）、`diagnostics`（默认关）、`write`（默认关）。
「所需权限」是工具**可被列出与执行**的最低权限；真正的资源校验仍在应用服务里。

| 工具 | 组 | 所需权限 | 主要参数 | 返回 |
|---|---|---|---|---|
| `list_hosts` | read | 无（登录即可） | 无 | 当前用户可见主机：`name`、`status`、`version`、`containerCount` |
| `get_host` | read | `host.read` | `host` | 主机概况：状态、Docker 版本、资源计数、标签 |
| `list_containers` | read | `container.read` | `host`、`all?`、`state?`、`search?`、`limit?`、`offset?` | 容器摘要：id、name、image、state、status、ports、exitCode |
| `inspect_container` | read | `container.read` | `host`、`container` | 精选详情：配置、挂载、网络、端口、健康、**env 键名 + 遮蔽值** |
| `list_images` | read | `image.read` | `host`、`search?`、`limit?`、`offset?` | 镜像摘要：id、tags、size、created |
| `inspect_image` | read | `image.read` | `host`、`image` | 精选详情：tags、size、arch/os、cmd/entrypoint、**env 遮蔽**、labels |
| `list_volumes` | read | `volume.read` | `host` | 卷：name、driver、mountpoint、created |
| `list_networks` | read | `network.read` | `host` | 网络：id、name、driver、scope、internal |
| `list_compose_projects` | read | `compose.read` | `host` | 项目摘要：name、status、service/container 计数、managed |
| `get_container_logs` | diagnostics | `container.read` | `host`、`container`、`tail?`（默认 100，最大 500）、`since?` | 行数组 + `truncated`；不 follow |
| `start_container` | write | `container.write` | `host`、`container` | 操作结果：id、name、state |
| `stop_container` | write | `container.write` | `host`、`container`、`waitSeconds?`（0–300） | 操作结果：id、name、state |
| `restart_container` | write | `container.write` | `host`、`container`、`waitSeconds?` | 操作结果：id、name、state |

首版**不提供**：删除容器/镜像/卷/网络、prune、创建容器、Compose 部署、镜像构建/推送、
文件浏览、终端、Webhook、用户/角色管理、PAT 管理。

`list_hosts` 不要求 `host.read` 的理由：它本身就是「你被允许看到哪些主机」的结果，
内部调用 `FilterVisibleHostsAsync`；没有可见主机的用户会得到空数组。

列表工具按**领域读权限**下发（`container.read` / `image.read` / `volume.read` /
`network.read` / `compose.read`），比现有 `/api/v1` 列表端点更严：后者目前只靠
`host.read` + 逐容器过滤。这个差异是刻意的——MCP 是给模型自主调用的面，
宁可在目录层就少给，也不让模型看到「列得出来但详情打不开」的半套能力。

### 分组与闸门

| 闸门 | 默认 | 作用 |
|---|---|---|
| `Mcp:Enabled` | `true` | 关掉后不映射 `/mcp`，仍保留 `/api/v1/mcp/info` 用于说明状态；`/mcp` 返回 404 而不是 HTML |
| `Mcp:EnabledGroups` | `["read"]` | 允许的组；`diagnostics` / `write` 需要显式加入 |
| `Mcp:AllowWrite` | `false` | 写工具的**硬联锁**；即使 `EnabledGroups` 里有 `write`，它为 false 时写工具也不下发、不可执行 |

全局闸门（`tools/list` 与 `tools/call` 必须用同一函数）：

```text
工具自身 enabled
  && 工具组在 EnabledGroups 中
  && (工具不是写工具 || Mcp:AllowWrite)
```

`tools/list` 在全局闸门之外再加一条权限过滤：
`工具不需要权限 || 当前用户至少在一台可见主机上拥有该权限`。

`tools/call` 先在**完整目录**里按名字解析工具，再判可用性：已知但被组开关或
`AllowWrite` 关闭的工具返回 `1504`，不能落到 SDK 的「unknown tool」——否则客户端
分不清「名字拼错」与「服务端没启用」。只有从未登记过的名字才返回 `-32602`。

**权限拒绝不能提前变成 `1504`**：全局闸门通过后，`tools/call` 仍要解析 `host` 并做资源级校验；
缺主机可见性返回 `1501`、缺具体操作权限返回 `1502`。这与路线图验收「viewer 调
`stop_container` 返回 `1502`」一致；`1504` 只表示服务端整体没启用这个工具。

`tools/call` 的资源级校验顺序是：解析 `host` → `EnsurePermissionAsync` → 调用应用服务；
应用服务内部还会按容器级 RBAC 再校验一次。任何一层拒绝都返回 `isError: true`，
`data.code` 保留 1501/1502/1404 等原码。

> 不能只靠 `[McpServerTool]` 的 `ReadOnly` / `Destructive` 注解做安全。
> 这些注解是给客户端的人机确认提示，不是服务端授权边界；真正的边界是上面的判定与
> `IPermissionChecker`。

### 工具契约

#### `list_hosts`

```json
{
  "hosts": [
    {
      "name": "prod-1",
      "status": "online",
      "dockerVersion": "27.3.1",
      "containerCount": 12
    }
  ],
  "total": 1
}
```

#### `list_containers`

入参：

```json
{
  "host": "prod-1",
  "all": true,
  "state": "running",
  "search": "nginx",
  "limit": 50,
  "offset": 0
}
```

- `state` 取值与 `ContainerService` 的 `ContainerStateFilter` 一致（`all` / `running` /
  `stopped` / `failed`）；未知值按 `all` 处理，不报错——与现有 REST 列表同一口径。
- `limit` 默认 50，最大 100（与 `ContainerService` 的 `_maxPageSize` 一致）；`offset` ≥ 0。
- `all` 省略时只列运行中（与 `docker ps` / `ContainerService` 一致）；`state` 存在时以 `state` 为准。
- 列表**不带** `health`：`/containers/json` 不返回健康状态，逐台 inspect 会把列表刷新放大成 N 次调用。
  需要健康/重启计数时用 `inspect_container`。
- 搜索、状态筛选、分页全部走服务端（与 Web 列表同一口径），不在 MCP 层内存过滤。

返回：

```json
{
  "host": "prod-1",
  "items": [
    {
      "id": "3f2a…",
      "name": "web",
      "image": "nginx:1.27",
      "state": "running",
      "status": "Up 3 hours",
      "exitCode": null,
      "ports": [{ "containerPort": 80, "hostPort": 8080, "protocol": "tcp" }]
    }
  ],
  "total": 12,
  "limit": 50,
  "offset": 0
}
```

#### `inspect_container`

只返回精选字段：

```json
{
  "id": "3f2a…",
  "name": "web",
  "image": "nginx:1.27",
  "state": {
    "status": "running",
    "running": true,
    "paused": false,
    "health": "healthy",
    "startedAt": "2026-12-03T09:00:00Z",
    "restartCount": 0
  },
  "config": {
    "cmd": ["nginx", "-g", "daemon off;"],
    "entrypoint": ["/docker-entrypoint.sh"],
    "env": [
      { "name": "DB_PASSWORD", "value": "***" },
      { "name": "TZ", "value": "***" }
    ]
  },
  "mounts": [{ "type": "volume", "name": "web-data", "destination": "/data", "readOnly": false }],
  "networks": [{ "name": "bridge", "ipAddress": "172.17.0.2" }],
  "ports": [{ "containerPort": 80, "hostPort": 8080, "protocol": "tcp" }]
}
```

脱敏规则见下一节。

#### `get_container_logs`

```json
{
  "host": "prod-1",
  "container": "web",
  "tail": 100,
  "since": "2026-12-03T08:00:00Z"
}
```

返回：

```json
{
  "lines": [{ "seq": 1, "timestamp": "2026-12-03T08:00:01Z", "text": "..." }],
  "truncated": false,
  "tail": 100
}
```

- 不提供 `follow`：MCP 请求是短请求，跟随日志会让 HTTP 连接长期挂起。
- 不区分 stdout / stderr：现有 `ContainerService.GetLogsAsync` 返回的
  `ContainerLogLine(Seq, Timestamp, Line)` 没有流标签；MCP 层不另造一套解析。
- 单次输出硬上限 64 KiB / 500 行，超过时截断并置 `truncated=true`。
- 日志可能含敏感信息；该工具默认关闭，且描述里明确提示。

#### `stop_container`

```json
{ "host": "prod-1", "container": "web", "waitSeconds": 10 }
```

返回：

```json
{ "id": "3f2a…", "name": "web", "state": "exited", "alreadyStopped": false }
```

- 已停止的容器再 stop：按应用服务现有幂等语义返回成功，`alreadyStopped=true`。
- `waitSeconds` 缺省用应用服务默认值；超过 300 返回 1000。
- 工具注解：`Destructive=true`、`Idempotent=true`。

### 输出裁剪与脱敏

所有工具出参在离开 MCP 层之前经过统一的 `McpOutputSanitizer`：

1. **env 值遮蔽**：容器与镜像的 `Env` 统一转成 `[{ "name": "KEY", "value": "***" }]`；
   只解析第一个 `=`，保留键名，值一律 `***`。不返回「前 3 位 + 后 3 位」，避免短值被还原。
2. **不返回原始 inspect**：不返回 `Config.Env` 原数组、`build args`、`History[].CreatedBy`、
   registry 认证配置、容器内 `/proc` 相关字段。
3. **标签选择性保留**：容器 labels 可能含 compose 项目/服务/版本等有用信息，但值同样可能是密钥；
   首版只返回 `com.docker.compose.project` / `service` / `oneoff` 三个键。
4. **大小上限**：单次工具结果序列化后不超过 64 KiB；列表用分页，日志用行数 + 字节双上限。
5. **空值语义**：没有值返回 `null`，不返回 `""` 让人误以为「值为空字符串」；
   未配置健康检查返回 `"none"`，不返回 `null`（与现有 `ContainerHealthStatus.None` 契约一致）。

### 主机解析与授权

工具入参里的 `host` 是主机名。统一的解析函数：

```csharp
// 伪代码：MCP 层不直接碰 Docker，只负责解析与授权
var host = await accessor.ResolveAsync(args.Host, ct);          // 1300 HostNotFound
await permissions.EnsurePermissionAsync(currentUser.UserId!.Value, host.Id, requiredPermission, ct);
```

要点：

- `ResolveAsync` 不区分大小写；工具返回的 `host` 统一用库里的规范名，避免模型拿 `PROD-1` 再调一次时对不上。
- 不把 `host.Id` 的 Guid 暴露给模型；模型只需要 `host` 名称。
- `EnsurePermissionAsync` 的 `hostId` 是 Guid（`host.Id`），不是主机名；
  这是 `IPermissionChecker` 的现有签名，别把名称传进去。
- 容器级 RBAC 由 `ContainerAuthorizationService.EnsureForUserAsync` 在应用服务内部完成；
  MCP 层不重复实现，也不绕过。

### 工具目录

`McpToolCatalog` 是唯一事实源，至少包含：

| 字段 | 说明 |
|---|---|
| `Name` | MCP 工具名，稳定、蛇形 |
| `Group` | `read` / `diagnostics` / `write` |
| `RequiredPermission` | `null` 或权限常量 |
| `RequiresHost` | 是否必须有 `host` 入参 |
| `IsWrite` | 是否写工具 |
| `Description` | 给模型看的说明，包含风险与边界 |
| `InputSchema` / `OutputSchema` | 由 SDK 从方法签名生成；目录只做一致性校验 |

`ListToolsHandler` 用当前 `HttpContext.User` 计算可用集合；`/api/v1/mcp/info` 复用同一个
`GetAvailableToolsAsync`，只返回数量与名称，不返回 schema。这样前端显示的「已启用 N 个工具」
与客户端实际看到的一致。

> 如果锁定的 SDK 版本没有稳定的 `ListToolsHandler` 扩展点，就退化为「每个工具体内检查，
> 并在 `tools/list` 的过滤器里复用同一个 `IsAvailable`」；**不要**在两个地方各写一份判定。

## 配置

`appsettings.json`：

```json
{
  "Mcp": {
    "Enabled": true,
    "AllowWrite": false,
    "EnabledGroups": ["read"],
    "AllowedHosts": ["localhost", "127.0.0.1", "::1"],
    "MaxPageSize": 100,
    "MaxLogLines": 500,
    "RateLimit": {
      "PermitsPerMinute": 120
    }
  }
}
```

| 键 | 默认 | 说明 |
|---|---|---|
| `Mcp:Enabled` | `true` | `false` 时不映射 `/mcp`；`/api/v1/mcp/info` 仍可访问 |
| `Mcp:AllowWrite` | `false` | 写工具硬联锁；`false` 时写工具不下发、不可执行 |
| `Mcp:EnabledGroups` | `["read"]` | 允许的工具组；未知组启动失败 |
| `Mcp:AllowedHosts` | 回环三项 | Host 白名单；空数组表示「只允许回环」，不是「允许全部」 |
| `Mcp:MaxPageSize` | `100` | 所有列表工具的 `limit` 上限；小于 1 或大于 100 启动失败（应用服务的硬上限就是 100） |
| `Mcp:MaxLogLines` | `500` | 日志行数上限；与 64 KiB 字节上限同时生效 |
| `Mcp:RateLimit:PermitsPerMinute` | `120` | 每用户每令牌每分钟工具调用上限；0 表示不限制（不推荐） |

环境变量按标准层级写法：

```bash
Mcp__AllowWrite=false
Mcp__EnabledGroups__0=read
Mcp__EnabledGroups__1=diagnostics
Mcp__AllowedHosts__0=whalefleet.example.com
```

`AllowedHosts` 语义：

- 只接受裸主机名/IP，可带端口；比较时忽略端口与大小写。
- 拒绝 `*`、URL、路径、通配后缀；需要多域名就逐条列出。
- 未命中返回 **421 Misdirected Request**，并在响应体里给出当前 Host 与配置键名，
  方便运维排错，但**不**回显完整配置。
- 反向代理必须透传原始 Host；若代理把 Host 改写成内部地址，把内部地址也加入白名单。

## 前端

设置页仍是单路由 `/settings`，新增两张 `SectionCard`，不新增路由。

### 访问令牌卡片

- 所有已登录用户可见；列出自己的令牌：名称、前缀、创建时间、最后使用、过期时间、状态。
- 「创建令牌」对话框：名称、有效期（30 / 90 / 180 / 365 天），提交后展示**一次性明文**。
- 一次性明文对话框：
  - 等宽字体显示，提供复制按钮；
  - 明确提示「关闭后无法再次查看」；
  - 关闭即从组件状态清除，不写 localStorage / Pinia 持久化 / 日志。
- 撤销：行内 `IconActionButton`（`tone="danger"`、`label` 写「撤销」），二次确认带令牌名称；
  撤销后刷新列表，不保留旧状态。
- 空态：说明「AI 客户端需要 PAT 才能连接 MCP」并给创建入口。

### MCP 集成卡片

- 展示端点：`window.location.origin + "/mcp"`（只读 + 复制）。
- 状态：`enabled`、`allowWrite`、`enabledGroups`、当前用户可用工具数。
- 客户端配置片段：VS Code / Claude Desktop 两个 tab，复制按钮；令牌位置是占位符，不自动填入。
- 如果 `hostAllowed=false`，显示警告：当前 Host 不在 `Mcp:AllowedHosts`，并给出配置键名。
- 如果 `allowWrite=false`，用中性提示说明「当前只读；写工具需要管理员开启」，
  不要把它渲染成错误。
- 配置项本身（AllowWrite / 组）不是前端可改的开关；首版只读展示，改配置走环境变量。
  避免「界面上能点，但实际要重启才生效」的假开关。

### 前端类型与接口

`src/Whalefleet.UI/src/types/api.ts` 增加：

```ts
export interface PersonalAccessTokenItem {
  id: string
  name: string
  prefix: string
  createdAt: string
  lastUsedAt: string | null
  expiresAt: string
  status: 'active' | 'expired' | 'revoked'
}

export interface McpInfo {
  enabled: boolean
  endpoint: string
  allowWrite: boolean
  enabledGroups: string[]
  toolCount: number
  hostAllowed: boolean
  protocolVersion: string
}
```

- 错误码常量同步加 `1105` / `1106` / `1107` / `1504`。
- API 模块：`api/access-tokens.ts`、`api/mcp.ts`；不要塞进现有 `api/auth.ts` 之外的大文件。
- mock 要复刻「明文只出现一次」「撤销后立即失效」「过期状态」三个语义；
  不要只返回成功空对象。

### 新接口 `GET /api/v1/mcp/info`

这是路线图之外唯一新增的 API，用于让设置页展示真实状态（否则前端只能猜配置）。

```json
{
  "enabled": true,
  "endpoint": "/mcp",
  "allowWrite": false,
  "enabledGroups": ["read"],
  "toolCount": 9,
  "hostAllowed": true,
  "protocolVersion": "2026-07-28"
}
```

`toolCount` 是**当前调用者**在 `EnabledGroups` / `AllowWrite` / 权限三道过滤后实际能看到的数量；
示例里的 9 是默认只读组、无诊断组的值，不是目录总数（13）。

- 需要登录态（JWT），不需要管理员；`toolCount` 按当前用户权限计算。
- 不返回 PAT、不返回内部配置对象、不返回完整工具 schema。
- 失败按统一 `ApiResult`；不新增错误码。

## 测试

### 单元测试

| 对象 | 用例 |
|---|---|
| 令牌生成/解析 | 前缀正确；id 32 位十六进制；secret 不重复；解析拒绝缺段/多段/非法 base64url |
| PAT 服务 | 名称去空白、长度、控制字符、同用户重名、20 个上限、过期时间边界（5 分钟 / 365 天） |
| 令牌校验 | 正确 secret 通过；错误 secret 失败；撤销/过期/用户禁用分别返回对应结果；缓存命中不跳过版本检查 |
| 脱敏 | 容器 env、镜像 env、`KEY=`、`KEY=value=with=equals`、重复键、空值；只保留键名 |
| 输出上限 | 列表分页、日志行数/字节双上限、超限 `truncated=true` |
| 配置校验 | 未知组、空 AllowedHosts、非法端口、`MaxPageSize` 越界、`*` 通配 |

### 集成测试

全部使用现有 `ApiFactory` + 真实 SQLite；Docker 相关用例按现有集成测试的假守护进程/真实 socket
约定，不引入第二套夹具。

| 场景 | 断言 |
|---|---|
| 匿名 `POST /mcp` | 401 + JSON-RPC `-32001` + `data.code=1100`，响应不是 HTML |
| 用 JWT 调 `/mcp` | 401，不能把浏览器令牌当 PAT |
| 有效 PAT 初始化 | `initialize` 返回协议版本；`tools/list` 含只读工具，不含写工具 |
| 工具目录判定 | 组开关、AllowWrite、权限组合的矩阵；`tools/list` 与 `tools/call` 共用**全局闸门**，但权限拒绝分别落成 `1504`（未启用）与 `1502`（已启用但无权限）。目录在 `Api/Mcp`，所以这组用例放集成测试（UnitTests 不得引用 Api） |
| 撤销后立即调用 | 401 + `1105`；不需要重启、不需要等缓存过期 |
| 过期 PAT | 401 + `1106` |
| 未知 tokenId | 401 + `1107`，不泄露「是否存在」 |
| viewer 调 `stop_container` | 若写开关已开：`isError=true` + `1502`；且该工具不在 `tools/list` |
| AllowWrite=false | 写工具不在 `tools/list`；直接 `tools/call` 返回 `1504` |
| 组关闭 | `diagnostics` 关闭时日志工具不下发；直接调用 `1504` |
| 主机不存在 | `1300`；主机不可达 `1301`；无权限 `1501` |
| 容器不存在 | `1401`；已停止再 stop 幂等成功 |
| env 脱敏 | `inspect_container` / `inspect_image` 的值全是 `***`，键名保留 |
| 日志上限 | `tail=1000` 被夹到 `Mcp:MaxLogLines=500`；输出超 64 KiB 时 `truncated=true` |
| Host 伪造 | `Host: evil.example` 返回 421，且不进入 SPA 回退 |
| SPA 排除 | `GET /mcp` 在错误方法/无认证时返回 JSON/404，不返回 `index.html` |
| MCP 状态接口 | 登录用户 `GET /api/v1/mcp/info` 返回 200；`toolCount` 与同一用户 `tools/list` 长度一致；未登录 401 |
| MCP 关闭 | `Mcp:Enabled=false` 时 `/mcp` 返回 404（不是 HTML），`/api/v1/mcp/info` 报告 `enabled=false` |
| PAT 管理权限 | 用户 A 不能 list/revoke 用户 B 的令牌；撤销别人的 id 返回 1107 |
| 创建响应 | 只出现一次明文；list 响应不含 `token` / `secret_hash`；审计无明文 |
| 用户禁用 | 该用户 PAT 下一次调用被拒（1108 或 1100），不要求重启 |

### 手工验收

1. VS Code 配 `.vscode/mcp.json`，启动 Copilot agent mode，确认能看到主机与容器，
   并成功执行一次 `inspect_container`。
2. 用 viewer 账号建 PAT，确认 `tools/list` 中没有写工具；直接构造 `stop_container` 调用得到 1502。
3. 管理员保持 `Mcp:AllowWrite=false`，确认写工具完全不下发；改成 `true` 并重启后出现。
4. `inspect_container` 的 `DB_PASSWORD` 与 `TZ` 都显示 `***`，但键名都保留。
5. 用 `curl -H 'Host: evil.example'` 请求 `/mcp`，得到 421。
6. 设置页撤销 PAT，下一次 MCP 调用得到 1105。
7. 用 `curl` 直接 `GET /mcp`，确认不是 200 + HTML。

## 实施顺序

每一刀都应能单独构建、单独跑测试；不要等所有代码写完再验。

| 顺序 | 切片 | 产出 | 完成标志 |
|---|---|---|---|
| 1 | 配置与错误码 | `McpOptions` + 校验、`McpRoutes`、1105/1106/1107/1504、5 处同步 | 守卫测试通过；非法配置启动失败 |
| 2 | PAT 持久化 | `0018` 迁移、仓储、令牌生成/校验、应用服务 | 单元测试覆盖生成/校验/边界；迁移从 0017 连续 |
| 3 | PAT API | 三端点 + DTO + 审计 | 集成测试覆盖创建/列表/撤销/越权 |
| 4 | PAT 认证与管道 | 认证处理器 + 中间件 + AccountSession 跳过 + SPA 排除 | 匿名/JWT/有效 PAT/撤销/过期/Host 六类集成测试 |
| 5 | MCP 骨架 | 包引用、`AddMcpServer`、`MapMcp`、`/api/v1/mcp/info` | `initialize` 与空 `tools/list` 可用；`/mcp` 不返回 HTML |
| 6 | 只读工具 | 目录、dispatcher、主机解析、`list_hosts` / `list_containers` / `inspect_container` / 镜像 / 卷 / 网络 / Compose | 按权限过滤；env 脱敏；分页上限 |
| 7 | 诊断与写工具 | 日志、start/stop/restart、双闸、限流、审计 | 组开关/写开关矩阵；1502/1504 正确 |
| 8 | 前端 | 两张卡片、类型、API、i18n、mock | 创建一次明文、撤销、MCP 状态展示；`pnpm lint/test/build` |
| 9 | 文档与验收 | api-spec/features/roadmap 链接、手工验收记录 | 6 条路线图验收 + 本文手工清单通过 |

依赖关系：2 依赖 1；3 依赖 2；4 依赖 2；5 依赖 1、4；6/7 依赖 5；8 依赖 3、5；9 最后。

## 风险与未决

| 风险 | 影响 | 应对 |
|---|---|---|
| SDK 2.x 的扩展点在 2.4 之后变化 | `ListToolsHandler` / 会话选项可能改名 | 锁定版本；把 SDK 调用集中在 `Mcp/` 一层，工具实现不直接依赖 SDK 细节 |
| Argon2 每次校验成本高 | 高频工具调用 CPU/内存抖动 | 30 秒校验缓存 + 每次查行；限流；压测 120 req/min |
| 反向代理改写 Host | 正常请求被 421 | 文档要求透传原始 Host；设置页给出 `hostAllowed` 警告与配置键 |
| 客户端不支持自定义 Authorization 头 | 某些客户端无法接入 | 首版明确不支持；不引入 query token |
| 模型误调写工具 | 生产容器被停 | 默认只读 + `AllowWrite` 硬联锁 + `Destructive` 注解 + 工具描述写清后果 + 客户端确认 |
| 日志含密钥 | 通过诊断工具外泄 | 诊断组默认关；描述提示；64 KiB 上限；不建议对不可信用户开启 |
| `tools/list` 每次查权限 | 首包变慢 | `IPermissionChecker` 的 Scoped 缓存 + 一次 `GetEffectivePermissionsAsync`；必要时 30 秒用户级缓存，但写工具仍实时查 |
| 无状态模式下客户端期望会话 | 客户端复用 `Mcp-Session-Id` 失败 | 明确 `Stateless`；不返回 session id；文档说明每次请求独立 |
| 首版不允许永不过期 | 部分 CI 场景不便 | 最长 365 天 + 轮换；后续版本再评估「永不过期 + 强制轮换提醒」 |

未决问题（实施前拍板）：

1. `stop_container` 的 `waitSeconds` 是否暴露？本稿倾向暴露，默认交给应用服务，上限 300。
2. 是否为 `get_container_logs` 增加 `stream` 过滤（stdout/stderr）？首版全给，避免参数膨胀。
3. 是否把 `inspect_container` 的 `labels` 从「三个 compose 键」放宽？首版从严，后续按需求加。
4. `Mcp:Enabled` 默认 `true` 是否合适？若担心额外攻击面，可在首发版本的发布说明中建议默认关闭；
   当前设计选择「默认开启但只读 + 必须 PAT + 默认只信回环 Host」。

## 验收对照

| 路线图验收 | 本稿落点 |
|---|---|
| VS Code 用 `/mcp` + PAT 列出主机、查看运行中容器 | 工具 6、客户端片段、手工验收 1 |
| viewer 调 `stop_container` 返回 1502，工具不在 `tools/list` | 工具目录判定 + 集成测试 |
| `AllowWrite=false` 时写工具完全不下发 | 双闸 + `tools/list` 过滤 + 集成测试 |
| env 值遮蔽、键名保留 | `McpOutputSanitizer` + 脱敏测试 |
| 伪造 Host 返回 421 | `McpHostValidator` + 集成测试 |
| 撤销 PAT 后下一次调用 1105 | 认证每次查行 + 缓存版本校验 + 集成测试 |

## 附：错误码新增

| 码 | 名称 | 分类 | 默认文案 | HTTP |
|---|---|---|---|---|
| `1105` | `PersonalAccessTokenRevoked` | Authentication | 个人访问令牌已撤销 | 401 |
| `1106` | `PersonalAccessTokenExpired` | Authentication | 个人访问令牌已过期 | 401 |
| `1107` | `PersonalAccessTokenNotFound` | Authentication | 个人访问令牌不存在 | 401 |
| `1504` | `McpToolDisabled` | Permission | 该 MCP 工具未启用 | 403 |

同步点：`ErrorCodes.cs`、`ErrorCodeCatalog.cs`、`ErrorHttpStatus.cs`、
`UnitTests/Common/ErrorCodesTests.cs`、`IntegrationTests/Errors/ErrorHttpStatusTests.cs`、
`docs/api-spec.md`，以及前端 `types/api.ts`。

`1504` 只作为 **MCP 工具错误**出现（HTTP 200 + `isError: true`）；`ErrorHttpStatus.cs`
里仍登记 403 是为了满足「每个错误码都要有 HTTP 语义」的守卫测试，不代表 `/mcp` 会回 403。

## 附：一次完整调用的形状

```text
POST /mcp
Authorization: Bearer wfpat_1a2b…_…
Content-Type: application/json

{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{
  "name":"inspect_container",
  "arguments":{"host":"prod-1","container":"web"}
}}
```

成功（HTTP 200）：

```json
{
  "jsonrpc": "2.0",
  "id": 1,
  "result": {
    "content": [{ "type": "text", "text": "{\"id\":\"3f2a…\",\"name\":\"web\",…}" }],
    "structuredContent": {
      "id": "3f2a…",
      "name": "web",
      "config": { "env": [{ "name": "DB_PASSWORD", "value": "***" }] }
    },
    "isError": false
  }
}
```

权限不足（HTTP 200，协议内错误）：

```json
{
  "jsonrpc": "2.0",
  "id": 1,
  "result": {
    "content": [{ "type": "text", "text": "无权操作该容器（1502）" }],
    "structuredContent": { "error": { "code": 1502, "message": "无权操作该容器" } },
    "isError": true
  }
}
```
