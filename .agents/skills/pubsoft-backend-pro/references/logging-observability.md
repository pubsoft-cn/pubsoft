# 日志与可观测 — 查错二重奏的技术半边

> 审计回答业务问题（谁干了什么），日志回答技术问题（系统怎么运行的/哪里出了错）。
> 查错是二重奏不是独奏——TraceId 是把两半拼起来的脊。本册覆盖 PubSoft.Logging/
> 启动诊断/OTel 的装配与纪律；审计取证见 audit-forensics.md。

## 组件分工（别混用）

| 件 | 回答 | 写入者 |
|---|---|---|
| 审计双管道 | 谁/何时/对什么数据/做了什么操作 | 框架自动（中间件+EF hook） |
| PubSoft.Logging | 系统运行迹：异常堆栈/决策分支/外部调用/性能线索 | **你的代码手动写** |
| 启动诊断 | 配置错了一切照常直到事故的部件——启动即报 | 框架自动 |
| OTel | 跨服务分布式 trace/metrics | `AddPubSoftOpenTelemetry` 接线 |

日志不能替代审计（无结构无 actor 保障），审计不能替代日志（无堆栈无分支迹）。

## PubSoft.Logging 装配真面（源码核对）

```csharp
// using PubSoft.Logging;
services.AddPubSoftLogging(minLevel: AppLogLevel.Info, enableJsonSink: true);
//   Console sink 恒在; enableJsonSink 追加 NDJSON 行 sink(采集器友好)
//   或传预建 AppLogger 实例(sinks 自定义)——ILogSink 是自实现扩展点
```

内建事实：
- **有界异步骨干**——写入不阻塞业务线程，满了有界丢弃而不是OOM/雪崩；热路径打日志
  打爆的不是应用是日志本身（诚实降级）
- **sink 隔离（quarantine）**——单 sink 连续失败 3 次进隔离+退避(1s→30s)，
  坏 sink 不拖垮其他 sink 更不拖垮应用
- **MEL provider 桥**——消费代码照常 `ILogger<T>`，不绑实现

## 敏感数据：自动脱敏的精确边界（LogEntry 构造期生效）

上下文（context）值按**键名后缀**自动脱敏为 `***`——后缀表覆盖 password/
passwordhash/secret/token/securitystamp/apikey/signkey/sessionid/credentials/
clientassertion/smscode 等 20+。**两条边界必须知道**：

1. 脱敏看**键名**不看值——你的上下文键不在后缀表里就不脱敏。
   自定义敏感键命名对齐后缀表（`xSecret`/`xToken` 自然命中），别发明 `mima` 类拼音键
2. **消息文本本身不扫描**——`log.LogInformation($"登录失败: {password}")` 明文照进。
   脱敏护的是结构化上下文，不是插值进消息体的秘密——消息体里永不放凭证是纪律不是机制

## 启动诊断纪律

启动日志的 warning 必须**清零或显式豁免**（security-posture 已述，此处强调因为它
是查错链的第一环）：半配置认证/缺 denylist/限流缺席类缺口全在启动诊断报到。
`StartupDiagnosticsCollector` 汇聚——交付验收时启动输出是必查件不是噪音。

## 查错菜谱：日志侧

**异常排查**：TraceId 贯穿——`UsePubSoftCorrelationId` 必须在一切写日志的件之前
（production-anatomy 管道序第 3）。用户报障给 traceId → grep 全部该行日志+
`AuditLogQueryService` 查审计行——二重奏合璧。

**排障读序**（Edge 网关签名问题实证有效）：按 edge-gateway.md 的顺序读——
session-invalid/signature/body 三层各有意涵，乱序读会把重放误报成签名错。

**生产姿态**：minLevel 生产 Info 起——Debug 级海量噪音淹没信号还泄密面扩大；
NDJSON sink 交给采集器，Console 给容器 stdout——别自己写文件滚卷，那是采集层的事。

## 反模式

- ❌ `Console.WriteLine` 绕过 provider——无级别无上下文无脱敏无 trace 的四无产品
- ❌ 消息体插值秘密/PII——自动脱敏管不到消息文本（边界见上）
- ❌ 热路径无采样 Debug 写——有界骨干保你不死但信号噪音比照样崩
- ❌ 吞异常只写"出错了"——`ILogger` 异常重载传 exception 才有堆栈；审计 FailureCode 同理
- ❌ 自己造日志组件——PubSoft.Logging 的有界/隔离/脱敏三件套重造一遍只可能更差
