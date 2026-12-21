# NOTICE — 第三方知识来源署名

本技能（pubsoft-backend-pro）本体以 MIT 发布。以下第三方公开作品的**知识与原则**
经蒸馏吸收进 `references/ui-rendering.md`，特此署名。蒸馏指原则性重写而非原文复制；
若未来引入原文片段，适用对应许可证条款。

## impeccable

- 来源：https://github.com/pbakaus/impeccable （Paul Bakaus）
- 许可证：Apache License 2.0
- 上游血脉：基于 Anthropic 的 frontend-design 技能
  （https://github.com/anthropics/skills/tree/main/skills/frontend-design，Apache-2.0）
- 吸收范围：反 slop 纪律（AI Slop 测试/DO-DON'T 维度表）、排版原则（模块化字阶/垂直节奏/
  流体排版适用边界）、色彩系统（OKLCH/着色中性色/60-30-10/对比度门槛/深色模式表面分层）、
  空间系统（4pt 基数/眯眼测试/语义 z-index/触控热区）、交互八态、认知负载八项清单与
  工作记忆 ≤4 法则、设计上下文收集协议（`.impeccable.md` 血脉——本技能对应物为
  `.design-context.md`）
- 排除范围：营销页肌肉、AI 媒体生成、非凡视觉特效（overdrive）——非本技能目标形态

Apache License 2.0 全文：http://www.apache.org/licenses/LICENSE-2.0

## PubSoft 社区实战产物

以下模式收割自 PubSoft 社区真实项目的设计产物（私有项目，经产物作者授权汇入；
按仓库无业务泄漏纪律**不具名**——只提炼通用模式，业务内容零带入）：

- **骨架三型槽位（LIST/DETAIL/FLOW）/ 状态色形文三重编码（圆方菱）/ 权限三级表达 /
  P0 交互模式表 / token 族结构** — 收割自某研发管理平台 UI 设计提案（30+ 管理页规模实证）
- **pixel-spec 五件套格式 / 量测校验表 / 未定项章节** — 收割自某基础设施运维控制台
  像素级规格系列
- **机械验收人审裁断模式（机器测量+人裁断意图性）** — 收割自上述控制台的
  pixel-diff 门禁实战
