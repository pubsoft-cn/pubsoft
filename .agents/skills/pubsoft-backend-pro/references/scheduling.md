# 生产调度 — 分布式幂等作业纪律

> 库不自动调度你的生活：审计 retention/清理/对账/令牌清扫是宿主显式挂载的作业。
> 调度的生产语义只有一句话：**锁提供互斥不提供 exactly-once——幂等是你的责任**。

## 多副本接线

```
services.AddPubSoftScheduler(options =>
{
    options.DistributedLocking = true;   // 多副本必开——每个到期 job 经宿主
                                         // IDistributedLock 抢锁,无锁注册时全部
                                         // 跳过(fail-closed,不是静默并发)
    options.Jobs.Add(new ScheduledJob { ... });
});
```

- 锁与 cache **同源**（见 production-anatomy 降级对）——调度锁劈叉=并发执行同一作业
- `DistributedLockLease`（默认 5min）必须覆盖最长执行+重试+结果写入。
  框架**刻意不自动续租**——续租掩盖卡死 job；lease 不够就调大，不要想着绕

## fencing token——lease 到期召回不了在跑的旧持有者

 lease 过期后锁被别的实例拿走，但旧实例的作业可能还在执行。
受保护资源必须校验 fencing token：

```
JobExecutionContext.FencingToken  →  写共享资源前比对/携带
```

跳过 token 校验 = 锁语义在慢作业下形同虚设，双写事故只在负载尖峰出现。

## 幂等是业务责任（不是建议）

锁只保证**互斥**——一个实例快速完成并释放后，tick 稍晚的另一实例可就同一发生点再次执行。
**发生点级 exactly-once 刻意不在保障范围**。每个 executor 必须按调度发生点幂等：

- 天然幂等键优先（"2026-12-16 的日报"本身是唯一键）
- 其次执行记录去重表
- 不变量测试：同一发生点执行两次 → 副作用恰好一次

审计归档类作业遵循 **export-before-delete**——归档导出先于物理删除；
跨存储时对账作业按 at-least-once 设计（见 operations.md）。

## 失败语义——重试是逐个 opt-in 的

- executor 抛异常 → 通用失败结果；**未标 `Retryable` 的失败是终态**，不会重试——
  持久性错误（数据损坏/参数错）必须显式豁免，防重试掩盖
- `Timeout` 是协作式取消——不响应令牌的 executor 不会被强杀，长作业必须检查取消
- `PreventOverlap`（默认开）只管**本实例**——多副本重叠防护在分布式锁，不在它

## 轮询粒度与排程窗口（drill 实证事故类）

引擎按 `LoopInterval` 轮询当前时间戳、做**精确匹配**——`EveryMinutes(n)` 选中的是每分钟第 0 秒。
**`LoopInterval` 必须不大于最细排程字段的粒度**：设 15 秒轮询去踩秒级窗口，
相位漂移会让分钟级 job 永远踩不到第 0 秒——静默不触发，无任何报错。
默认 1 秒是有理由的，别"优化"它。需要补跑的作业：持久化 state store + 显式 misfire 策略；
首次运行无历史 watermark 时 misfire recovery 无从恢复——冷启动窗口内的漏跑接受或手动补。

## 排程可读性纪律

- 用 `ScheduleMasks.EveryMinutes(10)` 类助手或配置 `{"EveryMinutes": 5}`——
  **裸位掩码肉眼无法 review**（`"Minutes": 1` 选中的是第 0 分，不是每分钟）
- 启动日志会打印每个 job 的解码排程（`Describe()`）——上线前读一遍，
  "受限窗口内每秒触发"告警必须清零
- misfire 默认不补跑——进程停机期间的排程重启后不追；需要补跑的作业显式选策略

## executor 工程纪律

- executor/processor 是**单例**——保持线程安全；需要 DbContext 等 scoped 工件
  用 `IServiceScopeFactory` 开作用域，禁捕获 scoped 实例
- 作业写库必须走正常归属纪律（member 归属/审计）——调度上下文不是绕过守卫的后门
