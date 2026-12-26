---
purpose: client 能力矩阵的 ASP.NET Core 执行面——MVC 过滤器与 minimal API 端点过滤器。
audience: 接入宿主开发者、评审者
owner: PubSoft maintainers
last-reviewed: 2026-12-26
---

# PubSoft.ClientCapabilities.AspNetCore

client 能力矩阵的 ASP.NET Core 执行面：MVC 动作过滤器与 minimal API 端点过滤器共享同一闸门，caller 身份解析与机器轨姿态可配置。

> 文档对：本文件（zh-CN）+ `README.md`（en，同章节顺序）。

## 范围与保证

两个执行面汇入同一闸门（`ClientCapabilityGate`），姿态语义不可能在编程模型间漂移：

- **未认证请求在所有姿态下皆拒**——无法建立调用方轨道的闸门不能放行。
- **默认姿态 `All`**：每个调用方必须携带配置的 client 身份 claim 并过矩阵。为机器调用方而生的端点的正确姿态。
- **`MachineOnly` 姿态**：仅携机器标记的调用方进闸；其余已认证主体原样放行——用户级授权是矩阵有意不建模的正交轨。该姿态下标记配置强制——不完整配置启动校验失败。
- **拒绝 wire 形状**：403 problem-details 携动作供关联，绝不回显评估细节——留证文本是运维诊断，回显等于递给调用方一张矩阵侦察图。

**诚实边界——仅动作**。attribute 与端点过滤器只能携静态动作词汇（`wallet.refund`）：维度值住在请求 DTO、路由与领域归属关系里，没有过滤器能通用提取。需要资源收窄的端点在服务层评估 `IClientCapabilityEvaluator`。**两种形状不得组合在同一端点上**：grant 配了任一维度即拒绝供不出维度值的调用方，于是静态动作闸会在服务层运行之前拒绝维度化 grant 的全部调用方。纯动作端点用 attribute；维度化端点不打 attribute，在操作前做一次携带完整维度值的服务层评估——评估链先查动作，闸的覆盖是被吞并而非丢失。

## 装配

```csharp
services.AddPubSoftClientCapabilities();          // 评估器（+ 存储提供器）
services.AddPubSoftClientCapabilityEnforcement(o =>
{
    o.ClientCodeClaimType = "cid";                // 默认——与 dual-JWT client-id 词汇对齐
    // o.Posture = ClientCapabilityEnforcementPosture.MachineOnly;
    // o.CallerTypeClaimType = "caller_type";      // MachineOnly 下强制
    // o.MachineCallerTypeValue = "Machine";
});

// MVC：
[HttpPost("refund")]
[RequireClientCapability("wallet.refund")]
public IActionResult Refund(...) { ... }

// minimal API——动作同时发布为端点元数据供控制面发现：
app.MapPost("/wallets/refund", Handler).RequireClientCapability("wallet.refund");
```

## 选项

| 选项 | 默认 | 含义 |
|---|---|---|
| `ClientCodeClaimType` | `cid` | 携带调用方 client 身份的 claim——与 dual-JWT 按 client 密钥解析同一词汇。 |
| `Posture` | `All` | `All` 全量进闸；`MachineOnly` 仅机器标记调用方进闸，用户轨放行。 |
| `CallerTypeClaimType` | — | MachineOnly 的调用方轨道 claim；该姿态下必填。 |
| `MachineCallerTypeValue` | — | 标识机器调用方的 claim 值（序数比较）；MachineOnly 下必填。 |

## 宿主残留责任

- **认证在先**——闸门读 principal 而不建立 principal；在这些面之前接好认证。
- **端点授权归宿主**——能力闸回答"此应用可否行动"，不回答"请求是否已认证"或"此用户可否行动"。按宿主自身姿态配 `RequireAuthorization`。
- **富维度端点走服务层**——见上文诚实边界；别把 DTO 提取硬塞进过滤器。
- **进程内组合按设计在作用域外**——组合宿主内直委共享同一爆炸半径；矩阵建模跨集群信任，且行必须按逻辑能力登记，不因当下部署拓扑而豁免。

## Public API 面

由 `PublicAPI.Unshipped.txt` 生成——经 DocsTool 同步再生成。
