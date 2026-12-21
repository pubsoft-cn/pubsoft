# PubSoft API 速查 — 源码核对版

> 核对基准：pubsoft-cn/pubsoft 仓库 main——**基准版本号单一来源是 `scripts/preflight.py` 的
> `SKILL_BASELINE`**，本文不重复声明（重复即漂移源）。README 示例与真实接口可能漂移，
> 本表以源码为准。装配错配有编译期分析器（PUBSOFT039/063-066，随包分发）兜底。
> 表中 `alpha.N 起/实证` 是版本化历史断言——永久携带验证版本，与基准版本号无关。

## 命名空间精确表（消费者最容易卡的地方）

**结构正解在 anatomy「csproj 装配矩阵」——装配层靠 `<Using Include>` 预引后，
本节大部分内容你根本不该用到**。本节是预引之外的残余场景（非预引项目/类库层/
非常规包引用）的人工备援。

**规则（alpha.32/dev 起升级为铁律）：装配入口命名空间 == 包名**——所有 DI 注册/
管道扩展方法已扁平化到各包根命名空间（用户挑战驱动的框架修正：子空间例外全部消除）。
装配层写注册代码，引了包就有命名空间，不存在猜测。
**版本断层注意**：alpha.31 及以前，五个扩展点住子空间（`.AspNetCore.Authentication`/
`.Authorization`/`.Auditing`、`.EF.Migrations`/`.Auditing`），OAuth 住 `PubSoft.OAuth`、
EdgeClient 住 `PubSoft.Edge`——消费旧包按此考古；dev/alpha.32+ 一律包名即命名空间。
**实现类型不住根空间**：选项类/接口等仍可能在子命名空间——装配代码不碰它们；
碰到了按全限定补 using，这是正常成本不是摩擦。

**.NET 平台急救两件**（Host 用 Web SDK+ImplicitUsings 后自动消失——没消失=csproj 装配错了）：
`StatusCodes.Status403Forbidden` 须 `using Microsoft.AspNetCore.Http`；
`[Authorize]`/controller 族在 `Microsoft.AspNetCore.Mvc`/`.Authorization`。

## 编译错误归并纪律（打地鼠反模式解药——实证痛点：每轮只修第一屏错误）

build 红后**先全量读错误再动手**：按错误码聚类，同因同修一次性灭一类——
CS0103/CS0246/CS1061 批量出现八成是同一个 using 缺失，修一处十处同愈；
不要错误列表第一屏修完就重 build，那是在用编译器当分页器。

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
PubSoft.AspNetCore.Docs                 AddPubSoftApiDocs/MapPubSoftApiDocs/ApiDocsOptions
                                        (Add 只注册, Map 才暴露——两个都要; minimal API 宿主须
                                        显式 IncludeNonActionEndpoints=true, 否则目录静默为空)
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
    o.SymmetricKeyId = "dev-hs-1";         // 对称模式务必显式决策 — 半配置启动告警, 别留中间态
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
// 默认从 JWT claim "tid"/"tenant_id" 解析; ReadHeader=false 默认(头可伪造, 仅信得过的网关后开)
// ⚠ 多租户宿主必须同步: AddAuthenticatedSubjectAccessor("sub", issuer, tenantClaimType: "tid")
//   不传 = subject.TenantId 恒 null ≠ 解析真值 → 静默全量 403 无日志(陷阱 T5, 第一多租户陷阱)
// Action<HttpContextTenantOptions>? configure 可配解析规则

// member 环境作用域 (PubSoft.Domain):
services.AddSingleton<AmbientMemberScopeContext>();
services.AddSingleton<IMemberScopeContext>(sp => sp.GetRequiredService<AmbientMemberScopeContext>());
// AmbientMemberScopeContext.Change(long? memberId, bool isMemberScoped = true) → IDisposable (AsyncLocal)

