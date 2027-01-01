---
purpose: 下游消费方逐版本升级卡点说明。
audience: 跨版本升级 PubSoft 的消费方。
owner: PubSoft 维护者
last-reviewed: 2027-01-01
---

# 升级说明

## 版本流

| 流 | 渠道 | 面向 |
|---|---|---|
| `0.1.0-alpha.*` | nuget.org | 外部消费、正式发布 |
| `<last-alpha>.dev.yyyymmdd.<seconds>.g<commit>[...]` | 仅内部源 | 内部业务验证；永不上 nuget.org |

内部 dev 流现在以最近发布的 alpha 为基底（例如 `0.1.0-alpha.34.dev...`）。这个排序是刻意的：高于该 alpha、低于下一个 alpha。旧的裸 `0.1.0-dev.*` 在 NuGet prerelease 词法排序中高于整条 alpha 线，可能劫持浮动 restore；不要再发布或消费该形态，内部源中存量裸 dev 条目应隔离处理，不能视为 alpha 谱系的一部分。

内部源仅用于 dev 业务验证。它可能作为镜像基础设施缓存公开包，但该缓存不是 release 分发或内部验证渠道。消费内部 dev 包需要 `packageSources` 里的内部源**以及** `PubSoft.*` 的 `packageSourceMapping` 条目。全局 `*` 映射到 nuget.org 会静默滤掉内部源：restore 只报 NU1102"找不到版本"，不提示是被源映射过滤。先查映射再怀疑没发包。

刚推送后的 NU1102 还可能是缓存抖动：`dotnet restore --no-cache` 重试先行，再排查其他。

## 0.1.0-alpha.35

- **破坏性 schema/模型演进：外部登录绑定改为 app-scoped。** `IdentityUserLogin` 新增类型化 `AppId` 与 `UnionId`。对应用作用域内签发用户标识的 provider，`ProviderKey` 仍是该应用作用域内标识（通常是 app-scoped openid）；`UnionId` 只是跨应用相关键，绝不能取而代之。新绑定走 `IdentityUserLogin.CreateAppScoped(...)`。旧构造函数保留给迁移行，`AppId` 为空字符串 legacy/unknown 哨兵；宿主确认真实作用域后可用 `CompleteAppScope(appId, unionId)` 一次性自愈。`ExtJson` 仍是不透明 provider 元数据，不得作为 appId/unionId 等可查询键的主存储。

- **登录绑定需要 EF 迁移。** `ConfigurePubSoftIdentityUserLogins()` 现在映射 `(TenantId, LoginProvider, AppId, ProviderKey)` 唯一索引，以及非唯一 `(TenantId, LoginProvider, UnionId)` 相关查询索引。既有表的宿主必须在 provider 专属迁移中添加长度 128、必填、默认空串的 `AppId` 列与可空长度 256 的 `UnionId` 列，显式回填/分类 legacy 行，并替换旧的 `(TenantId, LoginProvider, ProviderKey)` 唯一索引。该哨兵绝不是新绑定可用的应用 id。由于 `TenantId` 可空，依赖 null/host 作用域且需要唯一索引充当硬并发闸的宿主，还必须以 provider 专属方式归一化租户键；可空 SQL 唯一键不能跨 provider 保证 host-scope 唯一性。

- **Edge client-policy 拓扑为 additive，但准入行为收紧。** `EdgeClientPolicy` 与 `IEdgeClientPolicyProvider` 把已登记客户端拓扑表达为非空 `AllowedSchemes` 集合，并与签名材料分轴。公开客户端可以合法登记 `[none, session]` 且无 secret；受信客户端可以登记 `[hmac]` 并持有服务端秘密。实际准入是 client 策略与 handler scheme 声明的交集；MD5 必须两侧都显式允许。迁移期 legacy `IEdgeSchemePolicy` 单 pin 路径仍可运行，`RemoteEdgeSignKeyProvider` 会把 legacy `FetchKeys` bundle 适配进同一模型。

- **远端 Edge 凭证注册现在有两种互斥 fetch 形态。** 目标形态用 `FetchClientPolicies`，legacy 形态用 `FetchKeys`，二者不能同时配置。client-policy 模式下本地兜底 key 被视为显式受信的应急 HMAC 客户端。无效 policy bundle fail-closed 并保留上一份可用池；legacy 非空 scheme pin 若不是已知 scheme，现在会使 bundle 无效，而不是静默变成未 pin。`EdgeClientPolicy` 的诊断输出会对签名材料脱敏。

- **未知 Edge client 是显式迁移模式。** `EdgeGatewayOptions.UnknownClientBehavior` 在 alpha 中默认 `LegacyOpen`，让既有未 pin 的非 MD5 client 继续工作，同时输出 warning 供盘点。生产宿主应完成登记盘点并切到 `Reject`。`LegacyOpen` 永不放开 MD5。

- **session 绑定行为变化：session 持久化类型化 `ClientId` 与 `AppId`。** 网关会拒绝在 envelope clientId 不同的请求中重放 sessionKey，返回 `edge.session-client-mismatch`。`EdgeContext.AppId` 暴露服务端权威登录应用；handler 必须使用它，而不是相信调用方自报的 appId。升级前序列化的存量分布式 session 缺少这些字段，client id 为空，将命中新 mismatch 校验——升级时请安排一次性重新登录窗口。

- **一等操作元数据需要 audit 存储迁移。** `PubSoftAuditLogs` 新增可空 `EntryPoint`（`varchar(32)`）、`OperationName`（`varchar(256)`）与 `CorrelationId`（`varchar(128)`）列，以及操作/关联索引。即使列为 null，EF insert 也会携带全部映射列，因此必须先执行宿主侧 additive 迁移，再部署升级后的 sink。同一波中，HTTP 行在无 W3C `Activity` 时不再把框架请求 correlation id 抄进 `TraceId`；该值现在落入 `CorrelationId`。依赖旧回退行为的查询、看板或取证 runbook 必须改按 `CorrelationId` 关联/过滤非 W3C 请求 id。`AuditOperationContext.TraceId` 同样严格要求 W3C trace-id 形状；不透明业务传播 token 必须放 `CorrelationId`，不要塞进 `TraceId`。

- **行为放宽：显式禁用的审计 scope 转为惰性。** `AuditScopeOptions.Enabled = false` 时，已初始化 scope 的捕获/失败 mutator 现在是 no-op，finalize 返回 null，而不是抛错。未初始化与 finalized 后的误用仍 fail-fast。刻意关闭审计因此不再压垮操作，但这不是隐蔽 mutation 通道：生命周期违约仍然响亮。
- **`AuditOperationExecutor` 默认把操作本身视为证据。** 非 HTTP 操作是显式审计 opt-in，因此即使成功 handler 没有追加业务或实体证据，也会落一行携带 entrypoint、operation name、actor 与 correlation 元数据的 operation 审计。高频消费方只有明确希望恢复 evidence-free success suppression 时才设置 `AuditOperationExecutorOptions.AlwaysEmitOperationAudit = false`；disabled scope 无论如何都不产行。这不把审计并入业务事务，也不在 inbox 重投下提供 exactly-once。
- **`PubSoft.Auditing.Outbox` 只有转发，不是完整持久化管线。** 注册 `AddPubSoftAuditOutbox<TDbContext>()` 会提供 `IAuditSnapshotSink`，因此可以让管线组合检查通过；但包内没有 `pubsoft.auditing.snapshot.v1` 的内建 consumer/persister。缺少宿主自有幂等消费者时，snapshot 只会滞留为 outbox 行，审计表仍为空。目标是托管直写审计表时使用 direct EF persistence。

- **受控 requeue 需要 outbox 存储迁移。** `PubSoftOutboxMessages` 新增 `RequeueCount`（非空整数，存量行为零）、可空 `LastRequeuedAt` 与可空 `LastRequeueReason`（`varchar(256)`）。`LastRequeuedAt` 是保存 UTC ticks 的 `bigint`，与 provider 现有时间戳表示一致。必须先执行宿主侧 additive 迁移，再部署升级后的 provider。requeue 本身永不自动执行：操作者授权、payload 访问策略、业务审计与 replay 批准仍是宿主责任。

  本波 canonical MySQL 形态 additive migration（按宿主数据库 provider 调整引号/类型名）：

  ```sql
  ALTER TABLE `PubSoftOutboxMessages` ADD `LastRequeueReason` varchar(256) NULL;
  ALTER TABLE `PubSoftOutboxMessages` ADD `LastRequeuedAt` bigint NULL;
  ALTER TABLE `PubSoftOutboxMessages` ADD `RequeueCount` int NOT NULL DEFAULT 0;

  ALTER TABLE `PubSoftAuditLogs` ADD `CorrelationId` varchar(128) NULL;
  ALTER TABLE `PubSoftAuditLogs` ADD `EntryPoint` varchar(32) NULL;
  ALTER TABLE `PubSoftAuditLogs` ADD `OperationName` varchar(256) NULL;

  CREATE INDEX `IX_PubSoftAuditLogs_CorrelationId`
  ON `PubSoftAuditLogs` (`CorrelationId`);

  CREATE INDEX `IX_PubSoftAuditLogs_TenantId_EntryPoint_OperationName_StartedAt`
  ON `PubSoftAuditLogs` (`TenantId`, `EntryPoint`, `OperationName`, `StartedAt`);
  ```

  部署顺序按每个数据库独立满足 schema-first：旧二进制可以继续使用 additive shape，但新二进制不得写入未迁移库。多库环境中每个库都遵守同一局部顺序，独立数据库之间的相对顺序不重要。多宿主滚动部署时，先把某个库迁完，再把升级后的 host/worker 指向它。

