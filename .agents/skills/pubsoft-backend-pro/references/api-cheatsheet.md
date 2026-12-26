# PubSoft API 速查 — 源码核对版

> 核对基准：pubsoft-cn/pubsoft 仓库 main——**基准版本号单一来源是 `scripts/preflight.py` 的
> `SKILL_BASELINE`**，本文不重复声明（重复即漂移源）。README 示例与真实接口可能漂移，
> 本表以源码为准。装配错配有编译期分析器（PUBSOFT039/063-066，随包分发）兜底。
> 表中 `alpha.N 起/实证` 是版本化历史断言——永久携带验证版本，与基准版本号无关。

## 命名空间三层秩序（lift 后新铁律——dev.20261223+/alpha.33 起）

**框架 lift 把命名空间摩擦类从结构上消灭了**（九轮对照钻实证 missing-namespace 是
第一摩擦类后的框架级修复）。新秩序三层分治：

```
层1 DI注册/中间件扩展 → 零 using 时代
   全部住 Microsoft.Extensions.DependencyInjection / Microsoft.AspNetCore.Builder
   —— Host 项目 ImplicitUsings 预引这两个, 引了包扩展就直接可用, 任何 PubSoft
      using 都不需要写。CS0234 在注册面成为历史
层2 ModelBuilder 映射扩展 → using = 包名(未动)
   ConfigurePubSoftIdentityUsers/UserLogins 住 PubSoft.EntityFrameworkCore
   ConfigurePubSoftAuditPersistence 住 PubSoft.Auditing.EntityFrameworkCore(新包!)
   —— 接收方是 ModelBuilder 不在隐式对里, using 照写但位置=包名可猜
层3 业务类型(接口/选项/实体) → using 照旧各住其家
   选项类/实体/接口不搬家——写业务代码碰到了按全限定补, 正常成本不是摩擦
```

**包归属大变（lift 迁家三件，引用错了 csproj 层雪崩）**：
- 审计持久化：`AddPubSoftEfCoreAuditPersistence`/`AddPubSoftAuditChangeCapture`/
  实体 `AuditLogRecord`/`AuditEntityChangeRecord` → **新包 `PubSoft.Auditing.EntityFrameworkCore`**
  （原在 PubSoft.EntityFrameworkCore 内——EFCore 已瘦身纯原语化）
- 权限/数据范围/安全存储 EF 提供器：`AddPubSoftEfCorePermissionGrantProvider`/`Manager`/
  `AddPubSoftEfCoreRoleDataScopeProvider`/`AddPubSoftEfCoreRefreshTokenFamilyStore`/
  `AddPubSoftEfCoreTokenDenylist` → **`PubSoft.Security.EntityFrameworkCore`**
- 审计契约（`IAuditScope`/`[AuditSensitive]`）原地不动 `PubSoft.Auditing`（已归 platform 带）

**版本断层注意**：alpha.32 及以前注册扩展住各包根命名空间（需手写 using），
alpha.31 及以前更有五个子空间例外——消费旧包按考古处理；本表描述 lift 后秩序。
**层级带常识**：capability 带（技术无关契约+机制）不引用 integration 带（EF/Redis 提供器）——
自定义存储/提供者永远不被拖入 EF/Redis 依赖；选型引包时 `PubSoft.{能力}` 是契约、
`PubSoft.{能力}.{技术}` 是提供器，按需要的技术引后者。

**.NET 平台急救两件**（Host 用 Web SDK+ImplicitUsings 后自动消失——没消失=csproj 装配错了）：
`StatusCodes.Status403Forbidden` 须 `using Microsoft.AspNetCore.Http`；
`[Authorize]`/controller 族在 `Microsoft.AspNetCore.Mvc`/`.Authorization`。

## 编译错误归并纪律（打地鼠反模式解药——实证痛点：每轮只修第一屏错误）

**骨架先行编译绿——大爆炸写作是 token 黑洞**（capab-v1 实证：盲写 64% 会话后
首 build 75 错雪崩，一个漏引用放大成几十条下游错误）。正确序列：
1. 建 sln+全部项目+**先接线全部 PackageReference/ProjectReference**——一个业务字不写
2. 每层放一个最简文件（实体骨架/空服务/Program 最小装配）即首 build——**必须绿**
3. 此后每写完一个内聚单元（一个聚合/一个服务/一个控制器）就 build——
   错误永远是个位数，修复成本线性而非雪崩
4. 引用错配的雪崩特征：CS0234(命名空间不存在,实则包没引)/CS0246 成片跨项目——
   先查 csproj 引用拓扑再修 using，顺序反了白忙

