---
purpose: client 能力矩阵原语——机器面调用方的 fail-closed 按 client 动作/维度授权。
audience: 接入宿主开发者、评审者
owner: PubSoft maintainers
last-reviewed: 2026-12-26
---

# PubSoft.ClientCapabilities

fail-closed client 能力矩阵：凭证（调用方是谁）归签发方 client 注册表；能力（调用方能干什么）归目标域——认证上收、授权下沉。

> 文档对：本文件（zh-CN）+ `README.md`（en，同章节顺序）。

## 范围与保证

本包回答一个问题：**clientCode 标识的调用方应用能否在本域执行此动作（可选按资源维度收窄）？** 它存在的原因：机器 token 必须携带纯身份而非授权语义——claims 自声明权限的 token 让签名密钥同时成为身份根与全权授权根，目标域永远无法收窄别家应用对自己的作用面。

执行语义按序——首个拒绝即终局：

1. **无登记行即拒**——白名单显式登记；零种子是正确的迁移姿态。
2. **停用行即拒**——不删登记的一键停摆。
3. **空动作名单全拒**——零种子纪律是结构性的，不是流程口号。
4. **未列名动作即拒**——序数匹配；动作词汇（`wallet.consume`、`pay.refund`）是契约，`*` 条目放行任意动作，是有意识的平台聚合姿态，永不是默认。
5. **配置维度收窄资源**——grant 中缺席的维度不约束；空名单维度全拒（fail-closed）；配置了维度而请求供不出值即拒（调用方无法证明在作用域内）；`*` 放行该维度任意值。

**缓存纪律内建而非家庭作业**：grant 快照——含负结果——默认缓存 60 秒，写路径在变更时失效受影响 client 的条目。矩阵变更分钟级生效，因为长缓存钝化安全响应。缓存是优化，永不在信任链上：缓存故障回落直读存储，安全姿态不变——只有延迟退化。**多副本部署必须使用共享分布式缓存车道。** 写失效经注册的 `ICache` 传播：共享后端下每个副本都观察到删除；各副本独立 memory 缓存则各自持有快照直到过期——吊销从秒级退化为整个缓存生命周期且运维无感。memory 缓存车道仅限单实例拓扑。即使共享缓存，失效也是尽力而为——删除失败在生命周期内自然过期并记警告日志——因此把吊销视为以缓存生命周期为上界的秒级传播语义，永不是即时语义。

**拒绝携结构化留证**——哪个 client、哪个动作、为什么——因为资金闸的排障成本必须在设计期前置消灭。

本包是技术无关核心：契约、纯评估、缓存包装评估器。ASP.NET Core 执行面在 `PubSoft.ClientCapabilities.AspNetCore`；EF Core 持久化在 `PubSoft.ClientCapabilities.EntityFrameworkCore`。

## 装配

```csharp
services.AddPubSoftMemoryCache();                                  // 或 Redis 缓存
services.AddPubSoftEfCoreClientCapabilityStore<MyDbContext>();     // 存储提供器
services.AddPubSoftClientCapabilities();                           // 评估器 + 缓存纪律

// 服务级评估——富维度校验恒取此形，
// 因为维度值住在请求 DTO 与领域归属关系里：
var decision = await evaluator.CheckAsync(clientCode, "wallet.refund",
    new Dictionary<string, string?> { ["merchant"] = merchantId.ToString() });
if (!decision.IsAllowed)
    return Deny(decision.Denial!.Reason);   // 留证文本是运维诊断，不是终端用户文案
```

## 选项

| 选项 | 默认 | 含义 |
|---|---|---|
| `ClientCapabilityOptions.CacheLifetime` | 60s | grant 快照缓存寿命。矩阵变更按设计分钟级生效——无明确运维理由不要调大。 |
| `ClientCapabilityOptions.CacheKeyPrefix` | `pubsoft:client-capabilities:` | 与写路径失效共享的缓存键前缀。 |

