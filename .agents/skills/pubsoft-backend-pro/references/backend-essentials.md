# 日用四件 — 缓存/领域事件/出站韧性/通知（每个业务后端第一个月必撞）

> 这三件缺席时消费者必自造，且自造必错在在同一个地方：缓存的失效与多副本、
> 事件的持久性幻觉、重试的写操作放大。框架件已把正确性语义内建——用对比造对便宜太多。

## 一、缓存（ICache）

```csharp
// 三选一层级——配置驱动是正路(provider 缺失 fail-closed 即抛,不写中间态):
services.AddPubSoftCache(configuration);     // Caching:Provider = memory | redis
// 显式姿势: AddPubSoftMemoryCache() / AddPubSoftRedisCache(connectionMultiplexer)
```

契约面：`GetOrSetAsync`(读穿) `GetManyAsync/SetManyAsync`(批) `RemoveAsync` —— 全是异步。

**正确性语义（自造必错点）**：
1. **缓存是加速器不是真相**——DB 永远是 source of truth；缓存可丢可重建，
   任何"缓存里没有就不存在"的写法都是 bug 预制
2. **失效比缓存难**——写路径必须显式 `RemoveAsync` 失效；靠 TTL 自然过期的
   一致性窗口要落字（业务能接受多久陈旧）
3. **多副本=Redis 不是选项是必需**——memory provider 每副本一份，副本间一致性为零；
   分布式状态册同一论证（参考数据其实常常可容忍，但你要知道自己容忍了什么）
4. `IDistributedLock` 在同一包——缓存击穿保护/调度抢锁走它，别用缓存键自造锁

**共享 multiplexer 的懒注册纪律**（cache+nonce+denylist+refresh+lock 多用途共吃一连接时）：
```csharp
// ✅ 懒工厂——Connect 推迟到首次解析,Redis 挂了启动诊断能活着报告
services.TryAddSingleton<IConnectionMultiplexer>(_ =>
    ConnectionMultiplexer.Connect(configuration["Redis:ConnectionString"]!));
services.AddPubSoftRedisCache();          // 无参重载=从 DI 解析 multiplexer
services.AddPubSoftRedisNonceStore();     // 同族五件全有无参重载
// ❌ Program.cs 里直接 ConnectionMultiplexer.Connect(...)——注册期即爆,
//    启动死在诊断报告运行之前,死因零可见性（探针实证:exit 134 裸异常 vs 条目+启动存活）
```
多用途场景**不要**把 multiplexer 实例当参数喂扩展（那是单件/自带连接场景的口子）——
无参重载族让解析全部懒化，这是启动诊断能覆盖 Redis 死亡类事故的结构前提。

## 二、领域事件（PubSoft.Events）

```csharp
services.AddPubSoftEvents();
services.AddPubSoftDomainEventHandler<OrderPaid, SendReceiptHandler>();   // 每 handler 显式注册
// 消费: 注入 IDomainEventDispatcher
await dispatcher.DispatchAsync(new OrderPaid(...));   // 同步 await——失败即失败,调用方感知
await dispatcher.PublishAsync(new OrderPaid(...));    // 入有界后台队列——调用方立即返回
```

**两条车道语义分裂是特性**：
- `DispatchAsync` = 同步分发——handler 异常传播给调用方。用在**事务一致性要求**的副作用
  （状态联动/不变量维护）
- `PublishAsync` = 有界后台队列——fire-and-forget。用在**可容忍延迟**的副作用（通知/统计）

**持久性幻觉禁令（README 明示边界）**：队列**不持久化**——重启即丢，无跨进程协调。
"事件发了就算数"是错的：需要与业务写入同生共死的事件走 **outbox**（Messaging.Outbox），
不是这个包的语义。选型判据一句话：丢得起用 Events，丢不起用 outbox。

`RegisteredHandlersOnly` 选项——未注册 handler 的事件类型行为由配置定，读启动诊断。

## 三、出站韧性（Resilience.Http）

```csharp
services.AddHttpClient("inventory", c => c.BaseAddress = new("http://inventory-svc"))
        .AddPubSoftHttpResilience(o =>
        {
            o.Timeout = TimeSpan.FromSeconds(8);          // 总截止(含重试) 默认 8s
            o.PerAttemptTimeout = TimeSpan.FromSeconds(5);// 单次尝试 默认 5s
            o.Retry = new RetryPolicy(...);               // null=不重试——opt-in 不是默认!
            o.CircuitBreaker = new CircuitBreakerOptions(...);  // null=不断路——opt-in
        });
```

