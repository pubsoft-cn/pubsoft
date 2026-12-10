---
purpose: 组织私有标识符扫描的本地配置指南
audience: 运行 pre-push 验证的贡献者与维护者
owner: PubSoft 维护组
last-reviewed: 2026-12-10
---

# 内部标识符扫描

[English](internal-identifier-scanning.md) | **简体中文**

PubSoft 用两层机制扫描公开源码中的组织私有标识符：

- 编译期 `PUBSOFT002` analyzer 扫描源码与 additional files；
- `scripts/check-internal-identifiers.sh` 扫描 tracked files。

真实 token 清单**有意不进仓库**。CI 通过
`PUBSOFT_FORBIDDEN_PATTERNS` 与 `PUBSOFT_FORBIDDEN_PATTERNS_EXCLUDING_TESTS`
注入。两个值都是正则表达式；多个 token 用 `|` alternation。优先使用转义后的字面量加简单
alternation——shell gate 用 POSIX ERE，analyzer 用 .NET regex；避免引擎特定的 lookahead
或 backreference。

| 变量 | 作用范围 |
|---|---|
| `PUBSOFT_FORBIDDEN_PATTERNS` | 所有被扫描/tracked 文件 |
| `PUBSOFT_FORBIDDEN_PATTERNS_EXCLUDING_TESTS` | `tests/` 之外的 tracked 文件；用于测试确实需要作为 fixture 的值 |

## 本地配置

1. 可复制脱敏样例：

   ```bash
   cp docs/examples/pubsoft-forbidden-patterns.env.example .env.pubsoft-scan
   ```

   `.env.pubsoft-scan` 命中 gitignored `.env.*` 模式。把示例值替换为批准 secret store 中的组织私有清单；
   不要把真实标识符写进仓库、issue、可共享聊天记录或共享 shell history。

2. 验证前在当前 shell 加载：

   ```bash
   set -a
   . ./.env.pubsoft-scan
   set +a
   bash scripts/check-internal-identifiers.sh
   bash scripts/verify-before-push.sh
   ```

3. 一次性运行也可以直接内联注入：

   ```bash
   PUBSOFT_FORBIDDEN_PATTERNS='example-internal\.test|ExampleOrg' \
   PUBSOFT_FORBIDDEN_PATTERNS_EXCLUDING_TESTS='10\.10\.99\.99' \
   bash scripts/check-internal-identifiers.sh
   ```

shell 脚本本身有意 gitignore 且可选，因为组织可能会随私有扫描配置分发它；脚本不存在时，
`verify-before-push.sh` 会跳过本地 shell 扫描。变量未设置时扫描有意 no-op；CI 仍是权威门禁。测试 fixture 优先使用中性值；
只有确实需要真实形态时才放进 `PUBSOFT_FORBIDDEN_PATTERNS_EXCLUDING_TESTS`。
正则尽量收窄，并转义 regex metacharacter。
