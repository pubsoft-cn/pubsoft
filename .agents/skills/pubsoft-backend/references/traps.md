# PubSoft 陷阱簿

> 集成前必读。症状→根因→正确姿势，每条经源码核对。
> 框架的异常消息是文档的一部分：失败后先完整读异常再动手。

## T1. JWT kid 静默 401 — 最贵陷阱

**症状**：token 签名手动验算正确，但所有请求 401，服务器零日志。

**根因**：对称模式 `TryAllIssuerSigningKeys=false`。键解析：kid 空 → 回退唯一对称键（能验）；
kid 非空 → 必须与验证键 `KeyId` 精确 Ordinal 匹配，否则空键集 → 401。陷阱在**半配置中间态**：
token 带 kid（多数 JWT 库默认带）但验证侧没配 `SymmetricKeyId` → `KeyId=null` → 永不匹配。
这是故意的 fail-closed 键钉扎（为轮换留语义），不是 bug。

**姿势（二选一，不可半吊子）**：

```csharp
// A — dev 最简: 两侧都无 kid
o.SymmetricKey = keyBytes;            // 不设 SymmetricKeyId; 签发侧也不写 kid header

// B — 生产正确: kid 钉扎, 为轮换留路
o.SymmetricKey = keyBytes;
o.SymmetricKeyId = "dev-hs-1";        // 签发侧: new SymmetricSecurityKey(keyBytes) { KeyId = "dev-hs-1" }
```

**调试**：签名对却 401 → 先查 kid 三角（token header kid / 验证键 KeyId / 两侧一致性）。

## T2. 双 accessor 混淆 — 运行时才炸

**症状**：启动正常，首个带权限过滤器的请求 500：`Unable to resolve service for type
'IAuthenticatedSubjectAccessor'`。

**根因**：两个名字相似注册不同接口的扩展：

```
AddAuthenticatedSubjectAccessor(subjectClaimType, trustedIssuer, tenantClaimType?)
    → IAuthenticatedSubjectAccessor   ← 权限过滤器依赖这个!
AddCurrentSubjectAccessor(dialect, trustedIssuer)
    → ICurrentSubjectAccessor          ← 富 claim (name/email/roles) 场景, 互补非替代
```

**姿势**：`services.AddAuthenticatedSubjectAccessor("sub", issuer);` 权限链必需；
富 claim 需求再追加后者。注意 `MapInboundClaims=false`：token 里叫什么名就用什么名，
`"sub"` 不会变成 `ClaimTypes.NameIdentifier`。

## T3. member 不自动赋值 — 守卫拒绝 null 写入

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

## T4. 权限授予提供器签名 — README 示例有漂移

**姿势（源码核对版）**：

```csharp
Task<IReadOnlyList<PermissionGrant>> GetGrantsAsync(
    long subjectId, long? tenantId, CancellationToken cancellationToken);

new PermissionGrant(
    tenantId: null,                    // long? — null = 跨租户
    moduleKey: "items",                // 与 RequirePermissionAttribute 对齐
    flags: PermissionFlags.Query | PermissionFlags.Create,
    extensionFlags: 0,
    customPermissions: null,
    clientCode: "")
```

`PermissionFlags`：`Query=1, Create=2, Modify=4, Delete=8`（byte 位图，另有高位）。
端点声明 `.WithMetadata(new RequirePermissionAttribute("items", PermissionFlags.Create))`；
组挂过滤器 `group.AddPubSoftPermissionAuthorization()`。

## T4b. 命名地雷区 — 凭直觉猜名字必死

```
直觉 (其他框架的肌肉记忆)          框架真身
ISoftDeletable                   ISoftDelete (三件套 IsDeleted/DeleterId/DeletionTime)
NullTenantContext                不存在! 用 AmbientTenantContext (PubSoft.Domain)
Define/AddModule 流式注册         GetDefinitions() 返回 PermissionDefinition record 列表
DeletedAt                        DeletionTime
```

**不要猜，查**。cheatsheet 的命名空间表是唯一权威；拿不准用 reflection 枚举程序集
公开类型比猜三轮编译快。

## T5. 审计捕获标志 — 隐私最小化默认全关

**症状**：审计行有方法/路径/状态码，但 clientIp/userAgent/actor 全空。

**根因**：故意的——`CaptureClientIp`/`CaptureUserAgent`/`CaptureActor` 默认 false。

**姿势**：取证场景在 `AddPubSoftAudit(o => ...)` 里显式开（见 T9 的挂载纪律）。
业务语义字段（category/action/targetType）由业务方填充，管线只负责传输面事实。
**403 拒绝本身也会被记录**——越权取证闭环。