// 请求管线建作用域 — 框架机制, 勿手写中间件 (using PubSoft.AspNetCore):
app.UsePubSoftMemberScope();               // 默认 "sub" claim; 变体 UsePubSoftMemberScope("member")
// 必须在认证之后; 归属与过滤同源由结构承载 (写入 MemberId ≠ 作用域即运行时拒绝)
```

## Dev 端点门控

```csharp
// using PubSoft.AspNetCore;
app.MapDevelopmentOnlyPost("/dev/token", handler);   // Get 变体同族
// Development 外端点根本不注册——结构上不存在, 非文档约定
// staging opt-in: 配置 PubSoft:DevEndpoints:Enabled=true
// 判据 API: DevelopmentOnlyEndpointRouteBuilderExtensions.DevelopmentEndpointsEnabled(endpoints)
// MVC controller 侧对应物: [DevelopmentOnly] + AddPubSoftDevelopmentOnlyControllerConvention(env)
```

## 权限

```csharp
// using PubSoft.Authorization;
public enum PermissionFlags : byte { None=0, Query=1, Create=2, Modify=4, Delete=8, /* 高位含审计访问等 */ }

// 端点声明 (attribute 元数据, 可被过滤器读取):
endpoint.WithMetadata(new RequirePermissionAttribute(moduleKey, flags, clientCode = ""));
// 或 MVC: [RequirePermission("items", PermissionFlags.Create)]

// services 侧规范注册 (必需! 注册 PermissionAuthorizationService + 启动验证器):
services.AddPubSoftPermissionAuthorization();   // IServiceCollection 扩展 — 缺 accessor/tenant 启动即炸
// 手动 AddScoped<PermissionAuthorizationService>() 拿不到启动验证器 — 别手动

// 过滤器挂载:
group.AddPubSoftPermissionAuthorization();   // RouteGroupBuilder 扩展
endpoint.AddPubSoftPermissionAuthorization(); // RouteHandlerBuilder 扩展
// (同名扩展三种 receiver: IServiceCollection 装服务, RouteGroup/Handler 挂过滤器 — 都要)

// 定义提供器 (模块清单, 编译期验证):
public interface IPermissionDefinitionProvider { IReadOnlyList<PermissionDefinition> GetDefinitions(); }
// PermissionDefinition 是 sealed record: required ModuleKey/Flags/DisplayName,
// 可选 ClientCode/Description/ApiPaths/FrontendRoutes — 对象初始化器构造, 集合表达式返回
// ApiPaths 元素格式 "METHOD /path" (如 "GET /api/items") — 格式错启动即炸, 写对即可
// 注册表: new PermissionDefinitionRegistry(IEnumerable<IPermissionDefinitionProvider>) — 重复键构造期爆炸

// 授予提供器 (宿主实现):
public interface IPermissionGrantProvider
{
    Task<IReadOnlyList<PermissionGrant>> GetGrantsAsync(
        long subjectId, long? tenantId, CancellationToken cancellationToken);
}
new PermissionGrant(long? tenantId, string moduleKey, PermissionFlags flags,
    uint extensionFlags = 0, IEnumerable<string>? customPermissions = null, string clientCode = "");
// ⚠ tenantId 精确匹配, null 非通配(陷阱 T6): 多租户宿主必须用 GetGrantsAsync 入参 tenantId,
//   照模板写 null = 全量拒权(fail-closed 但系统死)
```

**无 admin bypass** — 未声明/未授予即拒绝，provider 异常传播且绝不视为允许。

## 数据范围（DataScope — 角色中介维度可见性）

member-scope 之外的第二套行级可见性机制——**可见性不按"行为者即归属人"而按角色×维度授权时用它**：
登记员代登记/管理员监督/所有权可转移/部门级共享, 都是这个形状。(误用 member-scope 见陷阱 T7)

```csharp
// 类型全部在 PubSoft.Domain(core); EF 集成在 PubSoft.EntityFrameworkCore
// RoleDataScope — EF 实体: 角色→维度 id 授权行(IsAll 通配, 租户感知)
// IDataScopeDimensionRegistry — 维度名白名单注册表(未注册维度求值=空集 fail-closed)
services.AddSingleton<IDataScopeDimensionRegistry>(_ =>
{
    var r = new DataScopeDimensionRegistry();
    r.Add("asset_owner");   // 维度名 = 业务可见性维度(如资产负责人)
    return r;
});

