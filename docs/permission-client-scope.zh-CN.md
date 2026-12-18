---
purpose: 权限 client scope 语义与执行
audience: 集成宿主与评审者
owner: PubSoft 维护组
last-reviewed: 2026-12-18
---

# 权限 Client Scope

[English](permission-client-scope.md) | **简体中文**

`ClientCode` 是租户内的授权命名空间。空字符串为历史/默认命名空间。定义、角色、主体-角色指派、EF 授权解析与 ASP.NET 要求标注必须使用完全相同的 client code。角色授权挂在角色 ID 上，其命名空间由角色决定。

非空 client scope 要求 provider 实现 client-aware 的 `IPermissionGrantProvider.GetGrantsAsync` 重载；接口的兼容实现对非空 code 返回空授权。EF provider 按精确租户+client code 过滤指派与启用角色。`AssignSubjectRolesAsync(subjectId, tenantId, clientCode, roleIds)` 只替换该 client 下的指派；旧重载作用于空 client。

权限模块 discovery/registration 遵循同样的 exact-namespace 规则。`DiscoveredPermissionModule.ClientCode` 与 `PermissionModuleRegistrationContext.ClientCode` 表示注册批次所属命名空间；空串不是通配符。provider 声明的模块即使存在 client-specific 行也仍留在 empty 命名空间。upsert、整表替换，以及从 default 命名空间扇出到具体 client 注册表，都是 sink 的宿主侧决策。legacy 注册 sink 可通过兼容适配接收 empty-namespace 批次；在其实现 context 重载前，client-scoped 批次会 fail closed。

## 注册拓扑与启动顺序

hosted service 默认按 DI 注册顺序逐个启动，除非启用 `HostOptions.ServicesStartConcurrently`。嵌入 identity 拓扑中，注册 sink 可能依赖另一个 hosted service 创建的 client 行。必须把 client 建档 hosted service 注册在 `AddPermissionModuleAutoRegistration()` 之前；否则 fail-closed 注册因前置条件尚未执行而终止启动是正确行为。存在这种依赖形状时不要启用 hosted service 并发启动。更强的宿主侧替代方案是 ensure-then-register sink：在 `RegisterAsync` 内用宿主自有的幂等事务边界建档或校验 client 行，从根上去掉 hosted-service 顺序依赖。

`PermissionModuleAutoRegistrationOptions.FailureMode` 是拓扑函数。`Fail` 仍是默认值，也是进程内嵌入 sink 的常规姿态——此时注册失败就是宿主真实故障。当请求路径 enforcement 使用 per-request grant provider、并依赖同一个 identity 服务时，`Fail` 也是自然姿态：`Warn` 不会带来额外请求路径可用性，因为该服务本就在 enforcement 路径上。只有在 enforcement 不读取登记面的拓扑（例如 claims-carried token）中，`Warn` 才能作为刻意的长期生产姿态；前提是宿主接受权限管理元数据陈旧或缺失，并且登记失败会被监控、告警与修复。registrar 只在启动期运行一次；`Warn` 自身不会重试，因此该姿态还必须具备重启、重试或补偿登记路径。

权限要求可显式携带 code，例如：

```csharp
[RequirePermission("records", PermissionFlags.Query, "shop")]
```

标注值是配置而非身份证明。宿主必须从可信路由/配置或已验证的 client 身份选择它，并独立授权权限管理端点。禁止将任意请求参数当作授权命名空间。

`PermissionModule` 是可选的描述性元数据，供管理界面使用；授权评估器不读取它，它也不能授予权限。应用 `ConfigurePubSoftPermissionGrants()` 时该实体被映射。

## 存量数据库升级

库不为该 schema 变更内置迁移——消费方宿主须按其数据库 provider 生成并应用迁移后再部署新授权代码。切换期间不要新旧授权实例混跑：旧 provider 二进制的角色查找不受 client 约束。

1. 为 `pubsoft_permission_role` 与 `pubsoft_subject_permission_role` 增加非空 `ClientCode` 列（长度 64、空串库默认值）。存量角色回填空串；每条指派回填其引用角色的 `ClientCode`（纯旧装全为空串）。
2. 若旧角色需迁入具名 client，从可信部署/业务数据建立角色→client 映射，然后把每条指派的 code 置为引用角色的 code。禁止按角色名猜映射。留在空命名空间的行不会对非空 code 的要求授权。
3. 角色唯一索引 `(TenantId, Name)` 换成 `(TenantId, ClientCode, Name)`；指派唯一/索引定义换成 `(TenantId, ClientCode, RoleId, SubjectId)` 唯一与 `(TenantId, ClientCode, SubjectId)` 非唯一。
4. 启用模块元数据持久化时创建 `pubsoft_permission_module`（按模型配置长度，唯一键 `(TenantId, ClientCode, ModuleKey)`）。它仅是展示/管理数据。
5. 迁移后部署新二进制，配置可信 client 解析，在宿主集成环境验证跨 client 拒绝与指派替换（含空角色列表）。

EF 模型为角色/指派的 `ClientCode` 设空串默认值，省略新列的旧插入继续落在默认命名空间。这不能让混版本授权变得安全，也不推断存量数据应归属哪个非空 client。