**运行时同规——启动骨架先行**（capab-v2 实证：注册验证是即抛式,串行发现链
denylist→连接串→probe→DI 每环烧 2-3 turns）。编译绿后：
1. 最小 Program.cs（最简装配+`dotnet run` 起得来）先冒烟——**起不来立刻修,
   不写下一行业务**
2. 此后每接入一个能力件跑一次启动——配错永远单发曝光
3. 启动诊断件首批接入——`IStartupDiagnostics` 聚合报告一次把全装配姿态摊开,
   比逐次撞注册异常便宜一个量级

build 红后**先全量读错误再动手**：按错误码聚类，同因同修一次性灭一类——
CS0103/CS0246/CS1061 批量出现八成是同一个 using 缺失，修一处十处同愈；
不要错误列表第一屏修完就重 build，那是在用编译器当分页器。

**类型位置表（层3 业务类型 using 用；注册扩展零 using 不入表）**：

```
包                                     类型(写业务代码需 using 包同名命名空间)
PubSoft.Core                           IIdGenerator
PubSoft.Domain                         IMemberScoped/IMultiTenant/ISoftDelete/ITenantContext
                                       AmbientMemberScopeContext/AmbientTenantContext
                                       FullAuditedEntity<TKey>
PubSoft.Authentication                 SubjectClaimDialect  ← 不在 AspNetCore.Authentication!
PubSoft.Authentication.Jwt             JwtSigning (ImportSymmetricKey/CreateAccessToken)
PubSoft.Authorization                  PermissionFlags/PermissionGrant/IPermissionGrantProvider
                                       IPermissionDefinitionProvider/PermissionDefinition(Registry)
                                       RequirePermissionAttribute
PubSoft.AspNetCore                     AuditMiddlewareOptions
PubSoft.AspNetCore.Docs                ApiDocsOptions
                                       (AddPubSoftApiDocs+MapPubSoftApiDocs 零 using;
                                       但 Add 只注册 Map 才暴露——两个都要; minimal API 宿主须
                                       显式 IncludeNonActionEndpoints=true, 否则目录静默为空)
PubSoft.EntityFrameworkCore            PubSoftDbContext/ISaveChangesHook
PubSoft.Auditing.EntityFrameworkCore   AuditLogRecord/AuditEntityChangeRecord ← lift 新家
                                       ConfigurePubSoftAuditPersistence(ModelBuilder扩展, using=包名)
PubSoft.Auditing                       IAuditScope/IAuditLogWriter/[AuditSensitive] (契约, 原地)
PubSoft.Security.EntityFrameworkCore   EfCoreRoleDataScopeProvider 等 EF 提供器实现 ← lift 新家
```

**框架没有 `NullTenantContext`** — 单租户/dev 用 `AmbientTenantContext`（默认 null=宿主上下文），
多租户用 `AddPubSoftTenantContext()`。自己发明类型是走弯路。

## 认证装配

```csharp
// 注册零 using(lift 后); 包 PubSoft.Authentication.Jwt.AspNetCore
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


**主体吊销纪元（alpha.34 新）**——密码改/账号停用/全端登出的 security-stamp 语义:
`CheckRevocationEpoch` 拒绝 `iat` 早于等于纪元的 token, post-epoch 重登录放行。
与 denylist 不可互换（deny 是永 ban, 连新 session 一起杀）。**每个纪元写必须配对
`RefreshTokenFamilyService.RevokeSubjectAsync`**——否则 pre-epoch refresh 链继续铸
post-epoch access token, 纪元被架空。三 flavor: memory(单实例)/Redis(多实例)/EF(无 Redis 持久)。

## 账号面装配（login/refresh/logout——组合层全源码核对，深度指南见 identity-surface.md）

```csharp
// ── DI：refresh 族两件都要(store 缺席时服务解析 fail-closed 爆炸) ──
// 注册零 using; Redis store 包 PubSoft.Security.Redis, EF store 包 PubSoft.Security.EntityFrameworkCore(lift 新增)
services.AddPubSoftRedisRefreshTokenFamilyStore(connectionMultiplexer);   // 多实例必须; 单实例可 AddPubSoftMemoryRefreshTokenFamily()
services.AddPubSoftRefreshTokenFamilyService();                            // → RefreshTokenFamilyService

