---
purpose: PubSoft.Authorization 包级接入指南
audience: 集成方宿主开发者
owner: PubSoft 维护组
last-reviewed: 2026-12-18
---

# PubSoft.Authorization

[English](README.md) | **简体中文**

`PubSoft.Authorization` 提供框架无关的权限元数据、查找与基于宿主授权数据的评估。不认证调用方、不存储授权、不解析用户角色。`PubSoft.AspNetCore` 提供 opt-in Minimal API 端点过滤器——非全局中间件，MVC controller 由独立的 MVC filter 覆盖。

## 定义与注册权限

实现 `IPermissionDefinitionProvider` 并在应用组装期传给 `PermissionDefinitionRegistry`：

```csharp
using PubSoft.Authorization;

public sealed class UserPermissions : IPermissionDefinitionProvider
{
    public IReadOnlyList<PermissionDefinition> GetDefinitions() =>
    [
        new PermissionDefinition
        {
            ModuleKey = "users",
            Flags = PermissionFlags.Query | PermissionFlags.Create,
            DisplayName = "Users",
            ApiPaths = ["GET /api/users", "POST /api/users"],
            FrontendRoutes = ["/users", "/users/:userId"]
        }
    ];
}

var catalog = new PermissionDefinitionRegistry([new UserPermissions()]);
var matches = catalog.GetByApiPath("GET", "/api/users");
```

注册表校验模块键、非零已知 flag 位、extension 元数据、重复 module/flag 键、路径语法与重复路径，然后快照定义与路由集合。API 模式用 `METHOD /path`；前端与 API 模板接受整段 `:name` 或 `{name}`。查找按段数精确匹配，忽略 HTTP 方法大小写与尾斜杠，字面段按序数比较；query string 与 fragment 不参与查找。

`PermissionModuleRegistry` 聚合模块 provider 并解析显示名/描述。`PermissionModuleAttribute`、`RequirePermissionAttribute`、`RequireCustomPermissionAttribute`、`RequireExtPermissionAttribute`、`PermissionExemptAttribute` 等元数据标注是框架无关的注解——本包不扫描程序集也不执行。要求类 attribute 在构造期拒绝空 flag 集，避免端点配置错误退化为 vacuous allow。

## MVC 模块发现与注册

`AddPermissionModuleDiscovery()` 扫描 MVC action descriptor。默认接线理解上游 attribute 协议：模块/client 维度优先来自 `RequirePermissionAttribute`、`RequireCustomPermissionAttribute`、`RequireExtPermissionAttribute`；无 requirement attribute 时由 `PermissionModuleAttribute` 提供模块 pin 与显示元数据；`RouteModuleMap` 作为最长分段前缀兜底。扫描到的标准 required 位会并入 `AvailableFlags`，custom 权限名进入 `CustomPermissions`；extension flag 值在 `DiscoveredPermissionModule` 上没有 catalog 承载面。宿主自有元数据仍可走 resolver 钩子；client 维度不在上游 attribute 中时，可用 `ClientCodeResolver` 覆盖 custom/pin/route 解析路径。

```csharp
services.AddPermissionModuleDiscovery(options =>
{
    options.RouteModuleMap["api/reports"] = "reports";
});
services.AddScoped<IPermissionModuleRegistrationSink, ReportPermissionModuleSink>();
services.AddPermissionModuleAutoRegistration();
```

`DiscoveredPermissionModule.ClientCode` 携带 client 命名空间（空串 = legacy/default 命名空间，按 exact match 匹配，不是通配符）。auto-registrar 会创建 service scope，在作用域内解析 sink（因此支持依赖 scoped 仓储/DbContext 的实现），按 clientCode 分批，并按 DI 注册顺序扇出到全部 sink。注册失败——包括启用 auto-registration 却未注册任何 sink——默认中止启动，因为模块键空间缺失会让权限管理面静默退化。`SinkResolution = First` 仅为兼容原始单 sink 行为保留。

`FailureMode` 是拓扑函数，不是一概而定的“非生产姿态”标签。只要登记位于正确性或可用性路径上，就应保留 `Fail`——嵌入组合宿主中的进程内 sink 通常如此；per-request grant-provider 拓扑也如此，因为 identity 不可达本身已经会让请求路径授权失败。只有当请求路径 enforcement 不读取登记面（例如 claims-carried token 拓扑）、宿主明确接受权限管理元数据陈旧或缺失、且登记失败具备监控告警与修复闭环时，`Warn` 才能作为刻意的长期生产姿态。无论何种拓扑，`Warn` 都意味着启动成功不再证明模块键空间已持久化。registrar 只在启动期运行一次；`Warn` 本身不带来最终一致性，宿主必须具备重启、重试或补偿登记路径。