- **行为破坏变更：outbox 租户隔离转为显式且更严格。** store 的认领/完成/失败迁移现在直接叠加当前租户谓词，不再依赖 model 发现顺序。host scope 不再认领租户行，租户 scope 也不再认领 host 或他租户行。这也让 worker topology 成为部署关键面：不注册 `IOutboxScopeProvider` 时，worker 只 drain 其 scoped 上下文解析出的单一 ambient 租户分区；catalog helper 默认 `IncludeHostScope = false`，会排除 host 行。topology 之外的行会静默滞留。上线前必须明确哪个 worker 负责 host 分区与每个启用租户分区。worker 现在启动时输出一次 scope topology；但它刻意不扫描表并替整个 fleet 判定安全，因为自定义 provider 可能有意把分区分片到不同副本。fleet 级 backlog/dead-letter 监控仍归宿主。

- **消费运维面为 additive。** MQTT 现在传播 `x-outbox-correlation-id`；AMQP/MQTT subscriber 新增 context-handler 重载以暴露消息 id、aggregate key 与 correlation id，旧 handler 形态保持源兼容。`InboxConsumerStatusTracker`、持久 inbox watermark 与 `IOutboxDeadLetterOperations` 是运维原语，不是业务 SLO 或自动 replay——新鲜度阈值、授权、审计与 replay 批准仍由宿主定义。

- **安全加固：OAuth 凭证传输边界显式化且有界。** 携带凭证的 query 值现在逐参数编码；OAuth typed client 移除会输出请求 URI 的默认 `IHttpClientFactory` logging pipeline；GitHub userinfo 改用 `Authorization: Bearer` header；token POST 显式声明 `Accept: application/json`；进程级微信/企业微信 token cache 有固定的 distinct app key 容量上界，容量满时跳过缓存但取 token 仍成功。vendor 协议形态不变，若干 vendor 仍要求 query 携带凭证。启用这些链路时，反向代理 access log、full-URL APM tag、网络抓包与自定义 `HttpMessageHandler` pipeline 都必须按宿主侧 secret-bearing 面处理。
- **行为加固：进程内协调元数据现在有 cardinality 硬边界。** `MemoryCache` 的 factory writeback 协调表有固定容量上界；饱和时 factory 仍执行并返回正确值，但不再 coalesce/writeback。`MachineTokenProvider` 的 distinct credential key token cache 有固定容量上界；容量满时签发仍成功，只是新 key 不缓存。`LoadBalancer` 的 tracked host 表有固定容量上界：已跟踪 host 的 increment 仍成功，但容量满时对新的 distinct host increment 会抛 `InvalidOperationException`，而不是让 caller-controlled cardinality 无界增长内存。上线前复查 host/cache/credential key cardinality。
- **安全修复：EF 主体吊销纪元在并发前向写下保持单调。** alpha.34 的 EF 实现可能把刚插入的较低纪元行误判为 ahead-or-equal 行，从而丢弃并发写入的较晚吊销纪元。alpha.35 修正 probe/insert retry loop，使并发前向写恒收敛到较晚纪元。无 schema 变化，但使用 EF store 的宿主应同时升级全部写方；只要 fleet 中仍残留 alpha.34 写方，它就仍可能输掉这个 race。
- **元数据 additive rollout：`PubSoft.Core` 公开类型现在携带一等 API-level 标注。** Stable/Preview/Experimental 层级以 assembly metadata 可见，PUBSOFT067 执法层级代数，阻止 stable 类型暴露未评级或更低层级 PubSoft 类型。这是升级审查元数据，不是行为迁移：调用方无需动作，但下游可据此优先审查 preview/experimental 面。
- **Edge registry 写入形状必须落后于读取方 rollout。** 多 scheme `AllowedSchemes` policy 条目是新的 registry shape，而 `FetchKeys` 只是单 pin legacy projection，无法忠实表达这些条目。在所有必须读取它的 gateway/client-policy consumer 升级完成前，或控制面刻意向旧 consumer 提供 legacy projection 前，不要让控制面把更丰富 shape 当成唯一表示开始写入。放开 registry 写入前先盘点 fleet reader 版本。
- **即使 alpha.35 在 IL 面 additive，PubSoft 包闭包仍必须 lockstep。** 公开签名兼容不覆盖 schema-first 迁移、tenant topology、session admission、audit evidence semantics 或行为安全修复。rollout 前扫描最终宿主 lockfile，要求每个 `PubSoft.*` resolved 条目都等于目标 wave。direct pin 能减少误升，但不能证明传递闭包一致。PubSoft 仓库提供可复制扫描脚本 `scripts/check-pubsoft-lockfile-closure.sh <exact-version> <repo-root>`；启动 binary-integrity probe 仍然有用，但它不是 mixed-version additive closure 安全的证据。
- **发布供应链加固影响内部包消费方。** 发布 pack 固定确定性时间戳并归一编译器 source path；release tag 必须同时匹配 `PubSoftVersion` 与被构建提交；consumer smoke 可验证即将发布的同一批预打包 artifact；NuGet push 包装器在上传前经远端 flat-container 内容比较 NuGet content hash：版本不存在则推送、内容一致则幂等成功——即使 nuget.org 已对存储副本 repository-sign——同号不同内容则整波中止。`SHA256SUMS` 记录的是上传前原始字节；nuget.org 下载字节可能仅因 repository signing 添加 `.signature.p7s` 而不同。内部源必须配置为禁止 overwrite/删除后重发。NU1403 lockfile hash mismatch 是供应链事故，不是日常 lockfile 漂移：保留两边 hash 与 artifact、确认哪些消费方解析到了哪份内容、发布新版本替代，范围查清后再统一 regenerate lockfile。

## 0.1.0-alpha.34

- **破坏性行为修复：AMQP outbox `Mandatory` 默认翻转为 false。** outbox 消息是 pub-sub 广播拓扑下的领域事件——消费方自持订阅（每个消费者启动时自声明 exchange/queue/binding），零订阅是正常态，与向无消费组的 Kafka topic 生产同理。先前默认 true 在本拓扑下唯一可能命中的场景就是那个正常态，代价是每个无绑定事件类型的徒劳重试死亡循环（缺失的绑定不会在重试预算内自愈）加死信积压——生产采纳实证中，死信积压正是源于事件尚无订阅者。迁移：跑标准广播拓扑的宿主删除自己的 `Mandatory = false` 覆盖，收益是噪声消灭——无订阅者的事件现在首发即达。真正跑直连路由语义的宿主（平台为每个发布的 routing key 契约性保证有绑定队列）现在必须显式设 `AmqpOutboxOptions.Mandatory = true`，否则不可路由事件将被静默丢弃而非失败重试——升级前审计你的拓扑。注意此裁决接受的失败不对称性：存在但绑错 routing key 的消费者现在静默失败而非响亮——经消费侧 lag/inbox 指标做运维缓解，这是标准 pub-sub 可观测姿态。
- **新增：主体吊销纪元——bearer 验证栈全链一等会话吊销。** `ISubjectRevocationEpochStore` 按派生主体键（与主体 deny 条目同一 `前缀 + 精确 claim 值` 键族）记录吊销时刻；普通 bearer 适配器与 dual 双 scheme 新增的 `CheckRevocationEpoch` 选项拒绝一切 `iat` 不晚于该纪元的 token，纪元后的 token——重新登录——放行。这是改密、账号禁用、全端登出背后的 security-stamp 语义，与主体 denylist 条目**不可互换**：deny 掉 `sub:42` 是永久禁令，连条目写入后新签发的 token 一并杀死——拿它做改密会把主体连新会话一起锁死。存储三形态：`AddPubSoftMemorySubjectRevocationEpochStore`（单实例、不持久）、`AddPubSoftRedisSubjectRevocationEpochStore`（多实例）、`AddPubSoftEfCoreSubjectRevocationEpochStore<TDbContext>`（无 Redis 的重启持久化）。纪元写入单调——回退写入是 no-op（后退会让已被杀死 token 复活）；并发前向写恒收敛到更晚纪元。**alpha.35 勘误：** alpha.34 的 EF 实现恰恰可能丢失这种并发较晚写入；在所有写方升级到 alpha.35 或更高版本前，不要依赖该保证。标记会过期：`expiresAt` 须不短于该主体最长 refresh 族寿命。迁移注意：(1) `CheckRevocationEpoch` 要求同 scheme 配置 `DenylistSubjectClaimType`——纪元复用该键族——未注册 store 时注册期 fail-closed；(2) 不签发 `iat` 的签发方所铸 token 在其主体存在纪元时一律被拒——它们无法证明自己在纪元之后——启用前先确认签发方；(3) EF 宿主采用 EF store 时须以宿主自有迁移添加 `PubSoftSubjectRevocationEpochs` 表；(4) 吊销 access token 只是流程的一半——每次写纪元必须配对同主体 `RefreshTokenFamilyService.RevokeSubjectAsync`，否则前纪元 refresh 链持续铸出纪元后 access token，纪元形同虚设。
- **行为性新增：铸造 token 现携带 RFC 7519 NumericDate 形状的 `iat`。** `JwtSigning.CreateAccessToken` 拥有签发时刻 claim 并以 JSON 数字签发在每张 token 上——纪元比较所依赖的输入。在 claims 字典中自带 `iat` 的调用方现在被 `ArgumentException` 拒绝——调用方可控的 `iat` 会改写吊销时序。读 claim 的消费方会多看到一个标准 claim；验证行为不受影响。
- **注册校验修订：仅启用 `CheckRevocationEpoch` 时 `DenylistSubjectClaimType` 不再是死配置。** 主体键族同时服务 denylist 与纪元检查；两个检查都未启用时设置该 claim 类型仍是注册失败，`DenylistCheckJti` 仍专属于 `CheckDenylist`。