// 求值(应用服务层, 每请求一次):
var scopes = await roleDataScopeProvider.GetRoleScopesAsync(subjectId, tenantId, ct);
var allowed = new DataScopeAccessEvaluator(dimensions).GetAllowedIds("asset_owner", scopes);
// 返回语义三态: null=不限制(IsAll) / 空集=维度未知或无授权(fail-closed) / id 集=白名单

// 生产 provider: EfCoreRoleDataScopeProvider<TDbContext> — 在 PubSoft.EntityFrameworkCore 命名空间(同包同 ns)
//   经 SubjectPermissionRole×PermissionRole×RoleDataScope 三表解析, 角色授权全库化
// demo/轻量 provider: 自实现 IRoleDataScopeProvider 从 claims 解析(与内存授权提供器同 pattern)
```

**纪律**：谓词在应用服务层统一施加, 不是逐查询可选——数据范围没有全局过滤器形态
(维度是业务语义, 框架无法知道实体哪个字段映射哪个维度), 每少施一处就是一个泄漏面。
与权限位图的分工: 权限位管"能不能做"(操作), 数据范围管"能看哪些行"(可见性), member-scope
管"行为者即归属人"的个人文档——三者各管一段, 混用即事故。

## EF Core 持久化

```csharp
// using PubSoft.EntityFrameworkCore;
public class AppDbContext : PubSoftDbContext   // 构造:
// (DbContextOptions, ITenantContext, IMemberScopeContext? = null, TimeProvider? = null, ISaveChangesHook? = null)
```

行为契约：
- `IMultiTenant` 实体：`TenantId` 缺失 → SaveChanges 自动赋值；查询自动过滤
- `IMemberScoped` 实体：**MemberId 不自动赋值**（traps T1）；在 member scope 内查询自动过滤
- `ISoftDelete`（**不是** ISoftDeletable）：三件套 `IsDeleted`/`DeleterId`/`DeletionTime`；Delete 转软删；全局过滤器隐藏；`IgnoreQueryFilters()` 恢复。便利基类 `FullAuditedEntity<TKey>` 已内置
- 审计落库：`AddPubSoftEfCoreAuditPersistence<TDbContext>()`（包 `PubSoft.EntityFrameworkCore`,
  **命名空间在 `.Auditing` 子空间**——using 缺失即编译错, 响亮但别猜错方向）+
  `AddPubSoftAuditChangeCapture()`；实体 `AuditLogRecord`/`AuditEntityChangeRecord` 在 `.Auditing` 子命名空间

## 审计（两条独立管道，验收分别断言）

```csharp
// 管道一 — 请求级 (中间件 → AuditLogRecord):
// using PubSoft.AspNetCore;  (注意: 不在 .Auditing 子命名空间!)
services.AddPubSoftAudit(o =>             // IStartupFilter 自动挂载, 无需再调 UsePubSoftAudit()
{
    o.CaptureClientIp = true;             // 捕获标志默认全关 (隐私最小化), 取证场景 opt-in
    o.CaptureUserAgent = true;
    o.CaptureActor = true;
});
// using PubSoft.AspNetCore.Auditing;
services.AddCurrentSubjectAuditActor();   // 审计 actor 从已认证主体解析

