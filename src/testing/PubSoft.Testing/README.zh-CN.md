---
purpose: PubSoft.Testing 包级接入指南
audience: 集成方宿主开发者
owner: PubSoft 维护组
last-reviewed: 2026-10-13
---

# PubSoft.Testing

[English](README.md) | **简体中文**

PubSoft 契约的确定性测试替身——纯类库、无测试框架依赖，xUnit/NUnit/MSTest 或 console harness 均可用。

## 提供的 Fake

```csharp
var tenant = new FixedTenantContext(7);                    // ITenantContext
var member = new FixedMemberScopeContext(11);              // IMemberScopeContext
var time   = new TestTimeProvider(DateTimeOffset.UtcNow);  // TimeProvider
time.Advance(TimeSpan.FromHours(2));                       // 确定性过期测试
var saver  = new DelegateSaveParticipant(ct => mySave(ct));// IPubSoftSaveParticipant
```

| Fake | 实现 | 用于 |
|---|---|---|
| `FixedTenantContext` | `ITenantContext` | 仓储/过滤器/evaluator 测试 |
| `FixedMemberScopeContext` | `IMemberScopeContext` | member-scope 过滤测试 |
| `TestTimeProvider` | `TimeProvider` | 过期、重试延迟、保留期、调度测试 |
| `DelegateSaveParticipant` | `IPubSoftSaveParticipant` | 无 DbContext 测请求收尾管线 |

## TestTimeProvider 语义

`TestTimeProvider` 控制 UTC 当前时间与经 `CreateTimer` 创建的 timer，因此 `Task.Delay(..., timeProvider, ct)` 可以不依赖真实 sleep 进行测试。`Advance` / `SetUtcNow` 推进到触发点后，timer 同步触发；周期 timer 按已跨越的周期逐次触发。`SetUtcNow` 不允许回拨。period 为 0 时按 one-shot 处理，符合确定性 fake-timer 模型。

它刻意不是完整假时钟：不支持读取时自动推进、独立调整时间或 fake local timezone。timestamp/local timezone 成员仍回落到 system provider。

## 边界

这些 fake 刻意最小——**不**模拟 AsyncLocal ambient 行为。测 `Change()` scope 语义请直接用 `AmbientTenantContext`/`AmbientMemberScopeContext`。

## Public API surface

_Generated from `PublicAPI.Unshipped.txt`（由 PublicApiAnalyzers 强制执行）。_

- `PubSoft.Testing`: `DelegateSaveParticipant` `FixedMemberScopeContext` `FixedTenantContext` `TestIds` `TestTimeProvider`