- **机器 token 密钥的破坏性修复、验证侧纯 additive：对称密钥配置文本在 wire 两侧遵循同一编码契约。** `JwtSigning.ResolveSymmetricKeyBytes` 定义该契约：`base64:` 前缀将余下部分按 Base64 解码为密钥材料——全熵二进制密钥的无损形态；裸值即原始 UTF-8 密钥文本本身。机器 token 签发侧（`MachineTokenOptions.SigningKey` 及凭证级覆盖）此前将值独占解释为 Base64 编码材料，而 bearer 验证侧（`PubSoft.Authentication.Jwt.AspNetCore` 的 `Jwt:SecretKey`）消费原始 UTF-8 字节——同一逻辑密钥透传两侧因此产出任何验证方都不接受的 token，这是共享密钥多服务部署中反复出现的连贯性故障。迁移：验证侧 `Jwt:SecretKey` 值语义不变（裸值过去是、现在仍是原始 UTF-8 文本），无需动作；确属 Base64 编码密钥材料的机器 token `SigningKey` 值须加 `base64:` 前缀——或者直接换成验证侧本就在用的原始共享密钥，这是文本密钥的推荐终态。密钥长度校验（256–1024 位）现在在两个面上度量解析后的密钥字节。

- **新能力族：`PubSoft.ClientCapabilities`——机器面调用方的 fail-closed client 能力矩阵。** 凭证（调用方是谁）归签发方 client 注册表；能力（调用方能干什么）归目标域。机器 token 携带纯身份，授权不能再乘自声明 token claims——每个域对照自登记的 grant 评估调用方 clientCode：未登记 client 拒、停用 grant 拒、空动作名单全拒、未列名动作拒，可选命名维度收窄资源（商户名单/渠道/单号前缀等域自有词汇）同 fail-closed 语义。评估器默认缓存 grant 快照（含负结果）60 秒使执行面不逐请求打存储，写路径失效使停用 client 秒级生效。装配：`AddPubSoftEfCoreClientCapabilityStore<TDbContext>()`（EF provider；宿主迁移 `PubSoftClientCapabilityGrants` 表）+ `AddPubSoftClientCapabilities()` 评估，及 `AddPubSoftClientCapabilityEnforcement()` 配 `[RequireClientCapability("action")]`（MVC）或 `.RequireClientCapability("action")`（minimal API）HTTP 闸。手抄按 client scope 表与闸过滤器的宿主可迁用共享机制；注意执行面只携静态动作——富维度校验属服务层，因为维度值住在请求 DTO 与领域归属关系里，没有过滤器能通用提取。

- **新增：权限模块描述符导出与跨通道 attestation。** 权限面现在有可移植 wire 契约（format v1）与共享 canonical 内容 hash。`MapPubSoftPermissionModuleDescriptor(pattern, o => o.ServiceName = ...)` 暴露描述符文档的 `GET`，供控制面导入/策展管线消费；push 注册通道在 `PermissionModuleRegistrationContext.ContentHash` 携带同一 hash——控制面因此可以把 push attested 内容与策展导入对照，不匹配即漂移。迁移注意：端点在路由层匿名——经返回的约定 builder 挂授权（文档本身是侦察面）；`ServiceName` 映射期必填——描述符把溯源绑定到服务身份，不猜回退；发现的模块带空 clientCode 且未配置 `PermissionModuleDescriptorOptions.ServiceName` 时，push 注册降级为未 attest（`ContentHash = null`）并告警，绝不编造身份。`PermissionModuleDescriptorCanonicalizer` 是产销两侧共享的唯一 canonicalizer——下游永不重写 canonical 形态。
- **破坏性安全行为修复：Dual JWT 不再重映射入站 claim，主体呈现改为精确匹配配置而非逐 token 方言推断。** 两个 dual scheme 先前跑在 ASP.NET 默认入站映射下：`sub`/`nameid` 被改写为 .NET 长 name-identifier URI，`tid` 变长 tenant URI，`role`/`roles` 变长 role URI，`unique_name` 变长 name URI——而验证参数仍指向短名，于是 `IsInRole`/`[Authorize(Roles=...)]` 对标准 `role` token 静默永不命中。两个 scheme 现在保留精确线上名。迁移：按映射后长 URI 配置的 subject/tenant 访问器（例如对 `sub` 用 `ClaimTypes.NameIdentifier`、对 `tid` 用 Microsoft 长 tenant URI）必须重配为精确线上名（`sub`、`tid` 或签发方文档载明的 claim）。**角色授权可能从永不命中变为命中**：携带 `role` claim 的 token 此前从不激活 `IsInRole`，当 `role` 是配置类型时现在会——升级前审计 `[Authorize(Roles=...)]`/`User.IsInRole` 用法与签发方 claim 发放，尤其是本地 scheme 的机器 token，防止信息性 role claim 变成非预期授权输入。**加重——共享密钥自签遗产未清零的部署态里，此项审计的对象不是角色用法而是签发面**：任何持有共享密钥的主体都能自铸 token 自封 `role` 穿透全部角色授权判定（自我声明的权限类 claim 穿单个模块，`role` 穿整个授权体系），本变更把这类伪造从配置巧合下的潜伏态变为确定性生效态。缓解与机器凭证收敛同根：签发集中于单一权威、自签面清零、非对称密钥私钥单持。
- **行为契约：不推断方言别名。** `roles`、`unique_name` 与 .NET 长 URI 作为数据存活，但绝不视为已配置 claim 类型的别名；混用两族的 token 只用精确配置的 claim 决定 `Identity.Name`/`IsInRole`。dual 路径默认值因遗留连续性保持 `name`——注意 `name` 是展示 claim，永不能作为账号关联、审计归因或授权的稳定身份键。
- **新增：按 scheme 的 `NameClaimType`/`RoleClaimType` 配置。** `Jwt:` 与 `AuthServer:` 节各接受主体呈现用的精确线上 claim 类型（默认 `name`/`role`；空值注册即失败）。把应用角色发在 `roles` 下的签发方（Microsoft Entra 风格）设 `AuthServer:RoleClaimType = "roles"`；多值 claim——含 JSON 数组——每个元素都贡献一个角色值。
- **破坏性安全加固：本地 `Jwt:Issuer`/`Jwt:Audience` 缺失现在注册期即失败。** 这两个值先前默认为空且启动时从不校验，误配宿主"成功"启动后在运行时对每张本地 token 回无归因 401。注册现在立即抛错，与普通 bearer 适配器对齐。本地 scheme 正常工作的宿主本就已配置两个值、不受影响；升级后开始失败的宿主此前从未成功验证过 token。两值含控制字符同样被拒。
- **行为加固与新增：共享密钥 `kid` 钉扎（`Jwt:SymmetricKeyId`）。** 配置后，header 携带不同 `kid` 的 token 即使签名有效也被拒绝——对称部署推荐的轮换就绪姿态。留空保持遗留行为：header 被忽略（单共享密钥无选择歧义），`jwt-local-symmetric-key-id` 启动警告显式声明该姿态而非留隐式。与普通 bearer 适配器一致，不带 `kid` header 的 token 在两种姿态下仍解析到唯一密钥——钉扎约束的是声明的 key id，不把 header 变成 mandatory。经 `IClientSigningKeyProvider` 解析的按客户端密钥仍以 `cid` claim 为选择输入、`kid` header 保持信息性，但无 cid 回退共享密钥时应用同样的钉扎语义——钉扎是密钥的属性，不是解析模式的属性。
- **新增安全加固：按 scheme 吊销（`Jwt:CheckDenylist`/`AuthServer:CheckDenylist`）。** 按 scheme opt-in；启用后每张验签通过的 token 取哈希（SHA-256，永不存原文）逐请求对注册的 `ITokenDenylist` 校验——已吊销未过期的 token 不再放行到过期。未注册 `ITokenDenylist` 时注册期 fail-closed，运行时解析不到 denylist 同样 fail-closed。单实例部署可用 `AddPubSoftMemoryTokenDenylist`；多实例需要共享 Redis/EF store。每张 token 检查增加一次存储往返——这是吊销的刻意成本，也是该检查 opt-in 而非默认的原因。
- **新增：jti 与全主体拒绝的吊销键派生。** `CheckDenylist` 路径（普通 bearer 与 dual 双 scheme）获得 `DenylistCheckJti` 与 `DenylistSubjectClaimType`/`DenylistSubjectKeyPrefix`：原始 `jti` 值提供按签发次吊销；配置的主体 claim 提供全主体吊销——deny 一次 `sub:42`，呈现该主体的一切 token 失败，包括条目写入后才签发的 token，这是 token 哈希永不能表达的语义。两者默认关；token 哈希检查不变。手工 `OnTokenValidated` 包装器实现 jti/主体键拒绝的宿主可删除并迁用一等配置。
- **死 denylist 键配置的注册期校验。** `DenylistCheckJti`/`DenylistSubjectClaimType` 脱离同 scheme 的 `CheckDenylist` 单设时，所有 bearer 路径注册期即失败——派生只在 denylist 检查内运行，该组合此前是静默死配置。
- **新包：`PubSoft.Auditing.AspNetCore`——审计查询端点。** `AddPubSoftAuditQuery<TDbContext>()`（EF 包）注册读侧；`app.MapPubSoftAuditLogs<TDbContext>("/{domain}/audit-logs")` 映射严格解析的 list/detail 端点，返回约定 builder 供宿主挂授权。手抄审计 controller 的宿主可替换；注意 wire 与遗留信封不同：裸 JSON camelCase、无 `code=0` 包装、敏感载荷捕获（`detail`/body/变更 properties）除非启用 `ExposeSensitivePayloads` 否则缺席、跨租户读是静态按端点的 `IncludeAllTenants` 选项而非运行时分支。

