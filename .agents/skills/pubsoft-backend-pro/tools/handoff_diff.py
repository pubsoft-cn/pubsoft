#!/usr/bin/env python3
"""handoff_diff.py — api↔ui 机械 diff（验收家族成员）

从建好的 UI/原型反向抽取 ui-facts（引用的端点/mock 字段名），与 apihandoff 机器抽取的
api-facts.json 机械比对。同一脑写的前端又怎样——字段拼错/枚举过期/少一个操作绝大多数
是机械错误，机械 diff 抓机械错误不需要第二个人格。

三类判决：
  ENDPOINT-PHANTOM   UI 引用了 facts 里不存在的端点         → FAIL（幻觉或漂移）
  ENDPOINT-COVERAGE  facts 端点在 UI 中零引用               → REVIEW（未建 UI 或合理闲置，人审裁断）
  FIELD-PHANTOM      UI mock 键在 schema 中无对应（有 schema 时）→ REVIEW（派生/ join 字段合法存在）

用法：
  python handoff_diff.py --facts api-facts.json prototype.html [--out evidence.json]
  python handoff_diff.py --facts api-facts.json ./web-src/

baseURL 伪阳性豁免：裸 `/api` 前缀非端点, 不计入 phantom(axios baseURL 类配置误报)。
诚实边界：grep 级抽取——模板字符串/拼接 url/计算字段名抽不全，漏报可能；
本工具的设计目标是**抓住的每个 FAIL 都是真问题**（精确率优先），覆盖率由人审补。
"""
import json
import re
import sys
import time
from pathlib import Path

# UI 中的端点字符串：引号包裹、以 / 开头、含至少一段字母路径
ENDPOINT_RE = re.compile(r"""['"`]((?:/api)?/[\w\-]+(?:/[\w\-.$\{\}]+)*)['"`]""")
# mock 对象键：{ key: 或 , key:（排除引号键与关键字）
OBJ_KEY_RE = re.compile(r"[{,]\s*([a-zA-Z_][\w]*)\s*:")
JS_KEYWORDS = {
    "if", "else", "return", "const", "let", "var", "function", "new", "true", "false",
    "null", "undefined", "type", "key", "id", "index", "length", "name", "value", "data",
    "method", "headers", "body", "mode", "cache", "then", "catch", "map", "filter", "forEach",
    "class", "style", "href", "src", "alt", "rel", "html", "text", "label", "for", "role",
    # UI 本地标识符（非 API 字段）——clinic-v1c 钻实证: TypeScript 参数标注被误判为 schema key
    "values", "token",
}


def canon(path: str) -> str:
    """路径归一化：参数段/数字段/模板段全部归一为 {}。"""
    segs = []
    for s in path.split("/"):
        if not s:
            continue
        if (s.startswith("{") or s.startswith("${") or s.isdigit()
                or re.fullmatch(r"[0-9a-fA-F-]{8,}", s) or re.fullmatch(r"\d+", s)):
            segs.append("{}")
        else:
            segs.append(s)
    return "/" + "/".join(segs)


def extract_facts(facts_path: str) -> tuple[set[str], dict[str, set[str]], dict]:
    d = json.load(open(facts_path, encoding="utf-8"))
    endpoints, schemas = set(), {}
    schemas["parameters"] = set()
    for op in d.get("operations", []):
        http = op.get("http") or {}
        if http.get("path"):
            endpoints.add(canon(http["path"]))
        # wire 参数名是合法 schema key——clinic-v1c 钻实证: UI 引用查询参数被误报 phantom
        for parameter in ((op.get("input") or {}).get("parameters") or []):
            wire = parameter.get("wireName")
            if wire:
                schemas["parameters"].add(wire)
    types = d.get("types") or {}
    if isinstance(types, dict):
        for tname, tdef in types.items():
            if isinstance(tdef, dict):
                props = tdef.get("properties") or tdef.get("fields") or {}
                if isinstance(props, dict):
                    schemas[tname] = set(props.keys())
                elif isinstance(props, list):
                    schemas[tname] = {p.get("name") for p in props if isinstance(p, dict) and p.get("name")}
    return endpoints, schemas, d


def extract_ui(text: str) -> tuple[set[str], set[str], dict]:
    raw_eps, fields = set(), set()
    for m in ENDPOINT_RE.finditer(text):
        p = m.group(1)
        if re.search(r"\.\w{2,4}$", p):  # 排除 /assets/x.png 这类资源
            continue
        raw_eps.add(p)
    eps = {canon(p) for p in raw_eps if (p.startswith("/api") or "/api/" in p) and canon(p) not in ("/api", "/api/")}
    for m in OBJ_KEY_RE.finditer(text):
        k = m.group(1)
        if k not in JS_KEYWORDS and len(k) > 1:
            fields.add(k)
    return eps, fields, {"rawEndpoints": sorted(raw_eps)}


