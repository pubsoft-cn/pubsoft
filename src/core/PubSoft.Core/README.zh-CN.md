---
purpose: PubSoft.Core 包级接入指南
audience: 集成方宿主开发者
owner: PubSoft 维护组
last-reviewed: 2026-10-13
---

# PubSoft.Core

[English](README.md) | **简体中文**

`PubSoft.Core` 提供框架无关的值类型与通用辅助件。不定义 HTTP 响应处理、持久化或业务专属校验策略。

## API 稳定性

本包所有公开类型都携带 `[ApiLevel]` 元数据。`Stable` 岛覆盖响应/Result envelope、ID 生成契约与默认 Snowflake 实现、允许名单闸原语、有界 jitter/cost 元数据、注册元数据 attribute 与 `DomainException`；这些面在主版本内只能加法演进、不得破坏。`Guard`、`Money`、`Gender` 与 specification 类型仍为 `Preview`，因为其形状与归属边界仍在收敛。`PUBSOFT067` 机械阻止此处的 stable 类型在公开签名中暴露更低稳定性或未评级的 PubSoft 类型。

## Result 值

当操作的预期失败应以数据形式返回而非抛异常时，使用 `Result<T>`：

```csharp
Result<int> parsed = int.TryParse(input, out var value)
    ? Result<int>.Ok(value)
    : Result<int>.Fail("invalid_number", "The value is not an integer.");

Result<string> label = parsed.Map(number => $"Item {number}");
```

`Map`/`Bind` 传播已有错误并拒绝 null selector；selector 抛出的异常不会转换为失败。对失败的 Result 访问 `Value` 抛 `InvalidOperationException`——检查 `IsOk` 或用 `Unwrap` 提供回退。错误码与消息由调用方定义，不自动本地化或脱敏。

## Money

`Money` 以有符号 `long` 存储最小货币单位（`Fen`），避免二进制浮点运算：

```csharp
var amount = Money.FromYuan(12.34m);
Money fee = amount.AllocatePercent(2.5m);
decimal yuan = amount.ToYuan();
```

`FromYuan`/`AllocatePercent` 中点舍入为远离零；`AllocateBps` 向零截断小数单位，不校验业务基点范围。加减、一元负号、整数乘法均为 checked，越界抛 `OverflowException`。币种与分摊余数策略不在本类型职责内。

## Guard 与 Specification

`Guard` 提供小型抛异常检查。`NotEmpty` 拒绝 null/空/纯空白但返回原字符串不做 trim；`Phone` 只校验最多 16 位数字，不校验国家码格式。失败抛 `DomainException`。

继承 `Specification<T>` 收集条件、include、排序、分组与可选分页供仓储/查询适配器消费。`ApplyPaging` 在改变分页状态前拒绝负 skip/take（零有效）；specification 只记录表达式，不执行或翻译——provider 翻译与查询上限归消费适配器。

## 允许名单闸

`IpAllowList` 按单 IP 与 CIDR 条目匹配（`new IpAllowList(["203.0.113.10", "198.51.100.0/24"])`——TEST-NET 文档网段示例），IPv4-mapped IPv6 自动归一化，畸形条目构造期即抛。`JsonAllowList` 按 ordinal 匹配 JSON 字符串数组列（`["app-1","app-2"]`）——注册表既有存储形态，畸形 JSON 抛错。两者都要求显式 `GateEmptyPolicy`（`Allow`/`Deny`，默认 deny）——空表语义绝不隐式，因为现存部署语义相反：凭证白名单历史上"空=放行"兼容，渠道策略则是"空=全禁"。`GateResult` 承载单个闸的结果（`Allowed`+拒绝 `Reason`），供串行管线"首个拒绝生效"使用。

## ID 与响应形状

`SnowflakeIdGenerator` 生成 JS 安全 53-bit ID：2024-01-01 UTC epoch + 5-bit worker ID（0–31）+ 7-bit 每毫秒序列。注入 `TimeProvider` 可做确定性测试。时钟不得回拨，时间戳不得超出支持窗口。共享同一 ID 空间的并发生成器须分配不同 worker ID——实例内锁只协调单实例调用。最后一个支持毫秒耗尽序列号空间（每毫秒 128）时抛异常而非回绕。

DI 注册走 `AddPubSoftIdGenerator`（`PubSoft.DependencyInjection`）：`services.AddPubSoftIdGenerator(workerId)` 注册共享 `SnowflakeIdGenerator` 为 `IIdGenerator` 并即时校验 0–31；`services.AddPubSoftIdGenerator(o => o.WorkerId = …)` 接 options；`services.AddPubSoftIdGenerator(configuration)` 绑定 `PubSoft:IdGenerator:WorkerId`，键缺失即抛——worker id 绝不猜测，两副本同号会在负载下静默撞 id。宿主完全替换 Snowflake 时直接注册自有 `IIdGenerator`（TryAdd 让位）。

`ApiResponse<T>`/`ApiResponse` 是可变响应 DTO：code `0` 表示成功，`Fail` 拒绝 code `0`。不设置 HTTP 状态码、不定义全局错误码注册表、不强制序列化约定。`PagedResultDto<T>` 携带可变列表与总数，不规定分页语义。

## Public API surface

_由包的公共 API 面生成（由 PublicApiAnalyzers 强制执行）。_

- `PubSoft.Core`: `ApiLevelAttribute` `ApiResponse` `ApiResponse<T>` `ApiStability` `BoundedCostAttribute` `BoundedJitter` `DomainException` `GateEmptyPolicy` `GateResult` `Gender` `Guard` `IIdGenerator` `ISpecification<T>` `IpAllowList` `JsonAllowList` `Money` `PagedResultDto<T>` `Result<T>` `ResultError` `SnowflakeIdGenerator` `Specification<T>` `RegistersServicesAttribute` `RequiresServicesAttribute`