- **新增：审计与 outbox EF 注册的 `IIdGenerator` 装配别名感知。** 注册具体 `SnowflakeIdGenerator` 的宿主（直接或经 `AddPubSoftIdGenerator`）不再需手工桥接行把同一实例别名为 `PubSoft.Core.IIdGenerator`——审计持久化与 outbox 注册自动复用具体注册。桥接是纯别名：永不创建、永不猜测 worker id；显式 `IIdGenerator` 注册恒优先（与注册顺序无关）；全无注册时解析失败给出指向 `AddPubSoftIdGenerator` 的装配指引而非裸服务解析错误。迁移：既有正确装配不受影响；手工桥接行可删可留——语义相同。

- **新增：配置驱动的 token 凭证注册。** `AddPubSoftTokens(configuration)` 一行式绑定凭证与 handler 默认值（`{节}:Credentials:{键}` 条目加 `{节}:Handler`），替代宿主在组装根之间手抄的 credential 构造字面量。装配期 fail-closed 校验在注册时——而非首个请求时——拒绝零凭证节、指向不存在凭证的默认键、不可解析的显式配置值。刻意无回退语义：端点拒绝或不可达即取币失败，自签迁移姿态仍是宿主组装根的显式选择——库永不静默替换信任模型。

## 0.1.0-alpha.33

- **破坏性（编译期，机械迁移）：注册与管道扩展移出 `PubSoft.*`，迁入消费者隐式命名空间。** `IServiceCollection`/`IMvcBuilder`/`IHttpClientBuilder`/`IHealthChecksBuilder`/`AuthenticationBuilder` 上的扩展现在住在 `Microsoft.Extensions.DependencyInjection`；`IApplicationBuilder`/`WebApplication`/`IEndpointRouteBuilder` 上的扩展住在 `Microsoft.AspNetCore.Builder`——这两个命名空间在每个 web 项目都被隐式导入，组装根从此需要零条 PubSoft using。**迁移方向是删除而不是添加**：把 `Program.cs` 与映射/端点文件中只为解析扩展而存在的 `using PubSoft.*;` 删掉，不要新增 using。类型级 using（options 类型、载荷、实体类型）保持包命名空间不变、仍然必需。逐类型移动全账以 CP0001 诊断抑制形式记录在各项目的 `CompatibilitySuppressions.xml` 中——它同时是二进制中间层权威的迁移清单。
- **破坏性（编译期）：OAuth provider 面完成向包名命名空间的迁移。** alpha.32 波只移动了注册扩展、刻意把实现类型留在遗留虚拟命名空间 `PubSoft.OAuth`；本波完成收尾——全部公开类型（各平台 provider、`IOAuthProvider`/`IOAuthProviderRegistry` 契约、渠道配置与结果类型）现在住在包名命名空间 `PubSoft.Authentication.OAuthProviders`。迁移：把 `using PubSoft.OAuth;` 替换为 `using PubSoft.Authentication.OAuthProviders;`。逐类型移动在该包抑制台账中以 CP0001 诊断抑制形式入账。
- **破坏性（编译期）：注册依赖声明特性拍平进包名命名空间。** `RequiresServicesAttribute`/`RegistersServicesAttribute` 从虚拟命名空间 `PubSoft.Registration` 迁入 `PubSoft.Core`。为启动诊断标注注册扩展的宿主更新这一条 using 即可。
- **破坏性（编译期）：二进制完整性探针入口迁入隐式 DI 命名空间。** `ProbeBinaryIntegrity` 现在组装根零 PubSoft using 即可解析（遵循 BCL 对 `IServiceProvider` 扩展的先例）；若 `using PubSoft.AspNetCore;` 仅为探针而存在请删除。
- **破坏性（编译期）：EF 审计持久化迁家至新包 `PubSoft.Auditing.EntityFrameworkCore`。** `AddPubSoftEfCoreAuditPersistence`、`AddPubSoftAuditChangeCapture`、`ConfigurePubSoftAuditPersistence` ModelBuilder 扩展、`AuditChangeCaptureHook` 及审计持久化实体族移出 `PubSoft.EntityFrameworkCore`。迁移：添加 `PubSoft.Auditing.EntityFrameworkCore` 包引用；实体/类型 using 改为 `PubSoft.Auditing.EntityFrameworkCore`，注册调用零 using 即可解析。`PubSoft.Auditing` 的能力契约面不变。
- **破坏性（编译期）：EF 权限、行级数据范围与令牌存储迁家至新包 `PubSoft.Security.EntityFrameworkCore`。** `EfCorePermissionGrantManager`、`EfCorePermissionGrantProvider`、`EfCoreRoleDataScopeProvider`、`EfCoreRefreshTokenFamilyStore`、`EfCoreTokenDenylist` 及 `ConfigurePubSoftPermissionGrants`/`ConfigurePubSoftRoleDataScopes` ModelBuilder 扩展移出 `PubSoft.EntityFrameworkCore`。迁移：添加 `PubSoft.Security.EntityFrameworkCore` 包引用；类型 using 改为 `PubSoft.Security.EntityFrameworkCore`。Redis 部署形态（`PubSoft.Security.Redis`）不受影响。
- **破坏性（编译期）：EF Core outbox 持久化完成向提供器包 `PubSoft.Messaging.Outbox.EntityFrameworkCore` 的分拆。** 经 EF Core 持久化 outbox 的宿主添加该提供器包引用；能力包 `PubSoft.Messaging.Outbox` 不再携带任何 EF 依赖。自定义存储实现者唯一的变化是不再传递继承 EF Core——这正是分拆的目的。
- **破坏性（编译期）：`PubSoft.EntityFrameworkCore` 瘦身至原语。** 保留的是提供器中性机制：数据库迁移服务、查询诊断、EF 健康检查、分页/查询扩展与仓储基类。它们留在原包——无需改引用——但注册扩展迁入隐式 DI 命名空间，若 `using PubSoft.EntityFrameworkCore;` 只为解析扩展而存在请删除。
- **行为安全修复：refresh-token 族存储过期语义闭合。** 过期记录保存时即被拒绝；消费过期令牌报告 `AlreadyConsumed`——永不再是独立结果（那是枚举预言机），也永不再是 `Consumed`；以已过期限撤销现在是返回零的 no-op，不再腐蚀主体索引。Redis 实现本就从 key 过期推导了大部分语义；契约现在显式声明并约束每个提供器。合法调用方无可感变化——受影响的只有本就非法的输入。
- **行为修复：全出站路径取消归因纠正。** 期限超时现在通过共享 core 层 `DeadlineScope` 与调用方取消可区分：韧性管道不再让熔断器对真实下游故障失明，`SchedulerEngine` 不再把超时作业误记为流浪 408，AMQP/MQTT 发布超时不再以与停机取消无差别的裸 `OperationCanceledException` 浮现——outbox 重试策略现在能区分 broker 健康证据与宿主停机。`CancelAfter` 对超过约 49.7 天计时器上限的配置值改为钳制，不再抛 `ArgumentOutOfRangeException`。
- **新增：outbox 自定义存储缝闭合。** `IOutboxStore` 租约获取与死信标记现在是公开面，自定义存储可驱动完整租约生命周期——零 EF 在场的纯抽象自定义存储跑 `OutboxProcessor` 是受支持形态。
- **新增：Redis cache/lock/nonce/denylist/refresh-store 族的 DI 解析重载。** 从服务提供器解析依赖的注册重载，简化了与其他 options 绑定服务并排接线时的组装根。
- **新增：类型级 API 稳定性分层元数据。** `ApiLevelAttribute` 与 `ApiStability` 引入 `Stable`/`Preview`/`Experimental` 分类模型，作为消费者可在已标注面上直接审计的可见元数据。框架通过内部分析器对自身执行分层代数（PUBSOFT067：`Stable` 类型不得暴露更低稳定性的类型）；采纳按叶子优先渐进推进，尚未标注的类型应按 unrated 而非 stable 对待。升级审计从此分层：`Stable` 面只经文档化波次（如本波）移动，`Experimental` 面可能在波间变形且不入账本。
- **信息性：capability/integration 层级带秩序现在由架构门执法。** 能力契约（`PubSoft.{Area}`）永不引用集成提供器（`PubSoft.{Area}.{Tech}`），因此实现自定义存储——outbox、缓存、权限、调度——永远不会把 EF Core、Redis 或消息 broker 客户端拖进消费者的依赖图。两条过渡豁免在 `BandPlacementTests` 中连同移除波次登记在案（`PubSoft.Notifications` 内的 webhook 通道；`PubSoft.Authorization` 内的 MVC 权限发现）——它们是框架内部债，非消费者面风险。
- **信息性：存储契约在框架内部已可执行化。** cache/lock/scheduler/security 存储 conformance suites 把每个内建提供器约束在同一能力的一份机械契约上——Redis、EF Core 与内存实现之间的行为漂移现在由 CI 而非消费者事故捕获。这些套件目前是框架内部测试资产、尚非对外发布的可消费品；它们同时是实现自定义存储者的权威行为参考。