hosted service 默认按 DI 注册顺序逐个启动，除非宿主显式启用 **HostOptions.ServicesStartConcurrently**。嵌入 identity 拓扑中，如果 sink 依赖已建档 client 行，必须把 client 建档 hosted service 注册在 `AddPermissionModuleAutoRegistration()` 之前；否则 registrar 因建档尚未执行而 fail-closed 终止启动是正确行为。存在这种顺序依赖时不要启用 hosted service 并发启动。更强的宿主侧替代方案是 ensure-then-register sink：在 `RegisterAsync` 内用宿主自有的幂等事务边界建档或校验 client 行，从根上去掉 hosted-service 顺序依赖。

client 感知 sink 实现 context 重载。legacy module-list 成员为二进制兼容继续留在接口中；实现时拒绝 client-scoped 行，并把 empty-namespace 行委托到 context 重载：

```csharp
public sealed class ReportPermissionModuleSink : IPermissionModuleRegistrationSink
{
    public Task RegisterAsync(
        IReadOnlyList<DiscoveredPermissionModule> modules,
        CancellationToken cancellationToken = default)
    {
        if (modules.Any(module => module.ClientCode.Length != 0))
            throw new InvalidOperationException("Client-scoped modules require the context registration overload.");
        return RegisterAsync(new PermissionModuleRegistrationContext { Modules = modules }, cancellationToken);
    }

    public Task RegisterAsync(
        PermissionModuleRegistrationContext context,
        CancellationToken cancellationToken = default)
    {
        // 在 context.ClientCode 命名空间内持久化 context.Modules。
        return Task.CompletedTask;
    }
}
```

未覆盖 context 重载的 legacy-only sink 仍可通过默认接口适配接收 empty-client 批次；client-scoped 批次对该类 sink 会 fail closed，避免旧实现把 client-specific 模块静默写入错误命名空间。

全 sink 扇出不是事务：某个 sink 失败不会回滚其他 sink 已完成的写入。如果多处写入属于同一逻辑操作，应在宿主侧封装成单个 composite sink，并由其持有事务边界。

持久化事务、幂等规则、模块行所有权与 empty client 命名空间语义仍是宿主责任。provider 声明的模块即使遇到同 moduleKey 的 client-specific 发现结果，也仍保留在 empty 命名空间；merge/扇出语义由 sink 决定。若 sink 采用整表替换而非 upsert，必须正确理解 client-scoped 分批契约。

`AddPubSoftPermissionDefinitionStartupCheck()` 在启动 scope 内强制解析一次 `PermissionDefinitionRegistry`。当其他启动路径尚未构造 registry 时使用——重复或非法定义会在宿主启动期爆炸，而不是首次使用时才暴露。

## 描述符导出与 attestation

权限面经两条通道离开宿主，二者共享同一份 wire 契约（format v1）：

- **push**——auto-registrar 启动期把发现的模块分批推入宿主实现的 sink；
- **pull**——描述符端点把同一权限面导出为携带内容 hash 的文档，供控制面导入与策展管线消费。

```csharp
services.AddPermissionModuleDiscovery();
services.Configure<PermissionModuleDescriptorOptions>(o => o.ServiceName = "demo-app");

app.MapPubSoftPermissionModuleDescriptor(
        "/api/permission-modules/descriptor",
        o => o.ServiceName = "demo-app")
    .RequireAuthorization("ops");
```

`GET` 映射路径应答文档：`formatVersion`/`service`/`generatedAt`/`contentHash`/`modules`，裸 camelCase JSON。发现时 client code 为空的条目解析为配置的服务名——wire 上永不携带内部的空命名空间哨兵值。`contentHash` 是模块集 canonical 序列化的 `sha256:<lowercase hex>`——与输入顺序无关、null 集合与空集合等价。`PermissionModuleDescriptorCanonicalizer` 是产销两侧必须共享的唯一 canonicalizer——任何一侧重造 canonical 形式，hash 都会静默永不匹配。canonical 字节形状本身就是兼容性契约，测试套件中用跨实现参考向量钉死。

hash 是跨两条通道闭合的 attestation 锚。每个 push 注册批次在 `PermissionModuleRegistrationContext.ContentHash` 上携带同一个值——按完全相同的 canonical 投影计算——控制面因此可以把 push attested 内容与策展导入的内容对照，不匹配即漂移。attestation 降级是诚实的、绝不靠猜：模块需要 client-code 解析而未配置服务名时，hash 无法 canonical 化——注册以未 attest 姿态继续（`ContentHash = null`）并发出启动警告，而不是把溯源绑定到编造的身份上。

端点在路由层匿名，本包永不预设权限模型——经返回的约定 builder 挂授权。文档是低敏元数据但仍是侦察面——生产环境不要裸奔。`ServiceName` 缺失或未注册 `AddPermissionModuleDiscovery` 时映射在启动期 fail-closed。扫描本身基于控制器元数据，端点因此要求 MVC 控制器基础设施。

