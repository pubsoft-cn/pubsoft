# PubSoft 陷阱簿 — 活陷阱版

> 集成前必读。症状→根因→正确姿势，每条经源码核对。
> 框架的异常消息是文档的一部分：失败后先完整读异常再动手。
>
> **本簿只收活陷阱**——框架已编译期/启动期强制的问题不在此列：
> 装配错配（缺 accessor/tenant/审计映射/hook 透传/权限模块键拼写）由 Roslyn 分析器
> 编译期报警（PUBSOFT039/063-066）+ 启动验证器异常兜底，两者都会精确告诉你修哪里。
> 看到异常照做即可，不需要文档。

## T1. member 不自动赋值 — 守卫拒绝 null 写入

**症状**：`Cannot write X with MemberId null outside the current member scope`。

**根因**：不对称设计——`TenantId` 缺失自动赋值，但 `MemberId` **不自动**（member 归属是
业务语义，框架拒绝猜测）。守卫正常，是集成者漏赋值。

**姿势**：写路径从已认证主体显式归属：

```csharp
var item = new Item {
    Id = ids.NextId(),
    MemberId = long.Parse(user.FindFirst("sub")!.Value),  // ← 显式!
};
```

后台服务无 HttpContext 时用环境作用域：`using var _ = memberScope.Change(ownerId);`

## T2. 命名地雷区 — 凭直觉猜名字必死

```
直觉 (其他框架的肌肉记忆)          框架真身
ISoftDeletable                   ISoftDelete (三件套 IsDeleted/DeleterId/DeletionTime)
NullTenantContext                不存在! 用 AmbientTenantContext (PubSoft.Domain)
Define/AddModule 流式注册         GetDefinitions() 返回 PermissionDefinition record 列表
DeletedAt                        DeletionTime
```

**不要猜，查**。cheatsheet 的命名空间表是唯一权威；拿不准用 reflection 枚举程序集
公开类型比猜三轮编译快。

## T3. 审计捕获标志 — 隐私最小化默认全关

**症状**：审计行有方法/路径/状态码，但 clientIp/userAgent/actor 全空。

**根因**：故意的——`CaptureClientIp`/`CaptureUserAgent`/`CaptureActor` 默认 false。

**姿势**：取证场景在 `AddPubSoftAudit(o => ...)` 里显式开。
业务语义字段（category/action/targetType）由业务方填充，管线只负责传输面事实。
**403 拒绝本身也会被记录**——越权取证闭环。

## T4. purge 正确姿势 — ExecuteDeleteAsync + 归属谓词重申

**根因**：`ISoftDelete` 实体的 `Remove`/`RemoveRange` 经 SaveChanges 一定转软删——
物理删除**只能**走 `ExecuteDeleteAsync`（绕过拦截管道是特性不是漏洞）。
但 `IgnoreQueryFilters` 连 member 过滤器一起关，**归属谓词必须显式重申**，
否则 purge 变跨用户清档：

```csharp
var purged = await db.Items.IgnoreQueryFilters()
    .Where(x => x.IsDeleted && x.MemberId == memberId)   // member 谓词重申, 安全关键!
    .ExecuteDeleteAsync(ct);
```

**验证纪律**：purge 验收必须查 SQL 物理行数，不能只看返回计数。

## T5. 环境摩擦（非框架责任）

- **launchSettings.json 覆盖端口**：`dotnet run` 读它，`ASPNETCORE_URLS` 被压过。
  验证/部署用 `--no-launch-profile`。
- **EF provider 版本对齐**：`Microsoft.EntityFrameworkCore.Sqlite` 版本须与目标框架一致。
- **软删后查询为空不是 bug**：全局过滤器隐藏 `ISoftDelete` 已删行；取证用 `IgnoreQueryFilters()`。