- **行为安全收紧：原始转发头不再影响客户端 IP 分区。** `IpNormalizer.GetRemoteIp` 现在只读取 canonical `Connection.RemoteIpAddress`；必须在限流、审计或任何其他 IP 消费方之前配置 trusted-proxy forwarded-header 处理。若宿主此前依赖该 helper 在无 middleware 的情况下解释原始 `X-Forwarded-For`/`X-Real-IP`，那本身就是可伪造输入——请迁移到显式可信代理处理。
- **行为安全收紧：generic OAuth 成功必须带非空 provider 身份。** provider 返回 access token 但没有 `OpenId` 时，code exchange 与 user-info 现在失败。非 2xx 的 provider JSON 响应在 GET/POST/send 路径一致抛 `InvalidDataException`，不再被解析成空成功。使用非标准身份字段的 provider 必须显式重写映射；静默接受空身份不再可能。
- **行为加固：Scheduled HTTP 阻断 well-known NAT64。** `64:ff9b::/96` 内的 job 目标现在会被非公网出站检查拒绝。确需测试/探测 NAT64 转换的环境，必须在宿主出站管控下显式做出 `BlockPrivateNetworks = false` 决策。
- **行为安全收紧：非 domain 异常 message 不再是客户端契约。** `GlobalExceptionHandler` 仍返回有意面向用户的 `DomainException.Message` 并保留映射状态码，但 `ArgumentException`/`InvalidOperationException`/`KeyNotFoundException`/custom-mapped 异常现在输出通用类别文本（`invalid request`、`not found`、`unauthorized` 或配置的默认 server message）。custom mapping 现在只控制状态码。畸形 Edge envelope 返回稳定通用的 `malformed request envelope`，不再带解析器细节。此前按框架异常文本分支的客户端必须迁到 HTTP 状态码加 `DomainException.Code`/subCode 词表。
- **行为安全收紧：client assertion 自定义 claim 不再是 machine-principal 属性。** 内置 `private_key_jwt` verifier 只把 assertion 当作客户端认证证明，忽略附加的自我断言 claim。注册表权威的元数据或授权属性必须来自宿主 credential registry/verifier，而不是调用方 assertion。`JwtSigning.ValidateAccessToken` 同时强制 scalar-claim profile：重复 JSON object member 或多值 claim type 直接拒绝，不再静默保留第一个值。此前用 assertion claim 传输元数据的宿主必须迁到服务端权威来源。
- **行为安全收紧：Edge MD5 必须显式按客户端 pin。** 客户端未通过 `IEdgeSchemePolicy` 显式 pin 到 `EdgeAuthScheme.Md5`（包括注册表条目 `Scheme = "md5"`）时，网关现在拒绝 `scheme=md5`。未 pin 客户端应按场景使用 HMAC/session/none；遗留 MD5 互通只保留为刻意的注册表/策略决策。
- **行为加固与 API 新增：远程凭据负结果有独立缓存 TTL。** `CacheMinutes` 现在缓存正验证结果。启用后，负结果缓存时长取正结果 TTL 与 `NegativeCacheSeconds`（0–3600，默认 60）的较小值；置 0 禁用负结果缓存。确需旧版完整 TTL 负缓存的宿主可显式把负缓存上限设为至少 `CacheMinutes * 60`，但推荐使用更短默认值以降低故障放大。
- **治理收紧：PUBSOFT002 不能行内抑制。** `pubsoft:exempt PUBSOFT002` 不再生效。请移除或中性化 forbidden identifier；只有确实需要真实形态的测试 fixture 才使用文档化的 `PUBSOFT_FORBIDDEN_PATTERNS_EXCLUDING_TESTS`。

## 0.1.0-alpha.32

- **破坏性（编译期）：注册与管道扩展入口统一扁平化到包名命名空间。** DI 注册与管道扩展此前散居包根与子命名空间的混合形态（约 15% 不规则），迫使每个消费方逐包记忆例外。现在它们统一居住在精确的包名命名空间——例如 OAuth provider 注册从 `PubSoft.OAuth` 迁入 `PubSoft.Authentication.OAuthProviders`，ASP.NET 注册辅助直接落在 `PubSoft.AspNetCore`。实现类型保持内部组织不变，仅扩展入口迁移。迁移是机械动作：build 报告找不到扩展方法处，把引入 using 替换为所消费包的包名命名空间。逐类型移动全部记录在对应项目的 `CompatibilitySuppressions.xml` 中——它同时是二进制中间层的权威破坏移动清单。
- **行为修复：逐异常状态码与机器可读错误码现在能穿透异常管道。** `DomainException` 新增可选 `Code` 属性，两条异常映射路径都同时 honor 它与逐异常 `StatusCode`。此前 `GlobalExceptionHandler` 静默丢弃异常级状态码，把所有域错误压平成单一形态——为压平形态实现过变通方案的消费方应重新评估；客户端现在可以按稳定的 `Code` 词表分支，不再解析消息文本。
- **建议采用（纯新增）：`DevSurfaceGuard` 启动探针。** 绕开 `MapDevelopmentOnly*` 辅助手写 `/dev/*` 端点在生产环境结构性可达——静默脚手架泄漏事故类。在全部端点映射之后、`app.Run()` 之前接线 `DevSurfaceGuard.Enforce(app, app.Environment, builder.Configuration)`：非 Development 环境下 dev 面内任何端点使宿主启动即炸，除非经 `PubSoft:DevEndpoints:Enabled` 显式 opt-in；Development 下自报家门（信息级日志）；opt-in 环境发出 verify-intent 警告，使遗忘的 opt-in 不会伪装成决策。发布前 grep 宿主 `/dev/` 端点——凡未设防即是发现项。