// ── EF：用户实体映射(opt-in, 不自动建表, 迁移宿主生成) ──
// using PubSoft.EntityFrameworkCore;  ← ModelBuilder 扩展在层2, using 照写
modelBuilder.ConfigurePubSoftIdentityUsers();       // (TenantId, NormalizedUserName) 唯一索引+tenant/软删过滤器
modelBuilder.ConfigurePubSoftIdentityUserLogins();  // (TenantId, LoginProvider, ProviderKey) 唯一索引+UserId 查询索引
```

```csharp
// ── login 组合五部曲(宿主应用服务层) ──
var verdict = PasswordHasher.VerifyAndRehash(password, user?.PasswordHash ?? dummyHash);
//   static 类——Hash(pw, iterations=600_000) / Verify / VerifyAndRehash(透明升级) / NeedsRehash
//   返回 readonly record struct PasswordVerificationResult(bool Succeeded, string? ReplacementHash)
user.IsLockedOut(now);                                          // 锁定先查——宿主责任, 框架不强制
user.RecordAccessFailure(maxFailedAttempts, lockoutDuration, now);   // 失败计数状态机
user.ResetAccessFailures();                                     // 成功清零
var access  = JwtSigning.CreateAccessToken(keyMaterial, issuer, audience, claims, ttl);  // ttl<=1天强制
var refresh = await refreshFamily.IssueAsync(subject, ct);      // → RefreshTokenIssue

// ── refresh 旋转：verdict 五态全处理 ──
var r = await refreshFamily.RotateAsync(presentedToken, ct);
//   RefreshRotationResult(Verdict, NewToken, FamilyId)——注意是 NewToken 不是 Token
//   Verdict: Rotated / ReuseDetected(框架已自动灭族, 你只拒绝) / FamilyRevoked / Expired / Unknown

// ── logout：双撤销 ──
await refreshFamily.RevokeFamilyAsync(familyId, ct);     // 单设备
await refreshFamily.RevokeSubjectAsync(subject, ct);     // 全设备→int 撤销数
```

**security stamp 缝**：`IdentityUser.SetPasswordHash/RemovePassword` 自动轮换 `SecurityStamp`，
但 token 验证侧比对是**宿主责任**——stamp 进 access claim+验证管道比对，否则改密后旧 token 照用。
Host 级用户(TenantId=null)唯一性受 provider NULL 索引语义影响——选定数据库后实测，别假设。

## 主体解析

```csharp
// 注册零 using(lift 后); 包 PubSoft.AspNetCore.Authentication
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
// 注册零 using(lift 后); 包 PubSoft.AspNetCore
services.AddPubSoftTenantContext();        // → ITenantContext, HttpContext 解析
// 默认从 JWT claim "tid"/"tenant_id" 解析; ReadHeader=false 默认(头可伪造, 仅信得过的网关后开)
// ⚠ 多租户宿主必须同步: AddAuthenticatedSubjectAccessor("sub", issuer, tenantClaimType: "tid")
//   不传 = subject.TenantId 恒 null ≠ 解析真值 → 静默全量 403 无日志(陷阱 T5, 第一多租户陷阱)
// Action<HttpContextTenantOptions>? configure 可配解析规则

// member 环境作用域 (PubSoft.Domain):
services.AddSingleton<AmbientMemberScopeContext>();
services.AddSingleton<IMemberScopeContext>(sp => sp.GetRequiredService<AmbientMemberScopeContext>());
// AmbientMemberScopeContext.Change(long? memberId, bool isMemberScoped = true) → IDisposable (AsyncLocal)

// 请求管线建作用域 — 框架机制, 勿手写中间件 (中间件扩展零 using, lift 后):
app.UsePubSoftMemberScope();               // 默认 "sub" claim; 变体 UsePubSoftMemberScope("member")
// 必须在认证之后; 归属与过滤同源由结构承载 (写入 MemberId ≠ 作用域即运行时拒绝)
```

## Dev 端点门控

```csharp
// 注册零 using(lift 后); 包 PubSoft.AspNetCore
app.MapDevelopmentOnlyPost("/dev/token", handler);   // Get 变体同族
// Development 外端点根本不注册——结构上不存在, 非文档约定
// staging opt-in: 配置 PubSoft:DevEndpoints:Enabled=true
// 判据 API: DevelopmentOnlyEndpointRouteBuilderExtensions.DevelopmentEndpointsEnabled(endpoints)
// MVC controller 侧对应物: [DevelopmentOnly] + AddPubSoftDevelopmentOnlyControllerConvention(env)
```

## 权限

```csharp
// using PubSoft.Authorization;  ← 类型在层3, using 照写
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

