# 变更日志

PubSoft 各包的重要变更。格式遵循 [Keep a Changelog](https://keepachangelog.com/)；
0.x alpha 阶段按 semver 管理——破变更会明确标注。

## [0.1.0-alpha.35] — Unreleased

### 破坏性变更
- **外部登录绑定改为 app-scoped。** `IdentityUserLogin` 携带类型化 `AppId`/`UnionId`；EF mapping 用 `(TenantId, LoginProvider, AppId, ProviderKey)` 唯一索引替换 `(TenantId, LoginProvider, ProviderKey)`，并新增 `(TenantId, LoginProvider, UnionId)` 相关查询索引。既有表需要宿主迁移，迁移期 `AppId` 空字符串是显式 legacy/unknown 哨兵；provider key 仍是 app-scoped openid，union id 只做跨应用相关键。
- **Edge session 绑定签发 client。** `EdgeSession` 持久化类型化 `ClientId`/`AppId`；在另一个 envelope clientId 下出示 sessionKey 现在返回 `edge.session-client-mismatch`。升级前已序列化、缺少这些字段的 session 升级后需要重新登录。
- **审计操作元数据需要宿主侧 audit schema 迁移。** `AuditLogRecord` 新增可空 `EntryPoint`/`OperationName`/`CorrelationId` 列以及操作/关联索引；EF insert 必携带全部映射列，因此必须先迁移 `PubSoftAuditLogs` 再部署升级后的 sink。HTTP 审计同时把 W3C `TraceId` 与框架请求 correlation id 分离；此前依赖 `TraceId` 回退承载非 W3C 请求 id 的消费方必须改查 `CorrelationId`。
- **outbox 受控 requeue 需要宿主侧 outbox schema 迁移。** `OutboxMessage` 新增 `RequeueCount`、`LastRequeuedAt` 与 `LastRequeueReason`；既有 `PubSoftOutboxMessages` 表必须先补列，再部署升级后的 provider。

### 安全
- **OAuth 凭证传输加固并有界。** 携带凭证的 query 值逐参数编码；typed provider client 移除默认 URI logging pipeline；GitHub userinfo 改用 bearer header；token POST 声明 JSON affinity；进程级微信/企业微信 token cache 以 256 个 distinct application key 为硬上界。vendor 要求的 query 凭证链路仍作为 secret-bearing 传输面明确记录。
- **EF 主体吊销纪元在并发前向写下收敛。** EF store 不再把刚插入的较低纪元行误判为 ahead-or-equal 行并丢弃并发写入的较晚吊销纪元；单调纪元写现在真正符合此前文档承诺的契约。

### 新增
- **Edge client-policy 拓扑。** `EdgeClientPolicy` 与 `IEdgeClientPolicyProvider` 把 client 登记、允许凭证 scheme 集合、签名材料与生命周期状态分轴。公开 client 可以无 secret 登记 `[none, session]`；受信 client 可以持 secret 并限缩到 `[hmac]`。实际准入是 client 策略与 handler 声明的交集，MD5 仍要求两侧都显式允许。
- **远端 client-policy 拉取路径。** `RemoteEdgeSignKeyOptions.FetchClientPolicies` 是目标形态 registry bundle，legacy `FetchKeys` 在迁移期仍可运行；provider 适配 legacy 单 pin 条目，无效 bundle fail-closed 并保留上一份可用池，诊断输出对签名材料脱敏。
- **显式 unknown-client 迁移模式。** `EdgeGatewayOptions.UnknownClientBehavior` alpha 默认 `LegacyOpen` 保持兼容，完成 client 盘点后可切 `Reject`；legacy 模式永不放开 MD5。
- **服务端权威登录应用暴露。** `EdgeContext.AppId` 暴露 session 中登记的 appId，支付/渠道链路不再信任调用方自报 appId，也不需要反解 sessionKey。
- **入口中立的审计 operation executor。** `AuditOperationExecutor` 为消息/job/CLI unit-of-work 接管初始化、失败标记、exactly-once finalize 与 ack 前 snapshot 写入，sink 失败策略显式区分 best-effort/FailOperation。executor 是显式 opt-in，因此 operation 元数据默认就是证据（高频操作可通过 `AlwaysEmitOperationAudit` 恢复 evidence-free success suppression）。`AuditRequestContext`、EF 持久化、查询过滤器与 ASP.NET 审计投影现在携带一等 `EntryPoint`/`OperationName`/`CorrelationId` 元数据，不再过载 HTTP 字段。
- **消费消息上下文与 inbox 健康原语。** 内建 AMQP/MQTT subscriber 新增 context-handler 重载，暴露持久消息 id、aggregate key、correlation id、事件类型与 payload，同时把租户信任决策留给宿主。`InboxConsumerStatusTracker` 记录低基数进程内消费结果，EF provider 另暴露按租户分区的持久 inbox watermark。
- **outbox dead-letter 运维面。** `IOutboxDeadLetterOperations` 提供 metadata-first dead-letter 分页、backlog 计数、独立 payload 查看，以及带强制运维原因、DeadLetter 到 Pending 原子迁移的受控单行 requeue。操作者授权与业务审计仍归宿主。
- **机器 token 密钥迁移 runbook。** 共享 HS256 machine-token 部署现在有成文编码矩阵、滚动顺序与公开 golden vectors；不引入双解码或“看似 Base64”启发式。
- **`PubSoft.Core` 一等 API-level 元数据。** 公开类型现在携带 Stable/Preview/Experimental 标注，PUBSOFT067 执法层级代数，阻止 stable 类型暴露未评级或更低层级 PubSoft 类型。

### 变更
- **显式禁用的审计 scope 在生命周期校验后转为惰性。** 初始化后，`Enabled = false` scope 的捕获/失败 mutator 变为 no-op，finalize 返回 null；未初始化或 finalized 后的误用仍 fail-fast。刻意关闭审计不再把仪表化调用变成操作失败。
- **行为破坏变更：outbox worker 租户隔离不再依赖 model 发现顺序。** 认领、完成与失败迁移显式限定当前租户分区；host scope 不会认领租户行，租户 scope 也不会认领 host 或他租户行。worker topology 因此成为部署关键面（无 provider 时是单 ambient scope；catalog 枚举默认排除 host 分区），worker 现在启动时输出一次该 topology。

### 修复
- **包 README 契约示例已修复。** OAuth provider 契约片段现在与编译后的公开 API 一致；包 API surface 块从权威 shipped ledger 生成；本地化 README 链接 canonical 块，不再复制第二份生成真源。
- **进程内协调元数据现在有 cardinality 硬边界。** `MemoryCache` 将 in-flight factory writeback 协调限制在 512 项，`MachineTokenProvider` 将 token cache 限制在 1024 个 distinct credential key，`LoadBalancer` 将 tracked host 限制在 1024 个。饱和时 cache read 与 token 签发仍可用；容量满后对新的 distinct load-balancer host increment 现在 fail-closed，而不是让内存无界增长。
- **MQTT outbox correlation 元数据现已传播。** `MqttOutboxDispatcher` 现在发出共享的 `x-outbox-correlation-id` 传输元数据，闭合与 AMQP 及 outbox 包文档契约之间的缺口。

### 构建
- **发布 artifact 不可变性门禁。** release tag 必须同时匹配 `PubSoftVersion` 与被构建提交；pack 固定确定性时间戳并归一 CI source path；consumer smoke 可验证即将发布的同一批预打包 artifact；NuGet push 在上传前探测远端 flat-container 的 NuGet content hash，同号不同内容即中止整波，不再信任 `409`/skip-duplicate 语义。
- **alpha 基底内部 dev 版本。** `pack-dev.sh` 现在生成带 commit/run/random 熵的 `<last-released-alpha>.dev...` 版本，使内部波次在 SemVer 排序上低于下一个 alpha；裸 `0.1.0-dev.*` 不属于受支持谱系。
- **发布后版本槽位机械化。** `post-release.sh` 轮转 API ledger、抬升验证基线，并把根版本推进下一预发布槽位，主干不会静默重 pack 刚发布版本。

## [0.1.0-alpha.34] — 2026-12-26

### 破坏性变更
- **对称密钥配置编码在签发与验证两侧统一**——`JwtSigning.ResolveSymmetricKeyBytes` 定义单一契约：`base64:` 前缀解码为密钥材料，裸值即原始 UTF-8 密钥文本。机器 token 签发侧采用之（此前独占 Base64——编码值破坏性变更，现需加前缀），bearer 验证侧采用之（裸值语义不变——additive）。同一逻辑共享密钥现可原样穿透两侧。
- **AMQP outbox `Mandatory` 默认翻转为 false。** outbox 事件是 pub-sub 广播，零订阅是正常态；先前默认恰恰对该正常态产出徒劳重试死亡循环与死信噪声。直连路由拓扑现在必须显式 opt-in——升级前审计拓扑。

### 安全
- **主体吊销纪元：全部 bearer 路径的一等会话吊销。** `ISubjectRevocationEpochStore`（memory/Redis/EF 三实现）按主体键记录吊销时刻；新增的 `CheckRevocationEpoch` 选项拒绝 `iat` 不晚于纪元的 token，纪元后重新登录放行——这是永久禁令形态的主体 denylist 条目永不能表达的改密/禁用/全端登出语义。写入单调：回退写为 no-op；并发前向写恒收敛到更晚纪元。纪元检查永不 fail-open：不带可解析 `iat` 的 token 在其主体存在纪元时一律被拒。
- **铸造 token 现携带 RFC 7519 NumericDate 形状的 `iat`**——`JwtSigning.CreateAccessToken` 拥有签发时刻 claim 并拒绝调用方自带 `iat`：调用方可控的签发时刻会改写吊销时序。
- **Dual JWT 保留精确线上 claim 名，不再推断方言别名。** 两个 dual scheme 禁用入站重映射，修复了标准 `role` token 从不满足 `IsInRole`、`sub`/tenant claim 却被改写为 .NET 长 URI 的静默错配。升级后角色授权可能从永不命中变为命中——部署前审计签发方 claim 发放与 `[Authorize(Roles=...)]` 用法；subject/tenant 解析必须配置精确线上 claim 名。`roles`/`unique_name`/长 URI claim 作为数据保留，绝不视为别名。
- **Dual JWT 本地 issuer/audience 缺失或畸形时注册期即失败**——误配宿主不再"健康"启动后在运行时对每张本地 token 回 401；静默 401 事故类现在以启动异常形式显形。
- **Dual JWT 共享对称密钥 `kid` 钉扎**（`Jwt:SymmetricKeyId`）——钉扎后 kid 不匹配的 token 即使签名有效也被拒绝；未钉扎的遗留姿态不变，但通过 `jwt-local-symmetric-key-id` 启动警告显式声明。

### 新增
- **client 能力矩阵（`PubSoft.ClientCapabilities` 族）**——机器面调用方的 fail-closed 按 client 动作/维度授权：内建缓存纪律的评估器（60s 快照/负缓存/写路径失效）、MVC 过滤器与 minimal API 双形态 ASP.NET Core 执行面（caller 身份解析与机器轨姿态可配置）、EF Core 持久化（宿主迁移表+写期校验）。
- **权限模块描述符导出与 attestation**——format v1 wire 契约与共享 canonical 内容 hash：`MapPubSoftPermissionModuleDescriptor` 导出文档供控制面导入/策展，push 注册在 `PermissionModuleRegistrationContext.ContentHash` 携带同一 hash，attested 与策展内容间的漂移可机械检测。
- **Dual JWT 按 scheme 的 `NameClaimType`/`RoleClaimType` 配置**（`Jwt:` 与 `AuthServer:` 节，默认 `name`/`role`，空值注册即失败）——把应用角色发在 `roles` 下的签发方显式 opt-in，不再依赖方言猜测。
- **Dual JWT 按 scheme 的 token 吊销**（`Jwt:CheckDenylist`/`AuthServer:CheckDenylist`）——验签通过的 token 每次请求按哈希对 `ITokenDenylist` 校验，关闭"已吊销未过期"窗口；注册期与请求期均 fail-closed。
- **全部 bearer `CheckDenylist` 路径的吊销键派生**——`DenylistCheckJti`（按签发次）与 `DenylistSubjectClaimType`/`DenylistSubjectKeyPrefix`（全主体，覆盖条目写入后才签发的 token）；手工 `OnTokenValidated` 吊销包装器可删除迁用一等配置。
- **新包 `PubSoft.Auditing.AspNetCore`：审计查询端点**——基于 EF 审计持久化的严格解析、租户 fail-closed list/detail minimal API，敏感载荷默认抑制，跨租户姿态为静态按端点决策，授权经端点约定归宿主；EF 包新增 `AuditLogQueryService.GetAsync` detail 获取与 `AddPubSoftAuditQuery` 读侧注册。
- **审计与 outbox 的 `IIdGenerator` 装配别名感知**——宿主已注册的具体 `SnowflakeIdGenerator` 由 `AddPubSoftEfCoreAuditPersistence`/`AddPubSoftOutbox` 自动复用为接口实现（永不创建、永不猜测 worker id）；显式接口注册恒优先；全无注册时解析失败给出指向 `AddPubSoftIdGenerator` 的装配指引而非裸 DI 错误。消灭每个宿主手工桥接同一实例的接线件。
- **配置驱动的 token 凭证注册**——`AddPubSoftTokens(configuration)` 一行式绑定凭证与 handler 默认值（`{节}:Credentials:{键}` + `{节}:Handler`），替代各宿主手抄的 credential 构造件；零凭证/悬空默认键/畸形显式值装配期即 fail-closed，绑定逐属性显式读取保持 AOT 安全；库无回退语义——自签迁移姿态由宿主显式选择。

### 变更
- **依赖波并入本发布（dependabot PR #33-#42）：** OpenTelemetry 族抬至 1.22.0（核心/hosting 扩展/OTLP exporter/AspNetCore/Http instrumentation——`PubSoft.Monitoring.OpenTelemetry` 装配面所承载）；`Microsoft.IdentityModel.Tokens`/`System.IdentityModel.Tokens.Jwt` 同帧抬至 8.26.0——两库共享内部契约且承载 bearer 验证路径；`StackExchange.Redis` 抬至 3.6.0、`RabbitMQ.Client` 抬至 7.3.1。消费方经传递还原获得抬升后底线。

## [0.1.0-alpha.33] — 2026-12-24

### 破坏性变更
- **注册与管道扩展迁入消费者隐式命名空间**（`Microsoft.Extensions.DependencyInjection` / `Microsoft.AspNetCore.Builder`）：组装根从此零 PubSoft using——迁移方向是删除而不是添加。
- **能力包的 EF 实现完成迁家。** 审计持久化迁入新包 `PubSoft.Auditing.EntityFrameworkCore`；EF 权限/行级范围/refresh-token 族/拒绝名单存储迁入新包 `PubSoft.Security.EntityFrameworkCore`；EF outbox 持久化完成向 `PubSoft.Messaging.Outbox.EntityFrameworkCore` 的分拆；`PubSoft.EntityFrameworkCore` 自身瘦身至提供器中性原语。受影响的宿主添加对应包引用即可。
- **OAuth provider 类型完成向包名命名空间的迁移**——把 `using PubSoft.OAuth;` 替换为 `using PubSoft.Authentication.OAuthProviders;`。注册依赖声明特性同样从 `PubSoft.Registration` 拍平进 `PubSoft.Core`。
- 逐类型迁移指引见 `docs/upgrade-notes.zh-CN.md`（unreleased 章节）；每个迁移类型都在所属包抑制台账中以 CP0001 诊断抑制形式入账。

### 安全
- **行为收紧：原始转发头不再影响客户端 IP 分区。** `IpNormalizer.GetRemoteIp` 与 gateway 限流分区现在只使用 canonical、经可信代理处理后的 `Connection.RemoteIpAddress`；伪造的 `X-Forwarded-For`/`X-Real-IP` 不能再开出新的 per-IP 桶。宿主必须在 IP 消费方之前经 trusted-proxy middleware 处理转发头。
- **行为收紧：generic OAuth 成功必须带非空 provider 身份。** access token 存在但 provider 未返回 `OpenId` 时，code exchange 与 user-info 均 fail closed；非 2xx 的 provider JSON 响应不再被当作身份载荷解析。
- **Scheduled HTTP 出站阻断 well-known NAT64 目的地。** `64:ff9b::/96` 现在按非公网 transition space 处理，关闭 IPv4-in-NAT64 的 SSRF 绕过路径。
- **框架异常细节不再回显给客户端。** `GlobalExceptionHandler` 保留有意面向用户的 `DomainException.Message`，但 argument/invalid-operation/key-not-found/custom-mapped 异常现在返回通用类别消息；畸形 Edge envelope 也不再回显 `JsonException` 解析细节。
- **Client assertion 附加 claim 不再成为 machine-principal 属性。** 内置 verifier 忽略客户端自我断言的附加 claim；scalar JWT 验证拒绝重复 JSON member 或多值 claim type，不再静默保留第一个值。
- **Edge MD5 必须显式按客户端 opt-in。** 未 pin 的客户端不能再选择遗留 `md5` scheme；只有 `IEdgeSchemePolicy` 显式 pin 到 `md5` 才保留遗留互通。
- **远程凭据失败结果使用独立负缓存 TTL。** `CacheMinutes` 现在只作用于正结果；失败结果受 `NegativeCacheSeconds` 约束（默认 60 秒，置 0 禁用负缓存）。
- **PUBSOFT002 不可豁免。** 行内 `pubsoft:exempt PUBSOFT002` 注释不再抑制 forbidden-identifier 命中。

## [0.1.0-alpha.32] — 2026-12-22

### 破坏性变更
- **注册与管道扩展入口统一扁平化到包名命名空间。** 此前包根与子命名空间的混合居住形态（约 15% 不规则）不复存在；build 报告找不到扩展方法处，把引入 using 替换为所消费包的包名命名空间即可。逐类型移动记录在对应项目的 `CompatibilitySuppressions.xml` 中。

### 修复
- **逐异常状态码与机器可读错误码现在能穿透异常管道。** `DomainException` 新增可选 `Code` 属性，两条异常映射路径同时 honor 它与逐异常 `StatusCode`；客户端可按稳定的 `Code` 词表分支，不再解析消息文本。

### 新增
- **`DevSurfaceGuard` 启动探针。** 绕开 `MapDevelopmentOnly*` 辅助手写的 `/dev/*` 端点，在非 Development 环境下使宿主启动即炸，除非经 `PubSoft:DevEndpoints:Enabled` 显式 opt-in；Development 下自报家门，opt-in 环境发出 verify-intent 警告。

## [0.1.0-alpha.31] — 2026-12-21

### 破坏性变更
- **权限模块 auto-registration 默认 fail-closed。** `AddPermissionModuleAutoRegistration` 现在会在未注册 `IPermissionModuleRegistrationSink` 或登记失败时终止宿主启动，并按 DI 注册顺序调用全部已注册 sink，而不再只调第一个。此前的 log-and-continue 单 sink 行为需要显式 opt-in（`PermissionModuleAutoRegistrationOptions`：`FailureMode = Warn`、`SinkResolution = First`）；`Warn` 是拓扑决策，只在请求路径 enforcement 不依赖登记面、且失败有监控与重启/重试/补偿闭环时才成立。
- **Edge OpenAPI 默认路径带命名空间。** 文档默认迁至 `/edge/openapi.json`，Swagger UI 默认迁至 `/edge/docs`，不再占用 `/openapi.json` 与 `/docs`，从而可与 `PubSoft.AspNetCore.Docs` 及宿主自有 OpenAPI 面共存。显式配置 `Edge:OpenApi:DocumentPath`/`UiPath` 的宿主不受影响。
- **持久化审计存储要求在本次升级部署前完成 schema 迁移。** `AuditLogRecord` 新增可空 `RequestBody`/`ResponseBody` 列，EF 无论捕获配置如何都会在每条 `INSERT` 中携带它们；未迁移的 `PubSoftAuditLogs` schema 会拒绝每一次审计写入，而业务请求照常成功。部署前请先执行宿主侧迁移——新增可空列与旧二进制向后兼容。

### 安全
- **refresh-token 轮换不再把可重试客户端困在误报重用之后。** 服务先持久化仅存哈希的后继记录，再消费出示的 token；后继存储失败时原 token 仍可重试。已消费 token 的重放也会在任何新的后继写入前短路。剩余的有界残留与 exactly-once 崩溃边界已明确文档化。
- **Redis refresh 族写入与 subject 吊销一致性加固。** 跨 slot 保存步骤按有界退避幂等重试，已过期记录直接拒绝；subject 吊销把 `sub:` 视为加速索引，并通过有界 token 记录扫描对账（按 cluster 拓扑确保每个 primary 只扫描一次），重试耗尽/扫描找回族数均有指标。并发新发签与吊销的残余竞态作为 revocation-epoch 设计边界明确文档化，不再隐藏。
- **结构化日志上下文现在集中执行凭据 key 脱敏。** `LogEntry` 快照会把规范化后呈凭据形态的 key（`password`、`secret`、`token`、API/sign/session key、authorization/cookie、验证码、ticket 及相关后缀）下的值替换为 `***`，对所有 sink 一致生效。自由文本 message/异常内容仍是文档明确的宿主责任。
- **RSA bearer key 筛查不再把任何私钥导出异常都当作纯公钥证明。** 直接传入的 `RsaSecurityKey` 候选现在必须显式导出有效公钥半部；可导出私钥材料的仍拒绝。不可导出私钥 provider key 的不可判别边界已明确文档化，不再隐藏。

### 新增
- **JWKS 抓取失败可观测指标。** bearer 侧 JWKS provider 在每次端点抓取失败时递增 `pubsoft.authentication.jwt.jwks.fetch_failures`（meter `PubSoft.Authentication.Jwt.AspNetCore`），端点健康告警不再需要仅凭解析结果区分失败与真实空 key 集。
- **GitHub release 附逐包 CycloneDX SBOM。** 发布流水线现在为每个已发布包生成一份机器可读 CycloneDX 文档（工具版本钉死、数量与打包产物对齐校验）并附到 GitHub release，为下游采用方提供现成的组件文档以支撑供应链尽职调查（EU CRA Annex I）。
- **固定窗口 Edge 会话。** `AddEdgeInMemoryFixedWindowSession`、`AddEdgeFixedWindowSession<TStore>` 与 `EdgeSessionManager.SlidingRenewalEnabled` 允许宿主在 session 生命周期必须受固定后端 token 生命周期约束时关闭滑动续期；既有滑动续期注册保持源码/二进制兼容。
- **client 感知的权限模块发现与登记。** 发现的模块携带 `ClientCode`，按精确 client 命名空间分批为 `PermissionModuleRegistrationContext`；新的默认实现 sink 重载让旧式 sink 在空 client 批次上保持二进制兼容，同时对 client 范围批次 fail-closed。`RequirePermission` 的 requirement 位会并入发现的 `AvailableFlags`；`AddPubSoftPermissionDefinitionStartupCheck` 在启动期而非首次使用时校验权限定义注册表。
- **opt-in 审计 body 捕获、过滤与证据行控制。** `AuditMiddlewareOptions` 可捕获脱敏、限长的文本请求/响应摘录（默认关闭；敏感路径存抑制标记，敏感 JSON 字段掩码，压缩或二进制 body 跳过），并可整体排除基础设施路径前缀。持久化把摘录存入新的 `text` 列；新的 `AuditLogQueryFilter` 对象是二进制稳定的查询形状，新增 change-kind、HTTP method 与路径前缀过滤。RPC 风格端点用 `[AuditRowRequired]`/`RequireAuditRow()` 声明，即使 EF tracker 什么都没观察到也产出审计行。
- **API docs catalog 的有界 CLR 类型 schema 与诚实 auth 标签。** 复杂参数与声明的响应类型携带预算化反射 schema（`schema`/`responseSchema` 含 kind、字段、枚举值、XML doc 与显式截断标记），嵌入页直接渲染；宿主经 `ApiDocsOptions.AuthDetector` 把自定义权限过滤器映射为诚实 auth 标签——unknown 保持 unknown，不做猜测。
- **确定性多源 agent handoff 生成。** `apihandoff.mjs` 随 `PubSoft.AspNetCore.Docs` 分发到 `tools/apihandoff.mjs` 并暴露为 `$(PubSoftApiHandoffPath)`，可把 HTTP docs catalog 加可选 Edge OpenAPI 投影为 `api-facts.json`、`ui-handoff.json` 与可直接进 prompt 的 `api-handoff.md`。传输类型保持区分（`http` vs `edgeRpc`），结构类型去重，推断携带 confidence/evidence，unknown 保持显式而不让模型补造。

### 变更
- **Edge OpenAPI 现在描述真实契约。** body 内凭证使用 `x-edge-auth` 扩展，不再伪装成非法的 `apiKey in: body` security scheme；`required` 表示 serializer 层面的 wire 必现；输出 nullable 元数据；schema component id 在跨程序集同名冲突下保持唯一且符合 OpenAPI 组件键约束；生成的 example 确定性化。
- **API client/handoff 生成识别 binding source。** `apigen.mjs` 不再把框架注入的 `Special`/`Services` 参数（如 `CancellationToken` 或方法注入服务）输出成 query 输入；仅支持 `Query`/`Body`/`Path` binding source，遇到其他来源会 fail-closed，而不是静默产出误导性 client。`{id:long}` 这类 ASP.NET route constraint 会从生成 client 的 wire path 中规范化移除；path 参数按 catalog 元数据推断类型并做 URL 编码。TypeScript 对象型 query 输入会递归序列化为 ASP.NET model-binding 键，而不是单个标量对象值。`apihandoff.mjs` 在 HTTP 传输事实中省略这些非 wire 参数，同时保留真实 binding-source 标签。
- **覆盖率治理纳入分支与单包维度。** 共享覆盖率门禁现在以保守口径并集 Cobertura 分支数据，要求全局行/分支覆盖达到 70%/60%，并对安全关键包施加 65% 行覆盖下限。CI 同时镜像本地 commit/content governance 脚本，包文档检查不再只存在于 pre-push。

### 修复
- **PUBSOFT003 不再对同一次 materialization 双重报告。** `Array.AsReadOnly(...Where(...).ToArray())` 与嵌套 local function 只在使用点产生一个 diagnostic；分析器回归覆盖补齐 lookup 类型阳性、constructor 快照、豁免、additional-file 禁用模式扫描与 Windows 测试路径排除。

## [0.1.0-alpha.30] — 2026-12-14

### 破坏性变更
- **重复软删除已删除行现在抛异常。** 此前的假成功 no-op UPDATE 让看似幂等的重试流程实际上毫无意义——第二次删除返回成功暗示了一次从未发生的状态迁移。确需重复应用删除的流程必须先检查删除状态。
- **无参 `UsePubSoftAudit()` 现在继承 `AddPubSoftAudit` 的配置**，不再静默地以全默认标志取胜。看似无操作标记的显式挂载此前实际会重置捕获决策——宿主一边以为在审计一边什么都没记录是常见结局。显式传参的挂载行为不变。

### 安全
- **四处集成接缝的静默错配现在启动期响亮失败。** 审计持久化启动验证器拒绝未映射的审计实体与管道无法接收的 `ISaveChangesHook` 注册，并点名确切修法；规范的服务侧权限注册在启动期校验 accessor/租户/授予接线，而不是让它以首次请求 500 显形；JWT 启动诊断对缺少 `KeyId` 的对称密钥发出警告——半配置 kid 钉扎曾制造出签名有效却 401 的迷局；物理清除必须显式 `ExecuteDeleteAsync`，批量删除无法搭乘随手写宽的查询。
- **编译期执法波嵌入发布的 nupkg。** 四类此前在运行期才显形——或永不显形——的误用现在成为消费方编译警告：DbContext 拦截器透传与基类调用纪律（PUBSOFT063/064）、审计实体映射覆盖（PUBSOFT065）、权限模块键一致性（PUBSOFT066）。分析器程序集随 Core/AspNetCore nupkg 分发，执法随 restore 到达，不依赖任何人阅读文档。

### 新增
- **`UsePubSoftMemberScope` 中间件从已认证 claim 建立 ambient member 作用域。** 各宿主手写的中间件——写入归属与读取过滤之间 claim 源漂移滋生静默跨租户混乱之处——被同源性铁律编译在内的框架组件取代。
- **开发环境限定的 minimal 端点映射。** `MapDevelopmentOnlyGet`/`MapDevelopmentOnlyPost` 让 minimal-API 宿主获得 controller 早已拥有的结构门控：在 Development 环境之外、且未显式 `PubSoft:DevEndpoints:Enabled` 选择加入时路由根本不注册——部署到生产的 dev-token 端点不可能存在，而非仅仅不被鼓励。
- **规范的服务侧权限注册**（`IServiceCollection` 上的 `AddPubSoftPermissionAuthorization`）一次调用装齐全链——端点过滤器的服务依赖不再可能只注册一半。

### 变更
- **Microsoft extensions 依赖组提升至 10.0.16**（dependabot 波次，中央钉版）。

## [0.1.0-alpha.29] — 2026-12-12

### 破坏性变更
- **误导性的细粒度 `EdgeErrorCodes` 别名常量全部删除。** 二十二个常量（`MethodRequired`、`SignatureInvalid`、`NonceReused`、`SessionKeyExpired` 等）坍缩在粗类线上值上——`NonceReused`、`SessionKeyExpired` 与 `SignatureInvalid` 不可区分地同为 `"10401"`——按它们分支从未真正区分过任何情形。常量名虚构了线上报文并不携带的细粒度。`EdgeErrorCodes` 现在每个 distinct 粗类值恰好一个常量，编程明细由新的稳定词表 `EdgeSubCodes` 承载（见下）。线上报文零变化：顶层 `code` 值不变，`subCode` 为纯增量且 null 时不序列化——只有引用了被删别名的源码会编译失败。请改用 `EdgeSubCodes`（客户端为 `EdgeRpcException.SubCode`）做分支。
- **`EdgeRpcException` 构造器变更**（已注记 CP0002）。异常现在捕获机器可读明细层：`SubCode`/`SubMessage` 从线上报文读取而非丢弃。仅 catch 该异常的消费方不受影响；直接构造须使用扩展后的可选参数形式。

### 安全
- **Edge 预认证资源边界。** per-IP 聚合限流上限罩在 per-client 分区之上，轮换伪造 clientId 无法再放大配额；被追踪分区基数有界并带 overflow 坍缩桶，失败限流采用同一反分区模型。请求 envelope 解析前大小受限（`MaxEnvelopeBytes`，默认 1 MiB）——超限返回 10413——限流与网关复用单次解析结果，不再重复反序列化。
- **远端 Edge 签名密钥拉取真正有界。** `RefreshOnMissTimeout` 现在约束真实 fetch 而非仅约束缓存 miss 路径形态；初始注册表故障以可观测的 `Degraded` 状态显形，不再是静默的空密钥池。
- **远端 AuthServer JWKS 拉取单飞 + 负缓存。** 并发过期不再惊群身份提供方；fetch 受 `FetchTimeoutSeconds` 约束；失败结果短暂缓存，JWKS 端点宕机不会把每个请求变成同步远端等待。
- **传递依赖 `Microsoft.Bcl.Cryptography` 钉版至 10.0.16**，修复 CVE-2026-128145（GHSA-jhxf-6qff-p2jg）——10.0.2 线的高危 JSON/CBOR 校验 DoS，经 Microsoft.IdentityModel.Tokens 传入；无已修复父包，故以中央传递钉版把下限带进每个受影响 nuspec，消费方同样还原到已修复版本。
- **`AesEncryptor` 派生密钥材料用后清零**，entropy 契约显式化：输入必须是高熵随机密钥材料——单轮 SHA-256 长度归一无盐无工作因子，低熵口令可离线暴破。新设计应使用 `AesGcmEncryptor`。
- **内存安全态存储按写入 cadence 清扫过期项。** nonce 存储、令牌 denylist 与 refresh-token 族存储此前仅在容量触顶时惰性回收；现在写入路径按五分钟间隔摊销全量清扫，无后台线程。响亮失败语义保留——真被活跃条目占满时仍然抛异常，撤销动作绝不会静默丢失。

### 新增
- **机器可读 Edge 错误 sub-code。** 每个网关错误现在携带来自新 `EdgeSubCodes` 词表的稳定 `subCode`——保留命名空间 `edge.*` 下的小写点分名——客户端由此可以区分会话过期（重新登录后重试）与 nonce 重放（安全信号）、总量限流与失败限流，无需解析人读文本。模型遵循开放平台 `sub_code` 约定，Edge README 附逐条处置表；业务 handler 应按已发布 API 契约维护自有 sub-code 词表。
- **`TestTimeProvider` 控制定时器。** `CreateTimer`/`Task.Delay(..., timeProvider)` 无需墙钟睡眠即可测试——`Advance`/`SetUtcNow` 越过到期时间时定时器同步触发——Edge 会话过期校验与限流器接受宿主注入的 `TimeProvider`，测试与生产共享同一时钟。

### 修复
- **运行时正确性与并发波次。** 限流记账不再泄漏进游离桶；审计 client 与 actor 事实改为晚期绑定捕获；Snowflake 序列耗尽状态保留；refresh-token 族失败路径可安全重试；Edge 限流排队有界；Edge 会话续期不再能复活已撤销会话。
- **nuspec 校验门接受中央钉版的传递提升。** 该校验先于钉版时代设计，把每个提升钉都误判为未声明——自 CVE 下限落地以来静默破坏了所有 pack。无中央治理的 nuspec 依赖与声明丢失仍然 fail。
- **仓库审计门遵守自身契约。** 禁用模式分析器的测试路径排除生效且不再合并用户正则；文档/覆盖率审计工具的反射失败改为显形而非吞没。

### 变更
- **集成测试跑在临时编排生命周期上**（Redis/MySQL/AMQP/MQTT），本地验证与 CI 一致；tag 发布以隔离 AMQP chaos 恢复台架为门禁。
- **push 门禁现在镜像 CI 每次 push 的 pack 与打包消费者步骤。** nuspec 校验与包验证 API compat 只在 pack 内执行，没有镜像时两类失败都是 CI-first 发现——仅本波次就踩中两次（钉版提升 nuspec 腐败、有意 Edge API 删除）。
- **内部标识扫描 pattern-free 化并入库**，模式清单改经仓库变量注入而非提交在案。

## [0.1.0-alpha.28] — 2026-12-09

### 破坏性变更
- **JWT issuer/key API 从 RSA 形状改为 crypto-agile。** issuer ring 项现在使用 `IJwtPublicSigningKeyMaterial`；`JwtSigning` 签发/验证/JWKS 导出重载与 `ClientAssertion.Sign` 使用算法中立接口；`ClientAssertionPublicKey` 从 `RSAParameters` record 改为不可变 public-JWK 快照。使用文档化 DI/高层流程的消费方通常只需重编译；直接构造 RSA 形状对象的消费方须迁移到接口。compatibility suppressions 已记录这些 alpha 期有意破坏。
- **Dual AuthServer 默认强制 audience 校验。** 必须精确配置 `AuthServer:Audience`；此前省略该值的注册现在会失败，而不是继续接受 issuer 为其他 API 签发的 token。唯一兼容逃生门是显式且危险的 `AuthServer:AllowUnvalidatedAudience = true`。

### 新增
- **ML-DSA-44/65/87 JWT 签发、验证、密钥轮换与 AKP JWKS 导出。** key 按精确 `kid` + `alg` 解析；畸形 AKP key、跨算法混淆、JWK 私钥/对称密钥材料、未定义 JWK 扩展成员与不支持平台全部 fail-closed。Linux 的 ML-DSA 支持要求 OpenSSL 3.5+，必须在运行时探测，不能仅凭 target framework 推断。
- **配置绑定的 issuer key ring 支持 RSA/ML-DSA 混合轮换。** `AddPubSoftJwtIssuerKeyRing` 同时绑定 `Keys` 与 `MlDsaKeys` 节，并在注册时对整个 ring fail-closed 校验。
- **显式非对称算法策略与启动姿态。** bearer 与 Dual AuthServer JWKS lane 默认仍是 RS256-only，只有显式 allow-list 才接受 ML-DSA。startup diagnostics 暴露精确白名单与运行时 `MLDsa.IsSupported` 探测结果；托管 `MapPubSoftJwks()` 会在映射时输出公钥数量与已发布算法。
- **JWT 抗量子迁移指南**（`docs/jwt-pqc-migration.md` / `.zh-CN.md`），覆盖 RS256-only → RS256+ML-DSA-65 混合 → ML-DSA-only 的分阶段 rollout、issuer/consumer 顺序、token/header 尺寸验证、平台支持探测与 ML-DSA 退役顺序。

### 安全
- **static、remote 与 client-assertion 消费路径的 public JWK 校验均为严格形状。** RSA/AKP key 会拒绝私钥成员、对称 `k` 与未定义扩展成员，不再静默忽略。
- **远端 AuthServer JWKS 拉取已加上限并加固。** 响应上限 256 KiB 与 64 把唯一 key，重复 key id fail-closed，调用方取消正常传播，拒绝 user info/fragment，抓取失败日志脱敏 query/user-info/fragment。
- **issuer ring active-key 解析改为序数语义并 fail-closed。** `ActiveKeyId` 必须精确匹配唯一已配置 key；自定义 dictionary comparer 不再可能让 active key 变成 null 或匹配到不同拼写。
- **machine token 的 per-credential signing-key override 会在签发后清零。** 针对单个 credential 临时导入的密钥材料现在在 token 创建后立即 dispose，不再把克隆的 key bytes 留给 GC 非确定性清理。

### 变更
- **远程 OIDC RSA 兼容行为保留：可容忍省略可选 `alg` metadata。** 消费端沿用旧行为根据 RSA key 类型推导 RS256；新发布端仍应显式输出 `alg`。静态 JWKS 保持严格。
- **依赖下限更新。** Microsoft.IdentityModel.Tokens/System.IdentityModel.Tokens.Jwt 为 8.25.0；StackExchange.Redis 为 3.5.0。消费方若有自定义 Redis interface decorator 或手写 fake，升级测试替身前应审查上游 3.5.0 的接口新增成员。
- **发布工程加固。** Public API ledger rotation 现在按删除语义处理 `*REMOVED*` 条目，而不是复制进 shipped ledger；RS0024/RS0050 在本地与 CI build 中作为编译错误强制；source-generated `EdgeEnvelopeJsonContext` 成员已声明进 shipped public API ledger；post-release NuGet indexing probe 的 curl 有明确超时上限。

## [0.1.0-alpha.27] — 2026-12-03

### 破坏性变更
- **JWT 对称密钥现在契约化为 Base64 编码密钥材料。** `JwtSigning.ImportSymmetricKey(keyId, string)` 文档自述矛盾（既称 text 又称 base64）；实现按 UTF8 文本消费，256 位下限实际度量的是字符数而非密钥熵。字符串重载现在解码 Base64 并按解码后密钥字节校验（32-128——RFC 2104 §3 下限为哈希输出长度）。遗留文本密钥须重编码：`Convert.ToBase64String(Encoding.UTF8.GetBytes(text))`——注意这会改变有效密钥字节，已签发 token 将不再验通，升级时应轮换密钥。
- **支付宝响应签名验签现在是强制的且 fail-closed。** 此前当响应缺少 `sign` 字段或渠道未配置 `PlatformPublicKeyPem` 时验签被跳过——剥离攻击或配置遗漏会静默产生未验签的支付链路。缺平台公钥（`NO_PLATFORM_KEY`）与缺签名（`SIGN_MISSING`）现在抛错。
- **`OutboxAuditSnapshotSink<TDbContext>` 构造函数变更**（以 CP0002 抑制登记）。审计 outbox sink 现在通过相同 options 构建的隔离 context 实例写入，与 EF sink 对齐：保存审计 outbox 行不再可能连同提交失败请求遗留的外部跟踪变更。sink 改由 `DbContextOptions<TDbContext>` + `IServiceProvider` 构造；经 `AddPubSoftAuditOutbox` 的 DI 注册不受影响。
- **MQTT 订阅/发布现在固定协议版本 5.0。** `WithSessionExpiryInterval` 是 v5 独有特性——不固定版本时 persistent-session 选项静默无效。仅限 MQTT 3.1.1 的 broker 将拒绝连接；集成矩阵内所有受支持 broker 均已支持 v5。
- **MQTT options 在构造期校验。** 非法 `BrokerUri` scheme（必须 `mqtt`/`mqtts`）与负重连延迟现在立即抛错，不再表现为晦涩的连接循环行为。
- **`JwksKeyProvider` 构造函数变更**（以 CP0002 抑制登记）。provider 现在接收 `IHttpClientFactory`，仅在缓存 miss 时创建命名 JWKS 客户端。此前 singleton 捕获单个 `HttpClient` 会把 factory handler 链钉死，使 DNS/连接轮换失效。经 `AddPubSoftDualJwtAuthentication` 的 DI 注册不受影响；直接构造须改传 factory。

### 变更
- **显式中间件挂载现在优先于自动挂载。** 此前自动挂载实例（以 `Add*` 时 options 前置到管线头部）先执行，显式 `UsePubSoftAudit`/`UsePubSoftRequestSaveChanges` 挂载被当作重复跳过——宿主的显式配置形同虚设。现在自动挂载实例检测到显式挂载即放行请求，文档宣称的"显式 Use 控制顺序与配置"真正成立。
- **熔断器完成通知现在是所有权感知的。** `TryAcquireLease` 返回携带状态代的租约；来自过期租约的完成（获取后状态已迁移）被忽略，不再腐蚀新探针的记账。状态容量耗尽现在 fail-closed（`State.Unavailable`），不再静默放弃跟踪。`TryAcquire`/`RecordSuccess`/`RecordFailure` 保留为兼容包装。
- **Redis 加固波次。** 低于 1ms 的锁租期被拒绝（亚毫秒 `PX` 舍入成不过期键）；锁 options 在构造期快照；`SetMany` 与单键写入执行相同的序列化尺寸上限；Redis 健康检查响应取消。
- **Outbox 租户作用域轮询失败现在被记录。** 单个租户 dispatch 内的异常不再逃避迭代失败记账；每次迭代的首个失败上报 status tracker。
- **retention 清理拒绝脏 context。** `InboxRetentionCleanup` 在传入 context 存在待保存变更时抛错——批量删除绝不同步提交无关请求状态。
- **缓存/监控正确性波次。** `MemoryCache` single-flight 注册与容量检查现在在锁内原子完成；返回未定义枚举状态的健康检查报告 `Unhealthy`；OpenTelemetry 注册快照 options，注册后的变更无法污染管线。
- **RateLimiter 现在是真正的滑动窗口限流器。** 此前实现按标识符固定窗口重置，与契约宣称的滑动窗口矛盾。现在使用标准加权近似 `previous_window * (1 - elapsed/window) + current_window`，且只有当前请求仍放得下加权配额才放行——无需保存逐请求时间戳即可阻止窗口边界双倍突发。拒绝响应的 `ResetTime` 报告按衰减精确解算的最早可准入时刻（帧内计数单独撑爆配额时跨 rollover 求解）——429 `Retry-After` 因此精确，不再是保守的帧边界。
- **`AddPubSoftRequestSaveChanges` 现在自行挂载中间件。** 单次注册经 `IStartupFilter` 同时接好服务与管线——`Configure` 里忘记 `Use*` 不再静默失效。`UsePubSoftRequestSaveChanges` 保留为显式排序路径；两条路径都挂是安全的——每请求只执行一次。

### 修复
- **AMQP 连接恢复委托给客户端 automatic recovery。** `AmqpOutboxDispatcher` 不再用手写重连与 RabbitMQ 恢复循环竞争：连接断开期间 publish 快速失败，outbox 重试复用同一 channel 实例——恢复完成后实例自愈，已记录的 exchange 拓扑一并重建。唯一保留的手动重建是 channel 在连接健康时独立死亡（automatic recovery 永远不会恢复）；连接恢复事件避免把 socket 已开放但 channel 仍在恢复的窗口误判为独立死亡，被替换与半成品资源一律显式释放，automatic/topology recovery 显式固定开启。
- **AMQP 收件恢复委托给客户端自动恢复。** `AmqpInboxSubscriber` 不再在 channel 断开时整体拆除重建连接：连接级丢失由客户端原地自愈——含拓扑与消费者订阅，重投递在同一 channel 实例上恢复。手写退避循环现在只覆盖初次订阅建立，以及自动恢复永远不会修复的唯一情形——连接健康时独立死亡的 channel，其在同一连接上重建。连接恢复事件避免把 socket 已开放但 channel 仍在恢复的窗口误判为 channel 独立死亡；替换消费者先提交再释放旧 channel，清理失败不会拆除存活订阅。初次建立在退避重试前会回滚释放半成品 channel/connection 资源。channel 健康时被 broker 取消的消费者（队列被删除、管理端取消）现在原地重新订阅——`DeclareTopology` 开启时一并重建队列——不再静默空转；优雅停机路径也真正执行消费者取消步骤。
- **空权限要求在构造期失败。** `RequirePermissionAttribute` 拒绝 `PermissionFlags.None` 与未定义 flag 位，不再构造出 vacuous pass 或永不可授权的要求。
- **EF denylist 契约与幂等行为对齐。** 同一 token id 的重复吊销明确为 upsert，与 memory/Redis 实现一致——吊销已经成功后的重试不再失败。

### 新增
- **`AddPubSoftAudit` 自动挂载审计中间件**（同一单行模型），`AuditMiddlewareOptions` 经注册重载传入。`AuditMiddleware` 同时加了双挂载防护——Add+Use 每请求只写一行。
- **`Use*` 侧配对检查 fail-loud。** 挂载 request save-changes 或审计中间件而服务未注册时，启动期告警并点名缺失类型——不再静默退化为 no-op；alpha.26 的审计侧检查已沉淀为共享管线基础设施（`PipelineRegistrationGuard`）。
- **编译期 Add/Use 配对分析。** `PubSoft.AspNetCore` nupkg 内置 `PubSoft.ConsumerAnalyzers`：当标有 `[PubSoft.Registration.RequiresServices]` 的 `Use*`/管线扩展被调用、而编译体内无任何匹配注册（标注 `[RegistersServices]` 的 `Add*` 调用或直接 `AddScoped`/`AddSingleton`/`AddTransient`/`TryAdd*` 注册）时，PUBSOFT039 报警告。宿主包装方法可标同样属性保持配对可见。

## [0.1.0-alpha.26] — 2026-12-01

### 破坏性变更

- **`IOutboundContractRegistry` 新增 `Register` 成员**（CP0006 抑制）。接口实现方须补充显式注册方法；仅消费内置注册表的调用方不受影响。手动注册是程序集扫描之外的 AOT 安全路径。
- **AMQP/MQTT inbox 订阅者：scoped 处理器的推荐构造方式变更。** 新增 `IServiceScopeFactory` 重载为每次投递创建 DI scope，receipt 与 handler 共享同一 scoped DbContext；把 scoped `IInboxMessageProcessor` 传给原重载会被单例订阅者捕获（`ValidateScopes` 下抛异常，否则把上下文钉满进程生命周期）。原重载保留给 singleton 安全的处理器。
- **未配置凭证 key 的机器 token 默认拒绝签发。** `MachineTokenProvider` 不再为未知 key 签发空 claims 的有效 token——静默回退会制造宿主从未配置的凭证。依赖旧行为的宿主须通过 `MachineTokenOptions.AllowUnconfiguredCredentials` 显式 opt-in。
- **钉钉投递要求 HTTP 成功与厂商 errcode 双重满足。** 非 2xx webhook 响应即便 body 解析为 `errcode: 0` 也判定失败——代理或上游故障不再能抑制未送达通知的重试。
- **畸形 token 过期数据判定获取失败。** `HttpTokenProvider` 对非正数或非数字的 `expires_in` 按获取失败处理，不再回退静态有效期缓存——失效 token 不再被继续使用。
- **携带凭证的 HTTP 客户端不再跟随重定向。** OAuth providers、微信 token provider、Teams/钉钉 webhook 渠道已禁用自动重定向（`DisableAutoRedirects`）：重定向响应以可检查的 3xx 结果呈现，不再被静默重放——连同凭证——到重定向指向的任意源。合法使用重定向的端点现在必须配置最终 URL。
- **Redis 锁键不得含花括号。** 含 `{`/`}` 的 key 或前缀会破坏 Cluster hash tag——该 tag 保证锁与围栏计数器同槽；现在响亮拒绝，不再静默弱化互斥。
- **容量边界现在显式失败或降级。** `MemoryStateStore` 超过 4096 条目即抛出（生产请用 EF Core store）；调度器 overlap 守卫在超过 1024 个不同动态 job 名时 fail-closed 跳过执行；熔断器/regex 缓存/in-flight factory 缓存超 cap 后降级为无记忆或不协调行为，不再无界增长。确切语义见各包 README。
- **OAuth provider 端点返回非成功 HTTP 状态现在响亮失败**，不再把错误响应当成可能为空的成功载荷解析。
- **Edge 签名请求现在强制单次 nonce。** Hmac/Md5 请求必须携带 `nonce`；签名时间窗内重放同一 nonce 将被拒绝（`10401`）。宿主必须注册 `INonceStore`（如 `MemoryNonceStore` 或分布式实现）——未注册存储时签名验证 fail-closed。
- **成员作用域写入在未绑定成员时 fail-closed。** 成员作用域激活但无当前成员时，持久化实体一律拒绝——即便其 `MemberId` 为 null；此前 `null == null` 判等会静默通过守卫并产生幽灵行。
- **`EfCoreAuditSnapshotSink<TDbContext>` 构造函数变更**（已按 CP0002 显式抑制）。审计持久化改为经隔离上下文实例写入，不再使用请求作用域上下文：保存审计记录不再可能意外提交失败请求遗留的跟踪变更。

### 修复
- **RabbitMQ 4.3+ 毒消息投递现在可收敛。** AMQP 订阅者重投路径由 `basic.nack` 改为 `basic.reject`——RabbitMQ 4.3 起 `nack(requeue)` 不再计入 quorum 队列 delivery-limit，毒消息在配置 `x-delivery-limit` 下仍可无限重投；`reject` 在全部支持版本上计数。新增 `AmqpInboxOptions.QueueType`/`DeliveryLimit`/`DeadLetterExchange`/`DeadLetterRoutingKey` 声明收敛拓扑。
- **JWKS 单文档密钥数有界。** `JwksClientAssertionKeyOptions.MaxKeysPerDocument`（默认 64）在解析前 fail-closed——单份恶意 JWKS 不再能烧干 RSA 验证 CPU 或以数千 key 占满缓存条目。
- **Redis fencing 在续租与错误下保持。** 续租现在同步延长有限保留期 fence 计数器 TTL（此前计数器可在持锁期间过期致下一 token 回退）；获取脚本先 INCR 再写租约，计数器污染不再留下无句柄租约；取消 `AcquireAsync` 会尽力释放 Redis 实际已取得的租约，不再任其等过期。
- **缓存单飞等待响应调用方取消。** `MemoryCache.GetOrSetAsync` 取消即脱离等待但不杀共享 factory，登记生命周期严格跟随任务本身——取消的等待者不再能为同一 key 引发第二个 factory。
- **客户端断言防重放覆盖完整接受窗口。** nonce 存储收到 `exp + ClockSkew`——skew 窗口内仍合法的 assertion 正常通过验证而非死在 nonce 步，jti 在整个窗口关闭前不可重放。
- **OAuth 响应体流式限长。** 所有 provider 调用使用 `ResponseHeadersRead` 加分块字节上限——超限响应不再先整段缓冲才被检查。
- **进行中通知抑制可诚实区分。** 在首次发送进行中就被抑制的重复调用现在报告 `suppressed-inflight` 而非 `suppressed`——按 `Success` 完成 outbox 式意图的调用方不再混淆"投递未知"与"已送达"。
- **加密迁移诚实性三连修复。** 复合/无主键实体的加密列计入报告（`UnsupportedEncryptedColumns`）不再静默跳过；CAS 守卫按字节比较（排序规则等值不再能覆盖并发大小写变体写入还误报成功）；轮转密文生成时的活动密钥故障响亮中止迁移，不再被当成不可解密值吞没。
- **调度器状态存储不再丢失并发写入。** 过期条目删除在两个实现中都改为条件/原子——内存存储按 pair 匹配移除、EF Core 存储用单条带谓词 `DELETE`——与过期观测并发写入的新值不再被误删。
- **Inbox `ProcessedAt` 意为完成时刻。** 去重回执仍在 handler 运行前插入（准入令牌），但时间戳在同一事务内更新为完成时刻——保留窗口不再被 handler 时长静默缩短。
- **有界响应读取落到实处。** `ReadAsStringBoundedAsync`/`ReadAsByteArrayBoundedAsync` 在读取过程中截流（声明长度预检+逐块累计）；已应用于 webhook 渠道、支付宝 token 响应、微信 token 端点——后者对空 token 也不再报告成功。
- **权限授予读取使用单一一致快照**，并在内存中按序数复核 client code——数据库大小写不敏感排序规则不再能跨 client code 扩大授权。
- **权限管理拒绝脏工作单元。** 授权管理器在共享上下文跟踪外部待提交变更时抛出异常，不再将其静默裹入权限事务。
- **Outbox 租约归属在领取后复核。** 在原子租约更新与批次读取之间被其他 worker 重新认领的行将被排除，不再按他人租约处理。

### 新增
- **面向 AOT/裁剪宿主的免反射快路径。** 领域事件：`DomainEventOptions.RegisteredHandlersOnly` 经 `AddPubSoftDomainEventHandler` 登记的编译期类型化 invoker 分发——含值类型事件、零 `MakeGenericType`。Outbound：`IOutboundContractRegistry.Register` 加 `OutboundContractFieldSet` 委托 getter 替代 attribute 扫描与 `GetValue`；`ApiContractMetadata.RequiredValidator` 替代 attribute 校验；`AddOutboundEngine()` 无扫描接线 DI。映射：`Map(source, mapper)`/`MapList(source, mapper)` 显式委托重载，`Convert<S,D>` converter 升级为完整映射路径；表达式编译默认路径已诚实标注 `RequiresDynamicCode`。逐 API 的 JIT-only↔AOT 路径对照见 `docs/aot-feasibility`。
- **控制器激活启动检查**（`PubSoft.AspNetCore`）。`AddPubSoftControllerActivationCheck` 启动时在校验作用域内激活每个已发现控制器，闭合 ValidateOnBuild 盲区：控制器不在服务注册表内，构造依赖缺失否则只在首请求暴露——冷门端点甚至永不暴露。
- **审计管线注册警告**。`UsePubSoftAudit` 在中间件已入管线但 `IAuditScope`/`IAuditSnapshotSink` 未注册时打启动期大声警告——此前审计静默退化为无操作。

## [0.1.0-alpha.25] — 2026-11-30

### 新增
- **二进制完整性探针**（`PubSoft.AspNetCore`）。`ProbeBinaryIntegrity` 在启动期对关键契约背后的实现方法强制 JIT，与已加载 PubSoft 二进制失配的中间层程序集在部署时即失败，而不是在请求路径内抛出 `MissingMethodException`。
- **二进制兼容门禁。**pack 时包验证对每个包与上一已发布版本做 diff；有意破坏必须在入库的 `CompatibilitySuppressions.xml` 条目中指名。已发布 API 台账每次发布后轮转，对已发布 API 的删除在编译期即触发 RS0017；每次发布在 GitHub release notes 附机器生成的断裂清单。见 `docs/version-wave-protocol.md`。

## [0.1.0-alpha.24] — 2026-11-28

### 破坏性变更
- **outbox 事件契约键必填。** `IOutboxPublisher.PublishAsync` 必须显式传 `eventType`——CLR 全名回退已移除。审计快照事件使用稳定键 `pubsoft.auditing.snapshot.v1`；按 CLR 类型名匹配的消费者须迁移或先排空 outbox。
- **MQTT inbox 确认改为手动。** `MqttInboxSubscriber` 仅在 inbox 登记加 handler 完成后确认；handler 失败现在触发重投而非静默丢弃。
- **Logging sink 失败行为。** 持续抛异常的 sink 按倍增退避隔离而非每批重试；被跳过批次丢弃。经 `GetSinkStates()` 监控。

### 新增
- `IOutboxEventSerializer` 接缝——trimmed/AOT 宿主可注入显式 JSON 策略与源生成 metadata。
- `EfCoreTransactionExecutor`——fail-closed 单 DbContext 事务件，显式 commit 验证探针。
- `OutboxWorkerStatusTracker`——低基数 worker 状态快照（轮询生命周期、连续失败、批次结果），供宿主健康接线。
- Edge client 源生成信封 context + `JsonTypeInfo` 响应接缝；`EdgeAuthScheme` wire 名跨路径字节一致。
- `LogSinkQuarantineOptions`/`LogSinkState` 诊断面。
- 滚动失败率熔断模式（opt-in）、有界重试抖动、总超时预算内的 `Retry-After` 尊重。
- `BoundedJitter` + AMQP/MQTT inbox 重连 `ReconnectJitterRatio`（默认 0.2）。
- analyzer wave 3：PUBSOFT059-062（`GC.Collect`、恒真 rows-affected 判断、被忽略的 `TryParse`、被丢弃的 fire-and-forget 任务）。

### 安全
- Redis refresh-token family 消费修复 Redis Cluster 语义：family key 显式传入原子 consume 脚本；缺失 token 记录不再能被 consume race 重建。

## [0.1.0-alpha.23] — 2026-11-26

### 修复
- 业务反馈的配置绑定与环境告警重发缺口闭合。
- 全面缺陷评审的持久化与正确性缺口闭合。
- RabbitMQ CI 节点以 rabbitmq 用户启动，prelaunch 后存活。

### 变更
- CI：分层门禁、共享覆盖率门、AMQP 集成覆盖；pre-push 门禁对齐 CI 集成测试环境。

## [0.1.0-alpha.22] — 2026-11-25

### 新增
- 通知与告警健壮性波次；告警规则收件人与模板编码透传。
- AMQP inbox subscriber，补齐 AMQP 消费路径。
- 可读的 scheduler 配置绑定与启动 lint。

### 修复
- HTTP 探针健康检查并行执行。
- 配置解析与 HTTP 失败诊断上浮。
- `AlertJsonContext` 字符串枚举告警规则反序列化。

## [0.1.0-alpha.21] — 2026-11-20

### 新增
- W3C 关联传播与 `PubSoft.Tracing` span 导出器。
- 审计行盖印环境 W3C trace id。
- Native AOT consumer smoke 覆盖 `PubSoft.Tracing`。

### 修复
- 签名、日志与 JWKS 热路径分配裁剪。
- 审计强化轮次：生命周期、边界、fencing 单调性、JWKS 严格边界、调用方-owned 密钥生命周期、可索引关键字。

### 安全
- 传递依赖 `Logging.Abstractions` 经直接引用钉死。

## [0.1.0-alpha.20] — 2026-11-18

### 新增
- 分布式锁上的 fenced executor 与 periodic worker。
- 配置驱动的缓存提供器选择。
- AMQP outbox dispatcher，publisher-confirm 投递。
- EF 分页扩展与慢查询拦截器接线。
- Edge 签名密钥池 readiness 状态面。
- 启动校验检查，详细 options 错误与非空配置读取。

### 修复
- machine token 签名密钥校验按 UTF-8 字节长度计量。

## [0.1.0-alpha.19] — 2026-11-14

### 变更
- 依赖维护波次：Microsoft 10.0.15 + StackExchange.Redis 3.4.35。

### 修复
- allow-list README 示例改用文档前缀替代私网段。

## [0.1.0-alpha.18] — 2026-11-14

### 新增
- 显式空策略的 allow-list 门控件。
- token 凭证 configure-request 钩子；远程 client 凭证验证器 caller-auth 配置钩子。
- JWKS client-assertion 密钥提供器。
- 远程 edge 签名密钥提供器，注册表刷新加本地回退。

### 变更
- analyzer wave 2（PUBSOFT056-058）加 IDE0005/CA53xx 质量门。

### 修复
- HTTP 工厂客户端释放、导出类型守卫、序数字符串比较。

## [0.1.0-alpha.17] — 2026-11-11

### 新增
- 可移植 EF 安全存储与隔离 consumer smoke。
- refresh family 轮换与 token 拒绝列表，memory/Redis/EF 三存储。
- client 凭证升级：远程验证器与 RS256 断言。
- JWT 签发方密钥环与托管 JWKS 端点。

### 安全
- 审计波次：fail-closed 作用域删除与审计查询、migrator compare-and-swap、诊断隔离。

### 修复
- migrator 密钥集分页；审计捕获开关启动告警。

## [0.1.0-alpha.16] — 2026-11-10

### 破坏性变更
- `AuditMiddlewareOptions` 捕获开关（`CaptureClientIp`/`CaptureUserAgent`/`CaptureActor`）默认关闭——静默取证数据丢失风险见升级笔记。
- `AesGcmEncryptor.Decrypt` 改抛 `PubSoftDecryptionException`（`CryptographicException` 子类）；精确类型捕获须迁移。

### 新增
- metadata 绑定的加密列迁移器。
- 类型化解密失败、密钥轮换、配置注册与启动探针。
- 启动诊断管线与升级笔记。
- 双版本流（`alpha.*` 发布 / `dev.*` 内部迭代）。

### 变更
- 评审强化分析器 PUBSOFT045-054 + DocsTool 统一台账 CLI；文档治理清扫。

### 修复
- `Use*` 中间件 null-options 启动崩溃（PUBSOFT055）。
- 外部评审轮：密钥校验、OAuth appid、限流竞态。

## [0.1.0-alpha.14] — 2026-11-14

### 破坏性变更
- **持久化 ID 统一为 `long` Snowflake，弃用 `Guid`。** `AuditLogRecord.Id`、
  `AuditEntityChangeRecord.Id`/`AuditLogId`、`OutboxMessage.Id`、
  `InboxReceipt.MessageId`、`IOutboxPublisher.PublishAsync`（现 `Task<long>`）
  及全部 `IOutboxStore`/`IInboxMessageProcessor` 签名由 `Guid` 改为 `long`。
  `LeaseToken` 保留 `Guid`——fencing nonce 非标识符。
- **EF 审计持久化与 Outbox 强制注册 `IIdGenerator`**（`services.AddPubSoftIdGenerator(workerId)`）。
  DI 构建期解析，缺失即 fail-closed——持久化 id 路径不再有 `Guid.NewGuid()` 静默兜底。
- `EfCoreOutboxPublisher<T>` / `EfCoreAuditSnapshotSink<T>` 构造器新增 `IIdGenerator` 必填依赖。
- `SchedulerEngine` 构造器新增 `IDistributedLock?` 参数（多副本互斥）。

### 新增
- `IIdGenerator`（`PubSoft.Core`）——客户端 `long` id 策略缝；
  `SnowflakeIdGenerator` 为内置 53 位 JS 安全实现。
- `AddPubSoftIdGenerator`（`PubSoft.DependencyInjection`）——三种注册：
  显式 `workerId`、options 委托、`PubSoft:IdGenerator:WorkerId` 配置绑定。
  workerId 缺失/越界注册期抛错；`TryAdd` 让位宿主自有生成器。
- `LegacyIdMap` + `ConfigurePubSoftLegacyIdMaps()`——Guid→long 迁移 shim：
  `(EntityType, LegacyId)` → `NewId` 唯一映射，迁移完成可退役。
- `ConfigEncryptionKeyRing` + `EncryptionKeyRingOptions`——内置 config 驱动
  `IEncryptionKeyRing`（`ActiveKeyId` + `Keys:{id}=base64`）；KMS 实现仍走契约。
- `IClientSignatureVerifier` + `ClientSignatureRequest`（`PubSoft.AspNetCore`）——
  签名客户端凭证缝：`X-Signature` 头存在时宿主 verifier 完全拥有签名协议
  （请求材料 + body 流而非预哈希）；无签名头仍走明文 `IClientCredentialVerifier`。
- `AddCurrentSubjectAuditActor`——`ICurrentSubjectAccessor` 桥接为
  `AuditActorContext`，已解析 subject 零映射入审计。
- `SchedulerOptions.DistributedLocking` + `DistributedLockLease`——每个到期 job
  经宿主 `IDistributedLock` 抢 `pubsoft:sched:{jobName}` 锁；开启但无锁注册全部跳过。
- `RedisHealthCheck` + `AddPubSoftRedisCheck`——PING + 延迟探针，EF 健康检查的
  Redis 对应件。
- `IdentityUserLogin` + `ConfigurePubSoftIdentityUserLogins()`——外部登录绑定
  （`LoginProvider`/`ProviderKey` → user），`(TenantId, LoginProvider, ProviderKey)`
  唯一索引 + `ExtJson` 扩展。
- `HmacSignatureEncoding`/`HmacTimestampUnit`——`HmacValidationOptions` 增加
  编码（LowerHex/Base64）与时间单位（Seconds/Milliseconds）两档 profile，
  兼容 `ClientSigner` 线格式与 hex/秒 对端。
- 每 cid 独立 JWT 签名密钥、可配 JWT claim 方言、身份锁定 + `ExtJson`、
  EF 加密字符串转换、`IEncryptionKeyRing` 缝、审计 `Detail` 映射。

### 变更
- 全部持久化 `long` 主键强制 `ValueGenerated.Never`
  （`ApplySnowflakeIdConventions`）——EF 不会回填 identity/NEWID。
- `IdentityUser` 增加锁定字段与 `ExtJson` 扩展列。
- 机器 token 在 `IClientSigningKeyProvider` 解析到密钥时按 cid 独立验签。

### 文档与工具
- `PUBSOFT037`——源码 `///` 注释必须 ASCII/英文；zh-CN 经
  `lib/{tfm}/zh-CN/` 卫星 IntelliSense 管线下发（VS 按 UI 语言自动取）。
- `PUBSOFT038`——公开/受保护成员必须有 `///` 文档；按包经
  `PubSoftDocDiscipline=full` 门控。42 包全部扫至零违规（约 1.5k 成员）。
- `docs/host-integration-checklist` 新增「标识生成」节；11 包 README 双语
  同步；docs 索引补治理与 checklist 条目。

## [0.1.0-alpha.11] — 2026-11-05

### 变更
- `EfCoreHealthCheck<TDbContext>`：基类/抽象上下文类型改在注册期拒绝
  （`ArgumentException`），不再永远 Unhealthy——须传 `AddDbContext` 注册的
  具体类型。支持 `IDbContextFactory<T>` 注册的上下文。
- `IPubSoftModule`：新增 `OnInitializationAsync`/`OnShutdownAsync`（sync 钩子
  桥接兼容）；`ModuleOrchestrator` 改为异步优先。
- `AddPubSoftMachineTokens`：`ITokenProvider` 同时注册 keyed `"machine"`
  服务——多提供方共存时经 `[FromKeyedServices(MachineTokenProvider.ServiceKey)]`
  确定性解析。

### 新增
- `WebModuleContext` + `UsePubSoftModulesAsync`——web 宿主模块生命周期胶水；
  `StartPubSoftModulesAsync` 覆盖通用宿主。
- `MachineTokenOptions.IsValid`——启动期 issuer/audience/key-id 卫生、
  生命周期上限、256-1024bit 签名密钥校验。

### 文档 / 工具
- 三层文档治理 + 模板 + 变更触发矩阵。
- `LLMS.txt` AI 集成索引；提交门禁脚本（`check-commit.sh`、
  `check-doc-drift.sh`、`verify-before-push.sh`）。