## T6. 环境摩擦（非框架责任）

- **launchSettings.json 覆盖端口**：`dotnet run` 读它，`ASPNETCORE_URLS` 被压过。
  验证/部署用 `--no-launch-profile`。
- **EF provider 版本对齐**：`Microsoft.EntityFrameworkCore.Sqlite` 版本须与目标框架一致。
- **软删后查询为空不是 bug**：全局过滤器隐藏 `ISoftDelete` 已删行；取证用 `IgnoreQueryFilters()`。

## T7. purge 假删除 — RemoveRange 被拦截成又一次软删

**症状**：purge 返回 `{"purged": 1}`，但 SQL 层面行还在——计数说谎。

**根因**：`ISoftDelete` 实体的删除被 SaveChanges 拦截管道**无条件**转软删 UPDATE——
即使行已软删，再"删"一次，物理行永远不死。

**姿势**：`ExecuteDeleteAsync` 绕过拦截管道。注意 `IgnoreQueryFilters` 连 member 过滤器
一起关，**归属谓词必须显式重申**，否则 purge 变跨用户清档：

```csharp
var purged = await db.Items.IgnoreQueryFilters()
    .Where(x => x.IsDeleted && x.MemberId == memberId)   // member 谓词重申, 安全关键!
    .ExecuteDeleteAsync(ct);
```

**验证纪律**：purge 验收必须查 SQL 物理行数，不能只看返回计数。

## T8. 审计表不存在 — 注册服务 ≠ 映射实体

**症状**：审计中间件在跑，但库里没有审计表；日志刷 `Audit finalization failed`。

**根因**：`AddPubSoftEfCoreAuditPersistence<TDbContext>()` 只注册**服务**，审计实体不进模型。

**姿势**：

```csharp
protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    base.OnModelCreating(modelBuilder);
    modelBuilder.ConfigurePubSoftAuditPersistence();   // using PubSoft.EntityFrameworkCore.Auditing
}
```

## T9. 审计选项双路径 — 显式挂载压制配置

**症状**：`AddPubSoftAudit(o => o.CaptureClientIp = true)` 配了，审计行里依然全空。

**根因**：`AddPubSoftAudit(configure)` 经 IStartupFilter **自动挂载**并携带选项；若又调
`app.UsePubSoftAudit()`（无参），显式挂载以默认全关选项获胜，自动挂载变穿透——配置静默死亡。

**姿势（二选一）**：

```csharp
// A (推荐): 只在 Add 配置, 不调 Use — 自动挂载生效
builder.Services.AddPubSoftAudit(o => { o.CaptureClientIp = true; /* ... */ });

// B: 需控制管道位置时, 同一选项实例显式传两处
var opts = new AuditMiddlewareOptions { CaptureClientIp = true, /* ... */ };
builder.Services.AddPubSoftAudit(o => { o.CaptureClientIp = true; /* ... */ });
app.UsePubSoftAudit(opts);
```

## T10. ApiPaths 格式 — 启动期 fail-fast（好消息型）

`PermissionDefinition.ApiPaths` 要求 `"METHOD /path"` 格式（如 `"GET /api/items"`）。
启动即炸而非上线后权限静默失效——这是 fail-closed 模范，写对格式即可。

## T11. 实体级审计静默为零 — ISaveChangesHook 没透传

**症状**：审计有请求级行，但实体变更表恒 0，无报错无警告。

**根因**：审计是**两条独立管道**——请求级走中间件，实体级走 `ISaveChangesHook`
（DI 注册 → DbContext 构造注入）。基座构造签名：

```csharp
// PubSoftDbContext:
(DbContextOptions, ITenantContext, IMemberScopeContext? = null,
 TimeProvider? = null, ISaveChangesHook? = null)
```

派生类 ctor 不声明第 5 参，DI 里注册的 `AuditChangeCaptureHook` 永远进不来。

**姿势**：

```csharp
public class AppDbContext(
    DbContextOptions<AppDbContext> options,
    ITenantContext tenantContext,
    IMemberScopeContext? memberScope = null,
    ISaveChangesHook? saveChangesHook = null)
    : PubSoftDbContext(options, tenantContext, memberScope, saveChangesHook: saveChangesHook)
```

**验证纪律**：审计验收必须**两条管道分别断言**——请求级行数 > 0 且实体级行数 > 0。
只测一条等于另一条死了都不知道。