// 生产 provider: EfCoreRoleDataScopeProvider<TDbContext> — lift 后迁 PubSoft.Security.EntityFrameworkCore 包
//   (注册扩展 AddPubSoftEfCoreRoleDataScopeProvider 零 using; 类型本身 using=包名)
//   经 SubjectPermissionRole×PermissionRole×RoleDataScope 三表解析, 角色授权全库化
// demo/轻量 provider: 自实现 IRoleDataScopeProvider 从 claims 解析(与内存授权提供器同 pattern)
```

**纪律**：谓词在应用服务层统一施加, 不是逐查询可选——数据范围没有全局过滤器形态
(维度是业务语义, 框架无法知道实体哪个字段映射哪个维度), 每少施一处就是一个泄漏面。
与权限位图的分工: 权限位管"能不能做"(操作), 数据范围管"能看哪些行"(可见性), member-scope
管"行为者即归属人"的个人文档——三者各管一段, 混用即事故。

## 机器面授权（client 能力矩阵 — alpha.34 新族）

```csharp
// 凭证(调用方是谁)在签发方注册表; 能力(调用方能做什么)在目标域——机器 token 只带纯身份,
// 授权不再能搭自声明 claim。手搓 per-client scope 表 + 闸过滤器 = 重造本族。
services.AddPubSoftEfCoreClientCapabilityStore<AppDbContext>();  // EF 提供器; host 迁移建表
services.AddPubSoftClientCapabilities();                          // 评估器(快照缓存默认 60s)
services.AddPubSoftClientCapabilityEnforcement();                 // HTTP 闸

// MVC:  [RequireClientCapability("order.query")]   —— 静态动作串, 未登记/停用/空名单/未列动作全拒
// minimal:  .RequireClientCapability("order.query")
```

- **维度化检查归服务层, 不打属性闸**——闸固定传 `dimensionValues: null`, 维度化 grant 的
  调用方会在服务层之前就被拒; 两种形状组合在同一端点是反模式
- **多副本必须共享分布式缓存车道**——memory 车道限单实例; 撤权是以 TTL 为上界的秒级
  传播语义, 永不是即时; 实例级 memory 的写失效只覆盖本实例
- 缓存故障姿态="正确但慢"(穿透存储, 语义不变)——告警看 cache-failed 警告率而非延迟拐点

## EF Core 持久化

```csharp
// using PubSoft.EntityFrameworkCore;  ← 类型在层3, using 照写
public class AppDbContext : PubSoftDbContext   // 构造:
// (DbContextOptions, ITenantContext, IMemberScopeContext? = null, TimeProvider? = null, ISaveChangesHook? = null)
```

行为契约：
- `IMultiTenant` 实体：`TenantId` 缺失 → SaveChanges 自动赋值；查询自动过滤
- `IMemberScoped` 实体：**MemberId 不自动赋值**（traps T1）；在 member scope 内查询自动过滤
- `ISoftDelete`（**不是** ISoftDeletable）：三件套 `IsDeleted`/`DeleterId`/`DeletionTime`；Delete 转软删；全局过滤器隐藏；`IgnoreQueryFilters()` 恢复。便利基类 `FullAuditedEntity<TKey>` 已内置
- 审计落库：`AddPubSoftEfCoreAuditPersistence<TDbContext>()` + `AddPubSoftAuditChangeCapture()`
  ——**lift 后包=`PubSoft.Auditing.EntityFrameworkCore`**（不再随 EFCore 原语包来！少引即 CS 雪崩）；
  注册扩展零 using；实体 `AuditLogRecord`/`AuditEntityChangeRecord` using=包名；
  ModelBuilder 侧 `ConfigurePubSoftAuditPersistence()` using 同包名

## 审计（两条独立管道，验收分别断言）

```csharp
// 管道一 — 请求级 (中间件 → AuditLogRecord):
// 注册零 using(lift 后); 包 PubSoft.AspNetCore
services.AddPubSoftAudit(o =>             // IStartupFilter 自动挂载, 无需再调 UsePubSoftAudit()
{
    o.CaptureClientIp = true;             // 捕获标志默认全关 (隐私最小化), 取证场景 opt-in
    o.CaptureUserAgent = true;
    o.CaptureActor = true;
});
// 注册零 using(lift 后); 包 PubSoft.AspNetCore.Auditing
services.AddCurrentSubjectAuditActor();   // 审计 actor 从已认证主体解析

// 管道二 — 实体级 (ISaveChangesHook → AuditEntityChangeRecord):
// 注册零 using; 包 PubSoft.Auditing.EntityFrameworkCore(lift 新家)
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

**实体级两个默认陷阱(alpha.32 源码复验)**:
1. `CaptureValues` 默认 **false**——实体变更行只有属性名没有前后值。要值必须
   `AddPubSoftAuditChangeCapture(o => o.CaptureValues = true)` 显式 opt-in。
   "审计有行但看不到改了什么"不是 bug 是隐私默认。