## 0.1.0-alpha.31

- **破坏性行为：权限模块 auto-registration 现在 fail-closed。** 调用 `AddPermissionModuleAutoRegistration()` 的宿主此前得到的是针对第一个已注册 sink 的 log-and-continue 登记。现在未注册 sink 或登记失败会终止启动，且按 DI 注册顺序调用全部已注册 sink。嵌入 identity 拓扑中，client 建档 hosted service 必须先于 auto-registration 注册（hosted service 按 DI 注册顺序启动，`HostOptions.ServicesStartConcurrently` 会消除该保证），或让 sink 在 `RegisterAsync` 内部自行确保 client 行。请求路径 enforcement 不读登记面的独立宿主（claims-carried token）可以显式 opt-in `FailureMode = Warn`——但必须配套监控与重启/重试/补偿闭环，因为 registrar 只在启动时运行一次。
- **sink 实现方：client 范围批次在实现 context 重载前 fail-closed。** 旧式模块列表重载会经默认适配器继续收到空 client 批次，既有 sink 保持二进制兼容。启用 client 范围发现前必须重写 `RegisterAsync(PermissionModuleRegistrationContext, …)`；否则 client 范围批次会抛异常，而不是被持久化进错误的命名空间。
- **行为变化：发现的 `AvailableFlags` 现在包含 requirement 位。** 仅经 `RequirePermission` 使用引用的 flag 会并入发现的模块键空间，不再从管理面上缺席。

- **schema 迁移对每个既有审计持久化消费方都是强制动作——与是否启用捕获无关。** `AuditLogRecord` 新增可空 `RequestBody`/`ResponseBody` `text` 列，而 EF 的 `INSERT` 语句无论捕获是否启用都会携带全部已映射列。对未迁移的 schema 部署升级不会破坏业务请求，但每条审计 INSERT 都会失败、审计行停止累积——唯一信号是每次请求一条 `Audit finalization failed` 警告。新增可空列与旧二进制向后兼容，安全顺序是：先执行宿主侧迁移，再部署升级包。捕获本身仍是 opt-in（`CaptureRequestBody`/`CaptureResponseBody` 默认关闭）：迁移只是加列，不会写入任何新数据。
- **行为变化：无证据成功请求保持抑制，除非端点显式 opt-in。** 新的 `[AuditRowRequired]`/`RequireAuditRow()` 元数据面向证据不在 EF tracker 中的 RPC 风格操作；未声明的端点行为不变。

- **行为变化：docs catalog 默认嵌入有界 CLR 类型 schema。** `schema`/`responseSchema` 载荷暴露 CLR 类型/属性/枚举名并带显式截断标记。非 Development 暴露应按此敏感度评审，或设 `IncludeTypeSchemas = false`；宿主自定义过滤器的 auth 标签诚实保持 `unknown`，除非经 `ApiDocsOptions.AuthDetector` 映射。
- **破坏性行为：Edge OpenAPI 默认路径带命名空间。** 新宿主默认在 `/edge/openapi.json` 暴露文档、在 `/edge/docs` 暴露 Swagger UI，不再是 `/openapi.json` 与 `/docs`，以避免与 `PubSoft.AspNetCore.Docs` 及宿主自有 OpenAPI 面冲突。显式配置 `Edge:OpenApi:DocumentPath`/`UiPath` 的宿主不受影响；依赖旧默认值的反代规则与客户端文档书签需要更新。
- **行为变化：Edge OpenAPI schema 改为诚实契约而非兼容猜测。** body 内凭证通过 `x-edge-auth` 描述，不再伪装成非法的 `apiKey in: body` security scheme；params `required` 现在只表示 serializer 层面的 wire 必现；输出 nullable 元数据；schema id 抗冲突；example 确定性化。抓取该文档的消费方应迁移到 `x-edge-methods`/`x-edge-auth`，不要依赖标准 security-scheme 推断。
- **行为变化：`apigen.mjs` 严格限定 wire 参数。** 框架注入的 `Special`/`Services` 参数不再作为生成 client 的 query 输入出现。生成器只支持 `Query`/`Body`/`Path`；catalog 携带 `Header`、`Form`、`FormFile`、`Custom` 或语义含混的 `ModelBinding` 参数时会点名端点并失败，不再输出 wire 形状错误的 client。`{id:long}` 这类 ASP.NET route constraint 会从生成 client 的 wire path 中规范化移除；path 参数按 catalog 元数据推断类型并做 URL 编码。TypeScript 对象型 query 输入会递归序列化为 ASP.NET model-binding 键，而不是单个标量对象值。真实契约确为 query/body/path 的参数应显式标注；确需其他 binding 机制的端点仍需手写或扩展 client。`apihandoff.mjs` 同样从传输事实中省略非 wire 参数，同时保留真实 binding-source 标签。

- **行为收紧：直接传入的 RSA bearer key 必须能导出有效公钥半部。** 此前直接传给 bearer 校验的 `RsaSecurityKey` 候选只要私钥导出抛异常即被接纳——视为纯公钥材料的证明。现在必须显式导出有效公钥半部；两半都不可导出的 provider key 会被拒绝，不再凭歧义证据放行。标准 JWKS/证书链校验不受影响；若你直接传 provider key，升级前先确认其公钥半部可导出。
- **行为变化：结构化日志 context 中凭据形态 key 的值在所有 sink 渲染为 `***`。** 脱敏按规范化 key 生效（`password`、`secret`、`token`、API/sign/session key、`authorization`/`cookie`、验证码、ticket 及相关后缀）。读取这些 context 值的 dashboard、告警或 dev 工具不再取到原值；自由文本 message 不受影响。
- **建议采纳：固定窗口 Edge 会话与新增安全指标。** session 生命周期必须受固定后端 token 生命周期约束的宿主，现在可以用一等公民注册（`AddEdgeInMemoryFixedWindowSession`/`AddEdgeFixedWindowSession<TStore>` 或 `SlidingRenewalEnabled = false`）替代私有 store 改造——滑动续期仍是默认，仅升级不改变任何行为。三个新指标值得接入告警：`pubsoft.security.redis.refresh_token.save_retry_exhausted`、`pubsoft.security.redis.refresh_token.subject_index_recovered_families` 与 `pubsoft.authentication.jwt.jwks.fetch_failures`。

## 0.1.0-alpha.30

- **破坏性：重复软删除已删除行现在抛异常。** 依赖幂等重复删除的流程此前拿到的是假成功 no-op；现在响亮失败。确需重复删除时先检查删除状态或显式捕获——不要 blanket 吞掉，抛异常正是守卫在工作。
- **行为破坏性：无参 `UsePubSoftAudit()` 继承已配置选项。** 无参显式挂载的宿主此前无论 `AddPubSoftAudit` 如何配置都跑在全默认捕获标志上。升级后捕获行为变化 = 你的显式挂载一直就是静默错配的——传入你真正意图的选项。
- **行为性：启动验证现在可能让此前静默坏掉的宿主无法启动。** 审计持久化验证器拒绝未映射的审计实体与无法接收的 `ISaveChangesHook` 注册；规范权限注册在启动期校验 accessor/租户/授予链。升级后启动失败的宿主此前就是错配的——只是它从未告诉你。每条失败消息都点名缺失的确切注册。
- **编译期：内嵌分析器产生新警告（PUBSOFT063-066）。** 执法随 nupkg 分发，仅升级即可在消费方编译中显形警告：DbContext 拦截纪律、审计映射覆盖、权限模块键。全部为 Warning 级别、全部描述真实的潜伏错配——优先修复而非抑制；确有正当抑制理由时走标准 `#pragma`/`SuppressMessage` 路径，让决定在 review 中可见。
- **JWT 启动诊断对缺少 `KeyId` 的对称密钥发出警告。** 半配置 kid 钉扎此前制造签名有效却 401 的难查迷局。显式设置 `KeyId` 或明确确认该警告——静默无视等于重建陷阱。
- **建议采纳的增量项：`UsePubSoftMemberScope` 与 `MapDevelopmentOnly*`。** 宿主若手写 member 作用域中间件请替换——框架中间件消灭写入归属与读取过滤之间的 claim 源漂移。若在 minimal API 上映射 dev-token 或诊断端点，迁到 `MapDevelopmentOnlyGet`/`MapDevelopmentOnlyPost` 之后，生产部署即结构性无法暴露它们。发布前 grep 一遍宿主中的 `/dev/` 端点——无门控即发现项。
- **依赖下限：Microsoft extensions 组为 10.0.16。** 中央钉版的消费方请跟进；无需代码变更。

## 0.1.0-alpha.29