控制面一侧——导入校验、diff/extra 报告、策展成员资格、溯源事件存储——刻意不在本包内：注册表治理是业务职责。本包保证的是两条导出通道产出字节级一致的 canonical 内容，任何建在契约之上的控制面都可以信任 hash 作为跨通道锚。

## Opt-In Minimal API 强制

注册可信 subject accessor 与宿主提供的 grant/context 服务，然后对 route handler 或 route group 应用 `AddPubSoftPermissionAuthorization()`。只有带 `RequirePermissionAttribute`/`RequireCustomPermissionAttribute`/`RequireExtPermissionAttribute` 元数据的端点才被评估：

```csharp
app.MapGet("/api/users", ListUsers)
    .WithMetadata(new RequirePermissionAttribute("users", PermissionFlags.Query))
    .AddPubSoftPermissionAuthorization();
```

无可信 issuer 解析出的 subject 返回 401；解析租户与 `ITenantContext.TenantId` 不完全匹配返回 403；任一声明要求未获授权返回 403；通过则继续 handler。`PermissionExemptAttribute` 与 `IAllowAnonymous` 优先于同端点要求元数据（Minimal endpoint filter 与 MVC filter 共用同一判定）——豁免端点即使同时带要求标注也不做权限检查。无任何要求元数据的端点不受影响。认证中间件、租户选择/授权、权限定义与 grant provider 注册归宿主。

## 显式授权评估

实现 `IPermissionGrantProvider` 返回该主体在精确租户 scope 下的有效授权。角色成员关系、授权聚合与存储由该 provider 承担：

```csharp
var evaluator = new PermissionAuthorizationService(catalog, grantProvider);
bool allowed = await evaluator.IsGrantedAsync(
    subjectId: 42,
    tenantId: 7,
    moduleKey: "users",
    requiredFlags: PermissionFlags.Query,
    cancellationToken);
```

`PermissionGrant` 快照一个模块的标准 flag、extension 位掩码与 custom 权限名。`IsGrantedAsync`/`IsCustomPermissionGrantedAsync`/`IsExtensionPermissionGrantedAsync` 都要求已声明的模块/权限与精确匹配的授权。授权只在精确 client + module + 精确可空 tenant scope 下合并；host 域授权不流入租户 scope，租户授权也不流入 host 域。标准要求须满足全部请求位；custom 名按序数比较；extension 要求每一位都须已声明且已授予。无效 subject/tenant ID 与未知或未声明权限返回 `false`；provider 异常传播，绝不视为允许。

**无隐式管理员 bypass**——provider 须按宿主显式的角色/subject 指派规则返回有效授权；调用方传入的 subject 与 tenant scope 须由可信认证/租户边界确立。

## 推导要求

`PermissionRequirementDeriver` 可把 HTTP 方法与 POST action 名词映射为 `PermissionFlags`，并可由显式键、最长路由前缀映射或唯一 controller 名后缀解析模块。这些是有启发式输入的 catalog 便利功能——应用需要稳定语义时显式钉住模块键与要求，不要把名称推导当作安全边界。

授权持久化/替换事务、角色成员关系、匿名端点行为与策略优先级归宿主决策。evaluator 无 admin bypass，不判定租户切换授权。Minimal API filter 只执行显式权限元数据，不从路由或 controller 推导要求。

## Public API surface

_Generated from `PublicAPI.Unshipped.txt`（由 PublicApiAnalyzers 强制执行）。_

- `Microsoft.AspNetCore.Builder`: `PermissionModuleDescriptorEndpointRouteBuilderExtensions`
- `Microsoft.Extensions.DependencyInjection`: `PermissionDefinitionStartupCheckExtensions` `PermissionModuleDiscoveryExtensions`
- `PubSoft.Authorization`: `AutoPermissionOptions` `DiscoveredPermissionModule` `IPermissionDefinitionProvider` `IPermissionGrantProvider` `IPermissionModuleProvider` `IPermissionModuleRegistrationSink` `PermissionAuthorizationService` `PermissionDefinition` `PermissionDefinitionRegistry` `PermissionExemptAttribute` `PermissionFlags` `PermissionGrant` `PermissionModuleAttribute` `PermissionModuleAutoRegistrar` `PermissionModuleAutoRegistrationOptions` `PermissionModuleDescriptorCanonicalizer` `PermissionModuleDescriptorDocument` `PermissionModuleDescriptorEndpointOptions` `PermissionModuleDescriptorEntry` `PermissionModuleDescriptorOptions` `PermissionModuleDescriptorProjection` `PermissionModuleDiscovery` `PermissionModuleDiscoveryOptions` `PermissionModuleRegistrationContext` `PermissionModuleRegistrationFailureMode` `PermissionModuleRegistrationSinkResolution` `PermissionModuleRegistry` `PermissionRequirementDeriver` `RequireCustomPermissionAttribute` `RequireExtPermissionAttribute` `RequirePermissionAttribute`
