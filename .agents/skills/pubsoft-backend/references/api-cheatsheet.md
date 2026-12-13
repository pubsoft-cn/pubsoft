# PubSoft API 速查 — 源码核对版

> 核对基准：pubsoft-cn/pubsoft 仓库源码（alpha.29 时代）。README 示例与真实接口可能漂移，
> 本表以源码为准。covers: 所列源码路径。

## 命名空间精确表（消费者最容易卡的地方）

```
PubSoft.Core                            IIdGenerator
PubSoft.DependencyInjection             AddPubSoftIdGenerator(workerId)  ← 不在 Core!
PubSoft.Domain                          IMemberScoped/IMultiTenant/ISoftDelete/ITenantContext
                                        AmbientMemberScopeContext/AmbientTenantContext
                                        FullAuditedEntity<TKey>
PubSoft.Authentication                  SubjectClaimDialect  ← 不在 AspNetCore.Authentication!
PubSoft.Authentication.Jwt              JwtSigning (ImportSymmetricKey/CreateAccessToken)
PubSoft.Authentication.Jwt.AspNetCore   AddPubSoftJwtBearer/PubSoftJwtBearerOptions
PubSoft.Authorization                   PermissionFlags/PermissionGrant/IPermissionGrantProvider
                                        IPermissionDefinitionProvider/PermissionDefinition(Registry)
                                        RequirePermissionAttribute
PubSoft.AspNetCore                      AddPubSoftTenantContext/AddPubSoftAudit/UsePubSoftAudit
                                        AuditMiddlewareOptions
PubSoft.AspNetCore.Authentication       AddAuthenticatedSubjectAccessor/AddCurrentSubjectAccessor
PubSoft.AspNetCore.Authorization        AddPubSoftPermissionAuthorization (组/端点扩展)
PubSoft.AspNetCore.Auditing             AddCurrentSubjectAuditActor
PubSoft.EntityFrameworkCore             PubSoftDbContext/ISaveChangesHook
                                        AddPubSoftEfCoreAuditPersistence/AddPubSoftAuditChangeCapture
PubSoft.EntityFrameworkCore.Auditing    ConfigurePubSoftAuditPersistence/AuditLogRecord
                                        AuditEntityChangeRecord
```

**框架没有 `NullTenantContext`** — 单租户/dev 用 `AmbientTenantContext`（默认 null=宿主上下文），
多租户用 `AddPubSoftTenantContext()`。自己发明类型是走弯路。

## 认证装配

```csharp
// using PubSoft.Authentication.Jwt.AspNetCore;
services.AddAuthentication().AddPubSoftJwtBearer(o =>
{
    o.Issuer = "your-issuer";              // 必填, ValidateIssuer=true
    o.Audience = "your-audience";          // 必填, ValidateAudience=true; 空 audience 启动诊断会警告
    o.SymmetricKey = keyBytes;             // >= 32 字节 (256bit), 不足启动即抛
    o.SymmetricKeyId = "dev-hs-1";         // 对称模式务必显式决策 — 见 traps T1
    // 三选一互斥: SymmetricKey / JwksJson / MetadataAddress — 多选少选都启动即抛
}, scheme);                                // 可选 scheme 名
```

框架内置事实：`MapInboundClaims=false`（claim 不重映射，`"sub"` 保持 `"sub"`）·
`ValidateLifetime=true` · `RequireExpirationTime=true` · `ClockSkew` 可配 ·
`CheckDenylist=true` 时必须先注册 `ITokenDenylist`（`AddPubSoftMemoryTokenDenylist`/`Redis`）否则启动即抛。

## 主体解析

```csharp
// using PubSoft.AspNetCore.Authentication;
services.AddAuthenticatedSubjectAccessor(
    subjectClaimType: "sub",               // token 中主体 id 的 claim 名
    trustedIssuer: issuer,
    tenantClaimType: null);                // → IAuthenticatedSubjectAccessor (权限过滤器依赖)

services.AddCurrentSubjectAccessor(dialect, trustedIssuer);  // → ICurrentSubjectAccessor (富claim, 可选)
// SubjectClaimDialect: 声明式 claim 映射类, 必填 SubjectId, 可选 TenantId/Name/Email/ClientId/Roles
// — 不假定任何 claim 约定, 反魔法设计
```

## 租户 / Member

```csharp
// using PubSoft.AspNetCore;
services.AddPubSoftTenantContext();        // → ITenantContext, HttpContext 解析
// Action<HttpContextTenantOptions>? configure 可配解析规则

// member 环境作用域 (PubSoft.Domain):
services.AddSingleton<AmbientMemberScopeContext>();
services.AddSingleton<IMemberScopeContext>(sp => sp.GetRequiredService<AmbientMemberScopeContext>());
// AmbientMemberScopeContext.Change(long? memberId, bool isMemberScoped = true) → IDisposable (AsyncLocal)
```