- **破坏性：细粒度 `EdgeErrorCodes` 别名常量全部删除。** 二十二个别名坍缩在粗类线上值上（`NonceReused`/`SessionKeyExpired`/`SignatureInvalid` 不可区分地同为 `"10401"`），按它们分支从未有效。线上报文零变化——顶层 `code` 值不变，`subCode` 为纯增量。迁移：类别用粗类常量（`BadRequest`/`Unauthorized` 等），编程分支改用新的稳定 `EdgeSubCodes` 词表（`edge.session-invalid`、`edge.nonce-reused` 等），客户端经 `EdgeRpcException.SubCode` 获取。逐条处置表见 Edge README。
- **破坏性（仅直接构造）：`EdgeRpcException` 构造器变更**（已注记 CP0002）。仅 catch 的消费方不受影响；直接构造改用携带 `subCode`/`subMessage` 的扩展可选参数形式。
- **行为变化：Edge 限流反分区化。** per-IP 聚合上限罩在 per-client 分区之上——单 IP 轮换多 clientId 不再放大配额，超容量身份基数坍缩进共享 overflow 桶。共享出口/NAT 后的合法宿主应核对 `PerIpPermitLimit`/`PerIpFailurePermitLimit` 与分区容量选项是否匹配真实客户端基数。
- **行为变化：Edge envelope 解析前大小受限。** `EdgeGatewayOptions.MaxEnvelopeBytes` 默认 1 MiB；超限请求返回 `10413`/`edge.payload-too-large`。确有更大信封场景请显式调高。
- **安全行为：远端 Edge 签名密钥与 JWKS 拉取有界。** `RefreshOnMissTimeout` 约束真实 fetch；初始注册表故障经 `IEdgeSignKeyPoolStatus` 报告 `Degraded`——尚未接入 readiness 的宿主建议接入。JWKS 拉取单飞 + 失败负缓存，身份提供方故障时的降级形态变化：过期条目按既有生命周期规则服务，而非每请求同步等待。
- **行为变化：nonce 存在性校验先于签名验证。** 签名方案缺失 nonce 的请求现在报告 `edge.missing-nonce`，不再报告规范化不匹配产生的误导性 `edge.invalid-signature`。顶层 code 均为 `10401` 不变。
- **安全契约：`AesEncryptor` 输入必须是高熵密钥材料。** 这本来就是设计契约，现在显式文档化——单轮 SHA-256 长度归一不是口令 KDF。若你传入人工/可记忆字符串，请迁往 `GenerateSecretKey()` 级密钥并存入密钥管理；新设计用 `AesGcmEncryptor`。既有密文可正常解密，派生逻辑未变。
- **依赖下限：传递依赖 `Microsoft.Bcl.Cryptography` 钉版 10.0.16**（CVE-2026-128145）并提升进受影响 nuspec，消费方自动还原到已修复版本。无需动作；自有中央钉版的消费方请保持该下限。

## 0.1.0-alpha.28

- **破坏性：JWT issuer/key API 从 RSA 形状改为 crypto-agile。** issuer ring 项现在使用 `IJwtPublicSigningKeyMaterial`；`JwtSigning` 签发/验证/JWKS 导出重载与 `ClientAssertion.Sign` 使用算法中立接口；`ClientAssertionPublicKey` 从 `RSAParameters` record 改为不可变 public-JWK 快照。使用文档化 DI/高层流程的消费方通常只需重编译；直接构造 RSA 形状对象的消费方须迁移到接口。相关 compatibility suppressions 是 alpha 期有意 API 破坏。
- **行为变化：bearer/Dual 非对称算法默认仍是 RS256-only。** ML-DSA-44/65/87 必须显式加入 `AllowedAsymmetricAlgorithms`/`AllowedAlgorithms`。key 按精确 `kid` + `alg` 解析；跨算法复用、JWK 私钥/对称密钥材料、未定义 JWK 扩展成员、畸形 AKP key 与隐式 fallback 全部 fail-closed。
- **破坏性行为：Dual AuthServer 默认强制 audience 校验。** 必须精确配置 `AuthServer:Audience`；此前省略该值的注册现在会失败，而不是继续接受 issuer 为其他 API 签发的 token。唯一兼容逃生门是显式且危险的 `AuthServer:AllowUnvalidatedAudience = true`。
- **安全行为：远端 AuthServer JWKS 拉取已加上限并加固。** 响应上限 256 KiB 与 64 把唯一 key，重复 key id fail-closed，调用方取消正常传播，拒绝 user info/fragment，抓取失败日志脱敏 query/user-info/fragment。
- **行为变化：issuer ring 的 `ActiveKeyId` 使用序数精确匹配。** 直接构造 key-ring 字典时，非 ordinal comparer 不再可能让 active key 静默解析为 null，或匹配到拼写不同的 key id。
- **新增：具备平台能力的运行时可使用 ML-DSA 签发、验证与 AKP JWKS。** Linux 需要 OpenSSL 3.5+；不得仅凭 target framework 推断支持。启用前按 [JWT 抗量子迁移](jwt-pqc-migration.zh-CN.md) 执行分阶段 rollout、token 尺寸验证与退役顺序。
- **行为/兼容性：远程 OIDC JWKS 仍接受省略可选 `alg` metadata 的 RSA key。** 消费端沿用旧行为根据 RSA key 类型推导 RS256；新发布端仍应显式输出 `alg`。静态 JWKS 保持严格。
- **新增：** bearer startup diagnostics 现在以 `jwt-asymmetric-algorithms`/`jwt-mldsa-platform` 条目暴露精确非对称白名单，并在启用 ML-DSA 时暴露运行时 `MLDsa.IsSupported` 探测结果。Dual AuthServer 注册会暴露对应的 `jwt-authserver-*` 条目；托管 `MapPubSoftJwks()` 会在映射时输出公钥数量与已发布算法日志。
- **依赖兼容性：StackExchange.Redis 升级为 3.5.0。** PubSoft 自身未实现这些 Redis interface，也未使用发生行为变化的 Sentinel/pub-sub/transaction 路径，Redis 集成套件已通过。消费方若有自定义 `IConnectionMultiplexer`/`IDatabase*`/`IServer` decorator 或手写 fake，必须补新增接口成员；C# 12 及更早版本中 `HashSlot("key")` 还可能变为二义调用。升级消费方测试替身前请阅读上游 3.5.0 upgrade notes。

## 0.1.0-alpha.27

- **破坏性：JWT 对称密钥现为 Base64 编码密钥材料。** `JwtSigning.ImportSymmetricKey(keyId, string)` 现在解码 Base64 并按解码后字节度量强度；此前按原始 UTF8 文本消费，256 位下限实际度量的是字符数而非熵。遗留文本密钥须重编码（`Convert.ToBase64String(Encoding.UTF8.GetBytes(text))`）——注意这会改变有效密钥字节，已签发 token 将不再验通，升级时应计划密钥轮换。
- **破坏性：支付宝响应签名验签强制化。** 缺 `PlatformPublicKeyPem`（`NO_PLATFORM_KEY`）或响应缺 `sign` 字段（`SIGN_MISSING`）现在抛错，不再静默跳过验签。升级前配置平台公钥；从未配置的渠道本就来路不明——现在只是响亮失败。
- **破坏性：MQTT 固定协议 5.0 且在构造期校验 options。** 仅限 MQTT 3.1.1 的 broker 将拒绝连接（不固定版本时 persistent-session 选项本就静默无效）。非法 `BrokerUri` scheme 与负重连延迟现在立即抛错。
- **破坏性（仅直接构造）：两个构造函数变更，均以 CP0002 抑制登记。** `JwksKeyProvider` 改收 `IHttpClientFactory`；`OutboxAuditSnapshotSink<TDbContext>` 改由 `DbContextOptions<TDbContext>` + `IServiceProvider` 构造。DI 注册路径（`AddPubSoftDualJwtAuthentication`、`AddPubSoftAuditOutbox`）不受影响。
- **行为变化：AMQP 连接恢复委托给客户端自动恢复。** 连接断开期间 publish 快速失败（outbox 负责重试），不再手写重连与客户端恢复循环竞争；subscriber 消费者含拓扑原地自愈。无需操作——但注意 `ReconnectDelay` 现在只管辖初次建立与独立 channel 重建，不再覆盖常规断连。
- **行为变化：RateLimiter 是真正的滑动窗口。** 固定窗口边界双倍突发不再存在；窗口边界的准入量可能少于旧实现，429 `Retry-After` 从保守值变为精确值。按边界突发校准过的配额需要重新评估。
- **行为变化：显式中间件挂载现在优先于自动挂载。** 同时 `Add*` 与 `Use*` 审计/request-save-changes 中间件时，`Use*` 处的顺序与 options 真正生效（此前自动挂载实例以 Add 时 options 先执行）。无意依赖了旧反转顺序的宿主应复查管线。
- **新增：** `AddPubSoftAudit`/`AddPubSoftRequestSaveChanges` 经 `IStartupFilter` 自动挂载中间件；`Use*` 缺服务注册时启动期告警；PUBSOFT039 编译期分析对缺失的 Add/Use 配对报警。