def read_subject(path: Path) -> tuple[str, list[str]]:
    if path.is_dir():
        chunks, names = [], []
        for ext in ("*.html", "*.js", "*.vue", "*.ts", "*.tsx", "*.jsx"):
            for f in sorted(path.rglob(ext)):
                if "node_modules" in f.parts or ".git" in f.parts or "dist" in f.parts:
                    continue
                chunks.append(f.read_text(encoding="utf-8", errors="ignore"))
                names.append(str(f.relative_to(path)))
        return "\n".join(chunks), names
    return path.read_text(encoding="utf-8", errors="ignore"), [str(path)]


def main() -> int:
    args = sys.argv[1:]
    facts_path = None
    subject = None
    out_path = None
    i = 0
    while i < len(args):
        if args[i] == "--facts" and i + 1 < len(args):
            facts_path = args[i + 1]
            i += 2
        elif args[i] == "--out" and i + 1 < len(args):
            out_path = args[i + 1]
            i += 2
        elif not args[i].startswith("--"):
            subject = args[i]
            i += 1
        else:
            i += 1
    if not facts_path or not subject:
        print(__doc__)
        return 2

    fact_eps, schemas, facts_doc = extract_facts(facts_path)
    text, files = read_subject(Path(subject))
    ui_eps, ui_fields, meta = extract_ui(text)

    rows = []
    phantom = sorted(ui_eps - fact_eps)
    rows.append({
        "id": "ENDPOINT-PHANTOM",
        "status": "FAIL" if phantom else "PASS",
        "measured": (f"{len(phantom)} 个 UI 引用端点在 facts 中不存在: {', '.join(phantom[:8])}"
                     if phantom else f"UI 引用 {len(ui_eps)} 个端点全部在 facts 中"),
        "adjudication": "",
    })
    # dev/基础设施端点合法地永不出现在 UI——从覆盖率分母剔除，减少裁断噪音
    ui_surface = sorted(e for e in fact_eps if not e.startswith("/dev/") and not e.startswith("/docs/"))
    uncovered = sorted(set(ui_surface) - ui_eps)
    rows.append({
        "id": "ENDPOINT-COVERAGE",
        "status": "REVIEW" if uncovered else "PASS",
        "measured": (f"{len(uncovered)}/{len(ui_surface)} 业务端点 UI 零引用: {', '.join(uncovered[:8])}"
                     f"——未建 UI 还是合理闲置？（dev/docs 基础设施端点已剔出分母）"
                     if uncovered else "facts 业务端点全部有 UI 引用"),
        "adjudication": "",
    })
    if schemas:
        all_fact_fields = set().union(*schemas.values())
        camel = {f[:1].lower() + f[1:] for f in all_fact_fields}
        known = all_fact_fields | camel
        phantom_fields = sorted(f for f in ui_fields if f not in known and not f.startswith("is"))
        rows.append({
            "id": "FIELD-PHANTOM",
            "status": "REVIEW" if phantom_fields else "PASS",
            "measured": (f"{len(phantom_fields)} 个 UI 键在 schema 无对应（派生/join/显示字段可能合法）: "
                         f"{', '.join(phantom_fields[:12])}" if phantom_fields
                         else "UI 字段键全部可在 schema 找到对应"),
            "adjudication": "",
        })
    else:
        rows.append({
            "id": "FIELD-PHANTOM",
            "status": "REVIEW",
            "measured": "facts 无类型 schema（minimal API 宿主？见 upstream-intake 交接棒厚度节）"
                        "——字段级 diff 不可用，端点级 diff 仍有效",
            "adjudication": "",
        })

    summary = {
        "pass": sum(1 for r in rows if r["status"] == "PASS"),
        "fail": sum(1 for r in rows if r["status"] == "FAIL"),
        "review": sum(1 for r in rows if r["status"] == "REVIEW"),
    }
    evidence = {
        "tool": "handoff-diff", "version": "1", "subject": subject,
        "facts": facts_path, "files": files,
        "timestamp": time.strftime("%Y-%m-%dT%H:%M:%S%z"),
        "rows": rows, "summary": summary,
        "extracted": {"uiEndpoints": sorted(ui_eps), "factEndpoints": sorted(fact_eps),
                      "uiFieldCount": len(ui_fields)},
    }

    icon = {"PASS": "✅", "FAIL": "❌", "REVIEW": "🟡"}
    print(f"handoff-diff: {subject} × {facts_path}")
    for r in rows:
        print(f"  {icon[r['status']]} {r['id']:<22} {r['measured']}")
    print(f"  ── pass {summary['pass']} / fail {summary['fail']} / review {summary['review']}"
          f"（FAIL=机械终局；REVIEW 需人审裁断落字）")

    if out_path:
        Path(out_path).write_text(json.dumps(evidence, ensure_ascii=False, indent=2), encoding="utf-8")
        print(f"  evidence → {out_path}")
    return 1 if summary["fail"] else 0


if __name__ == "__main__":
    sys.exit(main())