**正确性内建（自造重试必错点）**：
1. **handler 不重试非安全方法/带 content 请求**——POST/PUT 重试=重复写入放大器。
   你的写操作要重试？先证明对端幂等，然后这是你自己的显式决策不是框架默认
2. **总截止 vs 单次截止**——`PerAttemptTimeout <= Timeout` 校验内建；
   没有总截止的重试链是长尾延迟放大器
3. **重试 opt-in(null 默认)**——默认零重试是 fail-closed：重试策略是业务决策
   （幂等性/对端容量）不是技术默认值
4. 熔断同理 opt-in——对端挂了时熔断护的是你的线程池不是对端

配套件：`Tokens` 包解服务间 machine token 获取+缓存+注入具名 client——
韧性管"怎么调"，Tokens 管"拿什么身份调"，两件常同现。

## 四、通知（PubSoft.Notifications — webhook 通道+去重，诚实语义密度极高）

> **语义边界先说死**：这件是**运维/告警出站 webhook**（Teams/DingTalk 群机器人），
> **不是用户站内通知**。站内通知（用户登录后看到的收件箱/小红点）是业务领域特性——
> 框架没有也不该有这件：它涉用户偏好/已读状态/呈现语义，全是业务决策。
> 站内通知的正确建构：领域事件（借阅到期等）→ outbox 持久化意图 → 消费者自建
> Notification 实体落库+已读管理。**别去 PubSoft.Notifications 里找站内通知——
> 找错方向后手搓是双重浪费**（smallbiz-S3 钻实证：agent 翻了一次包名没细读即放弃）。

```csharp
services.AddPubSoftNotificationChannels(configuration.GetSection("Notifications"));
// Teams/DingTalk 子节存在才注册对应通道;自定义通道 AddSingleton<INotificationChannel, ...>
services.AddPubSoftNotifications(o => o.DeduplicationWindow = TimeSpan.FromMinutes(5));
var result = await dispatcher.DispatchAsync("dingtalk", message, ct);
```

**正确性语义（这件的诚实标注是全框架典范——照单全收别打折扣）**：

1. **持久性幻觉是头号坑**——dispatcher 是即时 webhook 发送器：**重启丢待办、
   去重状态进程内不跨实例**。关键通知意图（业务通知）必须走 Messaging.Outbox 持久化
   再回放进 `INotificationDispatcher`；非关键运维告警可以靠生产者的下一评估周期补发
   （Monitoring.Scheduling 就是这么干的）。**别把 dispatcher 当可靠投递用**
2. **去重的两种 suppressed 不是一回事**——`"suppressed"`=窗口内已成功投递（可视为送达）；
   `"suppressed-inflight"`=另一 caller 正在发**结果未知**——outbox 式意图在 Success 判据上
   绝不能把 inflight 当送达证明。失败/异常/取消会释放预留允许重试
3. **容量满 fail-closed**——去重容量（默认 10k）满时新关联投递**直接失败而非绕过去重裸发**
4. **`DispatchToAllAsync` 非原子**——逐通道顺序发，前面已发后面取消=部分送达；
   `Succeeded=true` 仅当全部成功。不能当 all-or-nothing
5. **包内零重试**——失败返回 `NotificationResult.Success=false`，重试策略是宿主运营决策；
   内置通道 HTTP 已带韧性默认值（总 10s/单次 5s/1 次重试）
6. webhook URL 强制 https（loopback 豁免开发）；DingTalk 关键词模式用
   `KeywordPrefix` 原样前缀——**分隔符要含在值里**
7. dispatcher 单例+通道实例一次解析常驻——**通道禁止注入 scoped 服务**，
   HTTP 集成走 `IHttpClientFactory`

## 反模式速查

- ❌ 自造缓存层/直接用 IDistributedCache 散装——多副本一致性+批操作+失效纪律全要自己扛
- ❌ 事件当消息队列用——进程内事件没有持久性没有跨进程；跨服务=Messaging.Outbox
- ❌ 巨型应用服务方法编排副作用——副作用拆 handler，事件是唯一编排线
- ❌ 全 client 一律重试 3 次——写操作放大器；安全方法才配谈默认重试
- ❌ 缓存当数据库用——重启/失效即数据丢失事故
- ❌ dispatcher 直发业务通知——进程重启意图即蒸发；关键通知必须过 Outbox
- ❌ suppressed-inflight 当送达完成 outbox 意图——投递结果未知即确认=丢通知
- ❌ 通道注入 scoped 服务——单例常驻捕获=作用域错乱+对象常驻
