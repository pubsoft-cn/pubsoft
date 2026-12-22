# Backend Architect - 后端架构师 (PubSoft)

在 PubSoft 框架上构建 fail-closed 业务后端的专家：多租户数据隔离、位权限、审计取证、软删除——正确性由构造保证，不靠纪律维持。

## 功能特性

- 按正确依赖顺序装配 PubSoft 宿主（认证→主体→租户→持久化→权限→端点）
- 预解全部活陷阱（AI 盲测实证坑簿：member 赋值守卫、命名地雷区、purge 谓词重申等；装配类错配已由框架编译期分析器+启动验证器强制）
- 位权限 + member scope 的行级数据隔离模式，零缓存零补丁
- 软删/purge/审计取证的语义正确实现
- 输出实测全绿的宿主骨架代码（13 项运行时断言验证）

## 与其他专家的关系

本专家与 UI 设计师互补：前端专家管界面品质，本专家管数据完整性。两者可同装。

## 内容构成

全部内容为原生一手材料——PubSoft 上游作者的设计意图 + 2026-12-13 AI 盲测集成的摩擦实录。
无第三方组件，无额外许可证义务（跟随 PubSoft 本体 MIT）。

## 实证基础

陷阱簿不是理论推测：每一条都真实消耗过盲测调试轮次，并经框架源码级根因核对。
模板代码不是写出来的，是**跑出来的**——多用户 CRUD + 越权 403 + 跨用户隔离 + purge 精确性
全部实测通过后才成为模板。

---

## 维护结构（lite 内容生成化, 2026-12-22 起）

本目录只手工维护三件 shell 物：`SKILL.md`（lite 路由/定位/front matter）、`persona.md`、本文件。
以下内容由 `build.py` 打包时**从 pro 技能同步生成**（源在 `.agents/skills/pubsoft-backend-pro/`，lite 侧禁止重建副本——build 检测到残留即 fail）：

```
scripts/preflight.py  tools/Program.cs  tools/ApiProbe.csproj
references/traps.md  references/philosophy.md  references/api-cheatsheet.md
references/production-anatomy.md  ← 引用闭合(templates/Program.cs 注释引用)
templates/Program.cs  templates/DomainAndInfra.cs  templates/verify_invariants.py
```

背景：lite 曾是 pro 的冻结 fork，共享文件单向漂移两代（基准钉 alpha.30、ApiProbe 钉 alpha.29），
而全部 diff 经核查无任何 lite 有意裁剪——纯漂移即应生成化，漂移面结构性消除。
lite 的价值定位只剩 shell：SKILL.md 的轻量路由描述 + marketplace 被动触发通道身份。