## alpha.23 -> alpha.26 正确性强化波次

- **破坏性：未配置机器凭证 key 被拒绝。** 依赖未知 key 空 claims token 的宿主须设 `MachineTokenOptions.AllowUnconfiguredCredentials = true`——更建议正确配置 key。
- **破坏性：钉钉非 2xx 响应现在判定失败。** 在 staging 验证 webhook 可用性；此前经故障代理误报成功的投递现在将暴露为失败并重试。
- **破坏性：畸形 `expires_in` 判定获取失败。** 返回非正值或字符串型过期字段的 token 端点在实践中本已异常——现在可见失败而非被缓存。

- **破坏性：携带凭证的客户端不再跟随重定向。** 若 webhook 或 OAuth 端点合法使用重定向，须配置其最终 URL——重定向不再自动跟随（这正是防止凭证被重放到攻击者源的机制）。
- **破坏性：Redis 锁键不得含 `{` 或 `}`。** 使用含花括号 key 的宿主必须改名；此类 key 从来就没有正确的 Cluster 同槽行为。
- **行为变化：容量边界现在强制执行。** 内存状态存储、调度器 overlap 守卫、熔断器主机追踪与缓存内部结构均设上限——确切容量与降级模式见变更日志；依赖无界增长的工作负载现在将显式失败或降级。

- **破坏性：Edge 签名请求强制单次 nonce。** Hmac/Md5 请求必须携带 `nonce`；签名时间窗内重放将被拒绝。宿主须注册 `INonceStore`（单节点可用 `MemoryNonceStore`，多节点网关须用分布式实现）——未注册存储时签名验证 fail-closed。近期 SDK 版本的 Edge 客户端已携带 nonce；使用旧版自定义客户端时须确认该字段存在。
- **破坏性：成员作用域写入在未绑定成员时 fail-closed。** 此前依赖在成员作用域激活时写入 `MemberId = null` 行的流程，须改为绑定成员上下文或显式在成员作用域外操作。
- **破坏性：`EfCoreAuditSnapshotSink` 构造函数变更。** 直接构造非常规用法（经 `AddPubSoftEfCoreAuditPersistence` 的 DI 注册不受影响）；更重要的是行为变化——审计写入不再提交外部跟踪变更，意外依赖该副作用的流程须自行保存其工作单元。

- **破坏性：outbox 事件契约键现为必填。** `IOutboxPublisher.PublishAsync` 必须显式传 `eventType`——CLR 全名回退已移除。按 CLR 类型名匹配 inbox 路由的消费者须迁移到稳定键（审计快照用 `pubsoft.auditing.snapshot.v1`），或升级前排空 outbox。
- **破坏性（行为）：MQTT inbox 确认改为手动。** `MqttInboxSubscriber` 关闭 MQTTnet 自动确认，仅在 inbox 登记加 handler 完成后确认。handler 失败现在触发 broker 重投而非静默丢失——依赖原先失败即丢弃行为的消费者必须能处理重投（inbox 去重使其安全）。
- **Edge 信封 wire 格式钉死。** `EdgeAuthScheme` 成员无论序列化命名策略如何均序列化为 `hmac`/`session`/`none`/`md5`；新的源生成信封路径与反射路径字节一致。大小写不敏感解析的消费者不受影响。
- **Logging sink 失败行为变更。** 连续批次抛异常的 sink 现在按倍增退避隔离，不再每批重试；被跳过批次直接丢弃。依赖每批重试的宿主应监控 `GetSinkStates()`。
- Redis refresh-token family 消费修复 Redis Cluster 语义：缺失的 token 记录不再能被 consume race 重建。
- HTTP 弹性：429/408 重试仍为显式 opt-in；合法 `Retry-After` 作为下限在总超时预算内生效；滚动失败率熔断为 opt-in。
- AMQP/MQTT 重连延迟默认带 ±20% 有界抖动（`ReconnectJitterRatio`，设 0 恢复固定节拍）。

## post-alpha.16 加固（外部审计波次）

- **作用域删除收紧（R1）。** 租户/成员作用域下，删除 `TenantId`/`MemberId` 为空的实体现在与其他越权写一样抛错——此前空作用域 ID 绕过删除保护，作用域调用方可触及宿主共享记录。
- **审计查询 fail-closed（R2）。** `AuditLogQueryService.GetListAsync` 不再把缺失的租户上下文当作平台管理员：跨租户读取须显式传 `includeAllTenants: true`（新增可选参数——签名兼容、语义变更）。
- **加密迁移加固（R5/R6）。** `MigrateAsync` 返回 `EncryptionMigrationReport`（原 `Task<int>`）；无法解密的值跳过计数，不再静默当明文覆盖——`treatUndecryptableAsPlaintext` 保留为危险 opt-in；更新按原值 compare-and-swap，并发写入者被跳过。
- **诊断不再炸启动（R7）。** `EncryptionStartupDiagnostics` 把所有探针失败转为 Error 条目；`StartupDiagnosticsHostedService` 隔离提供者异常为逐条 Error 项。
- `StartupDiagnosticsCollector.ToJson()` 改用 System.Text.Json（R3）——detail 中的控制字符不再破坏 JSON 解析。

## alpha.15 -> alpha.16

- **破坏性（静默）：`AuditMiddlewareOptions` 采集开关默认关。** alpha.15 新增的 `CaptureClientIp`/`CaptureUserAgent`/`CaptureActor` 为隐私优先 opt-in，默认 `false`。`new AuditMiddlewareOptions()` 因此写出的审计行缺 ClientIp/UserAgent/Subject——升级消费方静默丢失取证字段。`UsePubSoftAudit` 现于三开关全关时在启动输出警告；显式开启可恢复采集。
- `UsePubSoftCorrelationId()`/`UsePubSoftAudit()` 向 `UseMiddleware` 传可空 options 对象致宿主启动崩溃（alpha.15）。alpha.16 已按 SecurityHeaders null-guard 范式修复；PUBSOFT055 收录该模式。
- `AesGcmEncryptor.Decrypt` 现抛 `PubSoftDecryptionException`（`CryptographicException` 子类，携带 `Reason`/`KeyId`）。`catch (CryptographicException)` 兼容；`Assert.Throws<CryptographicException>` 等精确类型断言不兼容。

## alpha.13 -> 当前

- `System.IdentityModel.Tokens.Jwt` 下限抬至 **8.23.0**。CPM 钉低版本的消费方会遇到 NU1109，抬升钉值即可。
- `PubSoft.Edge.Host` 不是真实包 ID（从未发布）。清理残留的 `PackageVersion` 声明；CPM 对未使用的声明不告警。
- CPM 对缺失声明会报 NU1010：每条 `PackageReference` 都需要对应 `PackageVersion`。
- 新增公开面：`AddPubSoftStartupDiagnosticsHostedService`（启动时输出姿态日志）、`MapPubSoftStartupDiagnostics`（JSON 端点，opt-in）。包级姿态提供者落在 `PubSoft.AspNetCore`（进程内 nonce store）、`PubSoft.Caching.Redis`（缺 multiplexer）、`PubSoft.Authentication.Jwt.AspNetCore`（空 audience）。

## 审计持久化迁移（下游既有审计存储退役路径）

PubSoft 已在 `PubSoft.EntityFrameworkCore` 内置全套 EF 审计持久化——不需要单独 `Auditing.EntityFrameworkCore` 包。

| 既有审计存储件 | PubSoft 对应 |
|---|---|
| AuditLog 表 | `AuditLogRecord`——字段超集（Snowflake Id、TenantId、StartedAt、HttpMethod、RequestPath、ClientIp、UserAgent、SubjectId/Name、IsAdministrator、Success、StatusCode、FailureCode、DurationMilliseconds、Category、Action） |
| EntityChange 表 | `AuditEntityChangeRecord` + `AuditChangeCaptureHook`（SaveChanges 前捕获） |
| 写入服务 | `EfCoreAuditSnapshotSink`——快照+变更原子落库 |
| 归档/清理 | `AuditRetentionCleanup`、`ArchiveStartedBeforeAsync` |
| schema/映射 | `ConfigurePubSoftAuditPersistence`——UTC ticks、ValueGenerated.Never |
| 查询 | `AuditLogQueryService` |

接入：

```csharp
services.AddPubSoftEfCoreAuditPersistence<YourDbContext>();
// DbContext.OnModelCreating:
modelBuilder.ConfigurePubSoftAuditPersistence();
```

仍归宿主：DTO/controller/查询端点与逐服务消息发布。