// 管道二 — 实体级 (ISaveChangesHook → AuditEntityChangeRecord):
// using PubSoft.EntityFrameworkCore;
services.AddPubSoftAuditChangeCapture();  // 注册 hook — DbContext ctor 必须透传, 实体必须映射
// (ctor 不透传 = PUBSOFT063; OnModelCreating 漏 ConfigurePubSoftAuditPersistence = PUBSOFT065)
```

捕获面：方法/路径/状态码/耗时/成功位 + opt-in 的 clientIp/userAgent/actor；
实体级：变更前后值对比。
alpha.31 起 `CaptureRequestBody`/`CaptureResponseBody` 可 opt-in 捕获报文体（默认仍关）——
**存量宿主升级必须先落库迁移再加二进制**：`AuditLogRecord` 新增 nullable text 列,
未迁移的库每条审计 insert 静默失败(仅每请求一条 warning)。新建 EnsureCreated 宿主无此问题。
RPC 式端点证据不在 EF tracker 时,用 `[AuditRowRequired]`/`RequireAuditRow()` 显式声明——
否则无证据成功请求默认不产生审计行(故意,不是 bug)。

**事务一致性(alpha.31 源码复验成立)**:内置审计=请求结束后经隔离 DbContext 另起
SaveChanges 写入,与业务写入**非同事务**——设计理由源码落字(防止连带提交业务残留)。
审计写异常仅 LogWarning 吞掉,请求不受影响,且无 fail-closed opt-in;`[AuditRowRequired]`
只是行存在性控制(防噪音省略),**不是写失败强制**。审计与业务同生共死语义有合规要求时
须自建同事务审计——alpha.30 的 negative finding 在 alpha.31 源码级全面维持
(复验日 2026-12-21,路径: AuditMiddleware.cs finalization catch / EfCoreAuditSnapshotSink
隔离实例 / AuditScope._rowRequired 仅控行存在)。

## 框架已有类型勿重造（重造=撞名+双份真相——clinic-v1a 实证 CS0104 ×13）

```
PubSoft.Core      DomainException(sealed): ctor(message) / ctor(message, inner);
                  StatusCode 属性(int init)默认 400, 冲突类用 409, 出 4xx 钳回 400——
                  领域/应用层业务异常直接用它, 别再写自己的 DomainException。
                  sealed 不可子类; dev-stream 起有 Code 属性(string? init)——
                  机器可读错误码(如 "appointment_conflict")写入即透传进 error/errorCode 响应字段,
                  前端按码分支的正解。alpha.31 及以前无此属性——反射确认在场再用
PubSoft.Core      Guard 静态守卫(NotNull/Against 族) — 参数校验勿手写 if-throw 样板
PubSoft.Domain    DomainException 不在此! 异常在 Core 不在 Domain——记准, 猜错又是 CS0234
```

## Result / ResultError 精确形状（臆测即 CS0023/CS0104——反射 dump 级）

```
PubSoft.Core (命名空间, 两类型同住):
public readonly struct Result<T>           ← 值类型!不是 class
  bool IsOk { get; }
  T Value { get; }                          ← IsOk=false 时访问 throw
  ResultError Error { get; }                ← struct 永不为 null, 无 ?. 无 null 判断
  static Result<T> Ok(T) / Fail(string code, string msg) / Fail(ResultError)
  Result<TNext> Map/Bind(...)
  T Unwrap(T fallback)
  implicit operator Result<T>(T value)      ← 返回值可直接 return value

public readonly struct ResultError(string code, string message)   ← 也是值类型!
  string Code / string Message
```

**CS0023 `?` 不能作用**: 你把 ResultError 当可空引用类型——它是 struct。
判失败用 `result.IsOk` 不判 `Error != null`（恒真编译警告或错误）。
**CS0104 二义性**: 你的项目/其他库也有 `Result<>` 撞名——不要 using 双引,
用别名 `using PsResult = PubSoft.Core.Result<object>;` 或全限定。
（Mac 开卷钻实证: 此族错误 27 例, 全属臆测形状+撞名, 本节即回填）

## ID / 金额 / 主键纪律

- `IIdGenerator.NextId()`（`PubSoft.Core`）→ Snowflake long，实体配置 `ValueGenerated.Never()`
- 金额统一 `decimal` + `HasPrecision(18, 2)`
- 禁止 GUID 主键——聚簇索引随机页分裂 + 索引体积翻倍 + 审计放大，实测可达数据体积 90%
