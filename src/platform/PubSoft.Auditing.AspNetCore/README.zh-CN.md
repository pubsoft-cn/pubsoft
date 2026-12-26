---
purpose: PubSoft.Auditing.AspNetCore 的包级宿主指南
audience: 集成方宿主开发者
owner: PubSoft 维护者
last-reviewed: 2026-12-26
---

# PubSoft.Auditing.AspNetCore

[English](https://github.com/pubsoft-cn/pubsoft/blob/main/src/platform/PubSoft.Auditing.AspNetCore/README.md) | **简体中文**

基于 [PubSoft.Auditing.EntityFrameworkCore](../PubSoft.Auditing.EntityFrameworkCore/README.md) 审计持久化的 Minimal-API 查询端点——严格查询解析、租户 fail-closed 隔离、敏感载荷默认抑制。授权模型永不被预设：mapper 返回约定构建器，宿主自挂策略。

## 范围与保障

端点强制的内容：

- **严格解析**——类型化参数解析失败回 400 并带显式消息；`keyword` 超长回 400；时间区间倒置回 400。任何输入都不会退化成静默的部分查询。
- **租户 fail-closed**——行按环境租户上下文隔离。无租户上下文时返回空集，除非端点在映射时静态开启 `IncludeAllTenants`——跨租户读是按端点的部署决策，永远不是查询参数，客户端无法从外部拨动。detail 查询对跨租户行回 404，与不存在不可区分：行存在性永不跨租户泄漏。
- **敏感载荷抑制**——`detail`、`requestBody`、`responseBody` 与变更行 `propertiesJson` 默认不出现在 wire 上，除非按端点显式开启 `ExposeSensitivePayloads`。载荷捕获可能携带业务数据，安全侧必须是默认。同一决策同时支配 keyword 搜索：抑制态下 keyword 过滤器永不搜索 `detail`——不能读载荷的调用方不应持有对载荷内容的布尔推断 oracle。
- **no-store**——两个端点均发 `Cache-Control: no-store`，审计数据永不可缓存。
- **装配 fail-closed**——未注册 `AddPubSoftAuditQuery<TDbContext>()` 即映射，在 map 时抛错而非首个请求时。

刻意交予宿主的内容：**全部授权**。端点在路由层是匿名的，直到宿主挂上策略。本包不附带权限位或账号层级模型——见"宿主剩余职责"。

## 装配

```csharp
builder.Services.AddPubSoftAuditQuery<MyDbContext>();   // 读侧，EF 包

app.MapPubSoftAuditLogs<MyDbContext>("/myapp/audit-logs")
   .RequireAuthorization("audit-readers");             // 宿主自有的策略
```

平台管理员面（无租户调用方跨租户读）是独立的映射、独立的策略：

```csharp
app.MapPubSoftAuditLogs<MyDbContext>("/platform/audit-logs", options =>
       options.IncludeAllTenants = true)
   .RequireAuthorization("platform-admins");
```

组合宿主按域各映射一个 pattern——各域的行留在各自的存储里：

```csharp
app.MapPubSoftAuditLogs<IdentityDbContext>("/identity/audit-logs").RequireAuthorization("audit-readers");
app.MapPubSoftAuditLogs<OrdersDbContext>("/orders/audit-logs").RequireAuthorization("audit-readers");
```

## 查询面

`GET {pattern}`——分页列表，查询参数（全部可选）：

| 参数 | 类型 | 含义 |
|---|---|---|
| `entityType` | string | 精确实体类型匹配（穿透变更行） |
| `changeKind` | 枚举名 | `Created`/`Updated`/`Deleted`，大小写敏感 |
| `subjectId` | string | 精确操作主体匹配——存储的主体 claim 值，不一定是数字 |
| `success` | `true`/`false` | 结果过滤 |
| `startedAfter` / `startedBefore` | ISO-8601 | 时间区间；倒置回 400 |
| `category` / `action` / `targetType` / `traceId` / `httpMethod` / `pathPrefix` | string | 精确匹配；`pathPrefix` 为请求路径前缀匹配 |
| `keyword` | string | 路径/目标名/detail 的关键词匹配，上限 `MaxKeywordLength`（默认 200）——超长回 400 |
| `keywordMatch` | 枚举名 | `Substring`（默认，不可索引）或 `Prefix`（可索引） |
| `skip` / `take` | integer | 偏移分页，clamp 至 0-10000 / 1-100 |
| `includeTotalCount` | `true`/`false` | 默认 true；false 跳过精确计数，`totalCount` 报 -1 |

`GET {pattern}/{id}`——含实体变更的 detail；缺失或跨租户回 404。

wire 契约：JSON camelCase；null 字段整体省略。`changeKind` 按名序列化。计数被跳过时 `totalCount` 为 -1。detail 形状仅在 `ExposeSensitivePayloads` 开启时才含 `detail`/`requestBody`/`responseBody`/`entityChanges[].propertiesJson`——否则这些属性不出现。

## 选项

| 选项 | 默认 | 含义 |
|---|---|---|
| `ExposeSensitivePayloads` | `false` | detail 响应输出载荷捕获——仅在操作员级授权后开启 |
| `IncludeAllTenants` | `false` | 无租户调用方跨租户读——作为独立特权端点映射，永不是逐请求输入 |
| `MaxKeywordLength` | 200 | 超长 keyword 回 400；界限 16-1024 |

## 宿主剩余职责

- **授权完全归你。** 不要在不挂 `.RequireAuthorization(...)` 的情况下映射任何端点。审计行泄漏运维细节——端点永远不可匿名可达。
- **载荷捕获纪律在本包上游。** `Detail`/`RequestBody`/`ResponseBody` 里落什么由捕获期决定（脱敏、截断）；`ExposeSensitivePayloads` 只控制已捕获内容的 wire 暴露。
- **留存与归档**在持久化层配置，不在此。
- **主体解析**——端点原样返回存储的主体 id/名称；对用户目录的解析是宿主职责。

## 公共 API 面

_由 `PublicAPI.Unshipped.txt` 生成（PublicApiAnalyzers 强制）。_

<!-- pubsoft:api-surface:start -->

Machine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -- --sync`).

**Registration**

| Method |
|---|---|
| `MapPubSoftAuditLogs` |

**(options & records)**

`Action`, `Category`, `ChangedAt`, `ClientIp`, `Detail`, `DurationMilliseconds`, `EntityChanges`, `EntityId`, `EntityType`, `ExposeSensitivePayloads`, `FailureCode`, `HttpMethod`, `IncludeAllTenants`, `IsAdministrator`, `Items`, `MaxKeywordLength`, `PropertiesJson`, `RequestBody`, `RequestPath`, `ResponseBody`, `StartedAt`, `StatusCode`, `SubjectId`, `SubjectName`, `Success`, `TargetId`, `TargetName`, `TargetType`, `TenantId`, `TotalCount`, `TraceId`, `UserAgent`

<!-- pubsoft:api-surface:end -->
