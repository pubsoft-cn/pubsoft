# 审计取证（查错）手册 — 最强查错面的正确使用

> 审计的价值不在写进去，在查出来。装配审计只是上半场——事发时能不能三分钟回答
> "谁干的/怎么变成这样的/为什么失败"，才是审计系统的验收。本册是查错侧全谱。

## 心智模型：两条管道回答两类问题

| 管道 | 行 | 回答 |
|---|---|---|
| 请求级 | `AuditLogRecord` | **发生了什么**——谁在何时对何路径做了什么请求，成败/耗时/失败码/actor |
| 实体级 | `AuditEntityChangeRecord` | **数据怎么变成这样的**——哪个实体哪个属性从什么值变成什么值 |

连接脊：`AuditEntityChangeRecord.AuditLogId` 外键——实体变更挂在请求行下。
**一次事故的全貌 = 1 条请求行 + 其下 N 条变更行**。两管道装配独立、验收独立，
但取证时是一个故事的两半。

## 查询唯一正路：AuditLogQueryService（别手写 EF 直查）

```csharp
// 注册(持久化一件套已含, 包 PubSoft.Auditing.EntityFrameworkCore——lift 后新家, 注册零 using): services.AddPubSoftEfCoreAuditPersistence<TDbContext>();
// 消费: 手动 new AuditLogQueryService<TDbContext>(dbContext)——无 DI 注册, 测试与生产同构
var page = await auditQuery.GetListAsync(new AuditLogQueryFilter
{
    SubjectId = uid,                       // EntityType/ChangeKind/SubjectId/Success/
    StartedAfter = now.AddDays(-7),        // StartedAfter/Before/Category/Action/
    Success = false,                       // TargetType/TraceId/Keyword/HttpMethod/PathPrefix
}, cancellationToken);   // 或参数形: GetListAsync(entityType:..., skip:0, take:20, includeAllTenants:false, ...)
```

内建防线（绕过它们=自拆）：
- **tenant fail-closed**：无 tenant 上下文查询返回空——除非显式 `includeAllTenants: true` opt-in 平台级跨租户读。
  "审计查不到东西"的第一嫌疑不是没写入，是你没有 tenant 上下文
- **MaxSkip=10_000 钳制**——深分页被钳不是 bug；大时间窗用 StartedAfter/Before 收窄
- **keyword 默认子串匹配不可走索引**——大表取证传 `AuditKeywordMatch.Prefix` 保索引列可用
- 排序稳定：`StartedAt` 降序 + `Id` tiebreak；`includeTotalCount:false` 时 TotalCount=-1（省精确计数）

手写 `dbContext.Set<AuditLogRecord>()` 直查丢全部防线——除非你在写运维工具且知道自己在干什么。

## 取证菜谱（高频事故形态）

**"这个实体谁改的/怎么变成这样的"**——实体史重建：
```
filter: EntityType + (TargetId 或变更行 EntityId) → 变更行按时间排
每行: Kind + PropertiesJson(前后值对比) + AuditLog 导航回溯操作者/路径/TraceId
```
注意 `CaptureValues=false`（默认）时只有属性名没有值——**需要值重建必须事前 opt-in，事后补不了**。

**"这个请求为什么失败"**——异常取证：
```
filter: TraceId (有 trace 时) 或 Success=false + 时间窗 + PathPrefix
```
**读 `FailureCode` 列不看 StatusCode**——异常行语义在 FailureCode（500 只是外壳）。

**"这个用户这段时间干了什么"**——actor 行为线：`SubjectId` + 时间窗；越权侦察反向用——
`Success=false` + `SubjectId` = 某人全部被拒操作（403 拒绝本身也进审计——越权取证闭环）。

**"审计本身健不健康"**——审计写失败仅 LogWarning 吞掉（故意，见 cheatsheet 事务节）：
静默丢审计的探测不靠查询靠监控——warning 率告警是运维件不是查询件。

## 取证就绪清单（事发前必须就位——事后全补不了）

| 项 | 不开的后果 | 姿势 |
|---|---|---|
| `CaptureActor` | "谁干的"列全空——审计变哑日志 | 取证场景 opt-in（T3 隐私默认） |
| `AddCurrentSubjectAuditActor` | actor 列无归属 | 装配件，非 opt-in |
| `CaptureClientIp/UserAgent` | 异地/异常客户端侦察无据 | 按合规口径 opt-in |
| `CaptureValues=true` | 实体史只有属性名无前后值——"改成了什么"永远无解 | 取证诉求存在即开 |
| 敏感脱敏核验 | 取证变泄密 | T11：PasswordHash 等 24 名默认脱敏；别赋值式清空默认集 |
| 归档节奏 | 查错窗口被 retention 截断 | `ArchiveStartedBeforeAsync` export-before-delete——归档文件是冷取证面 |

## TraceId 是跨面脊骨

审计行 `TraceId`、异常响应 `traceId`/`correlationId`、日志 trace——同一根脊。
用户报障拿响应里的 traceId → `filter: TraceId` 一行命中完整请求行+全部实体变更。
**交付时若前端不展示/不记录 traceId，取证链断在最后一公里**——错误页必须显示它。

## 反模式

- ❌ 取证时才发现 capture flags 全关——就绪清单是部署验收件不是事后补救件
- ❌ 用 `IgnoreQueryFilters` 直查软删/tenant 过滤表——绕过即越权读；审计查询走 QueryService 内建语义
- ❌ 大表 substring keyword 摸底排查——全表扫描拖垮生产库取证现场变二次事故
- ❌ 只看请求行不看变更行（或反过来）——事故全貌是两半拼的