2. 敏感值脱敏双机制已内建——`SensitiveProperties` 默认集已覆盖 PasswordHash/
   SecurityStamp/Token/Secret/ApiKey 等 24 个常见凭证名(框架 IdentityUser 的
   PasswordHash 命中默认集,无需标注);自有敏感属性(身份证/银行卡/手机号按合规口径)
   标 `[AuditSensitive]`(PubSoft.Auditing)即脱敏为 "[REDACTED]"。
   **致命误操作**: `o.SensitiveProperties = new(){...}` 赋值式覆盖会清空默认集
   ——正确姿势是 `o.SensitiveProperties.Add(...)`。ExtJson 类聚合列无法按字段
   粒度脱敏——敏感数据进 ExtJson = 审计敞口,要么别放要么整列列名加入敏感集。


**查询面（alpha.34 新）**：`services.AddPubSoftAuditQuery<AppDbContext>()`（EF 包）注册读侧,
`endpoints.MapPubSoftAuditLogs<AppDbContext>("/api/audit-logs", o => …)` 挂严格解析 wire 端点——
查询参数畸形即 400 problem-details, 不透 storage 异常细节。挂端点前授权 posture 自行决定
（端点本身不带授权默认——裸挂=匿名可读的取证数据, 是事故不是姿势）。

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
- alpha.34 起审计/outbox 装配别名感知——注册了具体 `SnowflakeIdGenerator`（或经 `AddPubSoftIdGenerator`）即自动复用为 `IIdGenerator`，手工桥接行可删；纯别名永不创建/永不猜 worker id
- 金额统一 `decimal` + `HasPrecision(18, 2)`
- 禁止 GUID 主键——聚簇索引随机页分裂 + 索引体积翻倍 + 审计放大，实测可达数据体积 90%

## 对象映射（PubSoft.Mapping — entity↔DTO 日用件，勿引 AutoMapper 勿手写千行样板）

```
ObjectMapper.Map<Order, OrderDto>(order)          单件;null 源返回目标默认值
ObjectMapper.MapList<Order, OrderDto>(orders)     列表;源只枚举一次,引用型 null 元素保留
```
- **同名自动映射**——外加 `Ms` 后缀双向互认（`CreatedAt`↔`CreatedAtMs`）。
  除此之外**零扫描零发现**：名字对不上的必须显式注册，别指望魔法
- 显式注册（启动时一次，勿与请求赛跑——重注册会替换已编译委托）：
```csharp
ObjectMapper.Register<Order, OrderDto>(m => m
    .Map(d => d.DisplayName, s => s.Customer.Name)   // 嵌套取值的正路——mapper 不递归深拷
    .Const(d => d.Currency, "CNY")
    .Ignore(d => d.InternalNotes));
```
- 类型转换：`ObjectMapper.Convert<Money, string>(m => m.ToString())`——**进程级静态注册**。

**正确性语义（自造/滥用必错点）**：
1. **静态缓存=进程寿命**——转换器/映射表达式**禁止捕获 scoped 服务/租户/请求状态**，
   捕获即跨请求复用+对象常驻进程（缓存委托持有捕获对象不释放）
2. **`int`→`bool` 内建转换是反直觉的**：`0`→**true**，其他→false——DB 标志位场景
   极易踩反，拿不准就显式表达式
3. 数值/枚举转换**不做 checked 范围校验**——溢出静默截断；需要 fail-closed 的域校验
   走显式转换器
4. **AOT 注意**：隐式 `Map/MapList/Register` 标了 `RequiresDynamicCode`——Native AOT 目标
   用显式委托重载否则分析器警告刷屏
5. 不是深拷贝框架——嵌套对象不自动递归映射，要么显式表达式要么接受引用共享

## API 稳定性分层（lift 新增——升级任务的审计范围判据）

框架类型带 `ApiLevel` 标注四态：`Stable`（主版本内冻结）/ `Preview`（收敛中,变更带文档）/
`Experimental`（opt-in 探针）/ 未标注（诚实不承诺）。PUBSOFT067 分析器机械执法分层代数——
Stable 类型公开签名不暴露低层类型。**消费侧用法**：
- 升级审计从全量降分层——Stable 面跳过, 集中审 Preview/Experimental 消费点
- 自己代码依赖 Experimental 件 = 显式知情决策, 升级笔记必读该件条目
- 分层是 leaf-first 渐进采纳——未标注不等于不稳定, 是"尚未评级"的诚实中间态