`ClientCapabilityGrant` 字段：`ClientCode`（关联键，绝不存凭证）、`IsEnabled`、`Actions`（序数词汇，`*` 通配）、`Dimensions`（命名允许名单，缺席=不约束）、`Remark`。

## 宿主残留责任

- **grant 登记按设计零种子**——启用执行前为每个合法调用方预置行；缺行是架构决策点，不是默认值。
- **矩阵行是架构依赖声明**——登记 `support-service → wallet.refund` 即声明跨服务依赖；把注册表当它本质的治理面对待。
- **维度值提取是领域逻辑**——评估器消费显式值；从 DTO/路由/归属关系提取商户 id 是宿主服务层代码。"own" 式归属语义（调用方只能碰自己拥有的资源）是本包有意不建模的领域逻辑。
- **调用方身份真实性**——矩阵信任传入的 clientCode；真实确立身份（JWT claims、Edge envelope 验签）是认证层的职责。
- **存储实现**——契约存储无关；用 EF provider 或自实现 `IClientCapabilityGrantStore`。
- **多租户**——grant 仅按 clientCode 键控。租户级能力矩阵是 adoption 实证后的演化项。
- **缓存故障运维**——缓存故障的正确形态是"正确但慢"：评估穿透到存储、安全姿态不变，但每次评估都要付缓存客户端的失败成本（死 Redis 上是连接超时量级的逐请求延迟）。告警看 `cache failed ... evaluating against the store directly` 警告率——别看延迟拐点，它来得又晚又无区分度。

## 采纳与运营范式

### 位旗权限 estate 的 exact-parity 迁移

机器面授权曾乘"模块 × 位旗"权限词汇（模块键上位旗，`RequirePermission` 式执行）的 estate 可以零行为变更迁移：

1. **机械翻译**——每个位译为一个动作词汇条目 `{moduleKey}.{flagName}`（`inventory.query`、`inventory.modify`）。原要求模块 `inventory` 上 `Query|Create` 双位的端点，现在要求 `inventory.query` 与 `inventory.create` 同时被授予：全部必需动作授予才放行。
2. **存量 grant 行爆炸**——种子矩阵行时把每个存储的位旗字节展开为对应动作名单。构造即行为等价：端点零改动、调用方零感知。
3. **切换前验 parity**——翻译层与遗产闸并排跑探针矩阵（每位组合的授/拒对照），对照全同再删遗产路径。
4. **维度深度不在桥内**——位旗 estate 编码的是动作级授权；归属式资源收窄反正都留服务层评估。

不要按 estate 各自发明翻译层——设计空间是机械的，分叉发明即语义漂移。

### 管理面 CRUD 六不变量

管理 API 归宿主（见宿主残留责任），但其形状不是自由设计空间——adopter 收敛出六不变量：

1. **路由约定**——`api/{domain}/client-capabilities`；每域一个统一治理面位置。
2. **不发明新动词**——list / get / upsert / enable / disable / delete 是完整形状。
3. **自管辖死锁防护**——机器轨调用方永不得准入矩阵管理面。接受机器凭证的管理面是自我签发的授权根：任何机器都能给自己授权。管理面挂在用户平面授权上并显式排除机器调用方。
4. **写面预验**——畸形配置写期拒绝（空 clientCode、空白动作、超限载荷）；留到请求期才暴露的畸形让闸在错误的时刻拒错误的调用方。
5. **知晓传播语义**——写路径失效覆盖共享同一分布式缓存的全部实例；实例级 memory 缓存只本地失效，行在配置 TTL 内收敛。运维必须在首次紧急停用前知道自己跑的是哪种姿态。
6. **生命周期验证作为上线门禁**——upsert → 执法授/拒正确 → disable → 执法翻转 → delete，对运行中宿主活体实证，不是靠单元测试自我安慰。

## Public API 面

由 `PublicAPI.Unshipped.txt` 生成——经 DocsTool 同步再生成。