## 权限

```csharp
// using PubSoft.Authorization;
public enum PermissionFlags : byte { None=0, Query=1, Create=2, Modify=4, Delete=8, /* 高位含审计访问等 */ }

// 端点声明 (attribute 元数据, 可被过滤器读取):
endpoint.WithMetadata(new RequirePermissionAttribute(moduleKey, flags, clientCode = ""));
// 或 MVC: [RequirePermission("items", PermissionFlags.Create)]

// 过滤器挂载:
group.AddPubSoftPermissionAuthorization();   // RouteGroupBuilder 扩展
endpoint.AddPubSoftPermissionAuthorization(); // RouteHandlerBuilder 扩展

// 定义提供器 (模块清单, 编译期验证):
public interface IPermissionDefinitionProvider { IReadOnlyList<PermissionDefinition> GetDefinitions(); }
// PermissionDefinition 是 sealed record: required ModuleKey/Flags/DisplayName,
// 可选 ClientCode/Description/ApiPaths/FrontendRoutes — 对象初始化器构造, 集合表达式返回
// 注册表: new PermissionDefinitionRegistry(IEnumerable<IPermissionDefinitionProvider>) — 重复键构造期爆炸

// 授予提供器 (宿主实现):
public interface IPermissionGrantProvider
{
    Task<IReadOnlyList<PermissionGrant>> GetGrantsAsync(
        long subjectId, long? tenantId, CancellationToken cancellationToken);
}
new PermissionGrant(long? tenantId, string moduleKey, PermissionFlags flags,
    uint extensionFlags = 0, IEnumerable<string>? customPermissions = null, string clientCode = "");
```

**无 admin bypass** — 未声明/未授予即拒绝，provider 异常传播且绝不视为允许。

## EF Core 持久化

```csharp
// using PubSoft.EntityFrameworkCore;
public class AppDbContext : PubSoftDbContext   // 构造:
// (DbContextOptions, ITenantContext, IMemberScopeContext? = null, TimeProvider? = null, ISaveChangesHook? = null)
```

行为契约：
- `IMultiTenant` 实体：`TenantId` 缺失 → SaveChanges 自动赋值；查询自动过滤
- `IMemberScoped` 实体：**MemberId 不自动赋值**（traps T3）；在 member scope 内查询自动过滤
- `ISoftDelete`（**不是** ISoftDeletable）：三件套 `IsDeleted`/`DeleterId`/`DeletionTime`；Delete 转软删；全局过滤器隐藏；`IgnoreQueryFilters()` 恢复。便利基类 `FullAuditedEntity<TKey>` 已内置
- 审计落库：`AddPubSoftEfCoreAuditPersistence<TDbContext>()`（`PubSoft.EntityFrameworkCore`）+
  `AddPubSoftAuditChangeCapture()`；实体 `AuditLogRecord`/`AuditEntityChangeRecord` 在 `.Auditing` 子命名空间

## 审计（两条独立管道，验收分别断言）

```csharp
// 管道一 — 请求级 (中间件 → AuditLogRecord):
// using PubSoft.AspNetCore;  (注意: 不在 .Auditing 子命名空间!)
services.AddPubSoftAudit(o =>             // IStartupFilter 自动挂载, 不要再调 UsePubSoftAudit() (T9)
{
    o.CaptureClientIp = true;             // 捕获标志默认全关 (隐私最小化), 取证场景 opt-in
    o.CaptureUserAgent = true;
    o.CaptureActor = true;
});
// using PubSoft.AspNetCore.Auditing;
services.AddCurrentSubjectAuditActor();   // 审计 actor 从已认证主体解析

// 管道二 — 实体级 (ISaveChangesHook → AuditEntityChangeRecord):
// using PubSoft.EntityFrameworkCore;
services.AddPubSoftAuditChangeCapture();  // 注册 hook — 但 DbContext ctor 必须透传 (T11)!
// 且 OnModelCreating 必须调 ConfigurePubSoftAuditPersistence() 否则表不存在 (T8)
```

捕获面：方法/路径/状态码/耗时/成功位 + opt-in 的 clientIp/userAgent/actor；
实体级：变更前后值对比。

## ID / 金额 / 主键纪律

- `IIdGenerator.NextId()`（`PubSoft.Core`）→ Snowflake long，实体配置 `ValueGenerated.Never()`
- 金额统一 `decimal` + `HasPrecision(18, 2)`
- 禁止 GUID 主键——聚簇索引随机页分裂 + 索引体积翻倍 + 审计放大，实测可达数据体积 90%
