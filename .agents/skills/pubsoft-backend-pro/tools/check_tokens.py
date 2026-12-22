#!/usr/bin/env python3
"""check_tokens.py — 设计令牌落地机械三验（验收家族成员）

表现层演进（换肤/设计系统对齐）场景的机械预言机，对应 ui-rendering.md 第八节 §4：
  1. TOKEN-MATCH      设计真源令牌值在实现 CSS 中逐字命中（同名同值，非同名不算）
  2. CLASS-COVERAGE   实现代码引用的 className 在 CSS 中有规则（grep 级，诚实标注）
  3. RESIDUE-ZERO     被替换的旧令牌值/色相在实现中归零（--residue 显式给定）

用法：
  python3 check_tokens.py --design <design.css|tokens.json|design-doc.html> --impl <css文件或目录>
      [--residue '#16a085,oklch(0.6 0.15 155)'] [--out evidence.json]

design 输入形态：
  .css/.html —— 抽取其中的 `--name: value` 自定义属性定义（html 取 <style> 全文）
  .json     —— {"--name": "value"} 扁平映射

退出码：任一 FAIL → 1；仅 REVIEW/PASS → 0。
诚实边界：grep/正则级抽取——calc() 嵌套/var() 链式解析不做，值比较是逐字串匹配；
多主题实现取 token 首定义（主主题）比对，暗色变体覆写不参与；选择器作用域不解析。
令牌值应先在两边规范化（去空白、小写化 hex）后比较。
"""
import json
import re
import sys
import time
from pathlib import Path

VAR_DEF_RE = re.compile(r"(--[A-Za-z0-9_-]+)\s*:\s*([^;{}]+);")
CLASS_USE_RE = re.compile(r'className\s*=\s*["`\']([^"`\']+)["`\']|class\s*=\s*["\']([^"\']+)["\']')
CSS_RULE_RE = re.compile(r"\.([A-Za-z0-9_-]+)\s*[,{]")


def normalize(value: str) -> str:
    v = re.sub(r"\s+", " ", value.strip().lower())
    # 逗号两侧空白归一——CSS 语义等价但书写风格不同（design `,` vs impl `, `）不应误报
    v = re.sub(r"\s*,\s*", ",", v)
    return v


def extract_tokens(text: str) -> dict:
    # 首定义优先：实现 CSS 常含暗色变体覆写（:root 先定义亮色, 后续 data-theme/media 覆写），
    # 与设计稿比对的是主主题值——取每个 token 的首次定义。grep 级近似, 不做选择器作用域解析。
    out = {}
    for m in VAR_DEF_RE.finditer(text):
        out.setdefault(m.group(1), normalize(m.group(2)))
    return out


def read_sources(path: Path):
    """返回 (combined_text, files[]) —— 目录则聚合 css/html/tsx/ts/jsx/js。"""
    if path.is_file():
        return path.read_text(encoding="utf-8", errors="ignore"), [path]
    texts, files = [], []
    for ext in ("*.css", "*.html", "*.tsx", "*.ts", "*.jsx", "*.js"):
        for f in sorted(path.rglob(ext)):
            if "node_modules" in f.parts or "dist" in f.parts:
                continue
            texts.append(f.read_text(encoding="utf-8", errors="ignore"))
            files.append(f)
    return "\n".join(texts), files


def main():
    args = sys.argv[1:]
    def opt(flag, dflt=None):
        return args[args.index(flag) + 1] if flag in args else dflt
    design_src, impl_src, out = opt("--design"), opt("--impl"), opt("--out")
    residue_arg = opt("--residue", "")
    if not design_src or not impl_src:
        print(__doc__)
        return 2

    # ---- 设计真源令牌 ----
    dp = Path(design_src)
    if dp.suffix == ".json":
        design_tokens = {k: normalize(v) for k, v in json.loads(dp.read_text(encoding="utf-8")).items()}
    else:
        design_tokens = extract_tokens(dp.read_text(encoding="utf-8", errors="ignore"))
    if not design_tokens:
        print(f"FAIL  设计真源中未抽取到任何 --token 定义: {design_src}")
        return 2

    # ---- 实现侧 ----
    impl_text, impl_files = read_sources(Path(impl_src))
    impl_tokens = extract_tokens(impl_text)

    checks = []
    # ① TOKEN-MATCH：设计令牌在实现中同名同值
    missing, mismatch, matched = [], [], []
    for name, dval in sorted(design_tokens.items()):
        if name not in impl_tokens:
            missing.append(name)
        elif impl_tokens[name] != dval:
            mismatch.append(f"{name}: design={dval!r} impl={impl_tokens[name]!r}")
        else:
            matched.append(name)
    total = len(design_tokens)
    if missing or mismatch:
        verdict = "FAIL"
    else:
        verdict = "PASS"
    checks.append({
        "check": "TOKEN-MATCH", "verdict": verdict,
        "detail": f"{len(matched)}/{total} 逐字命中" + (f"；缺失 {len(missing)}: {missing[:6]}" if missing else "")
                  + (f"；异值 {len(mismatch)}: {mismatch[:4]}" if mismatch else ""),
        "missing": missing, "mismatch": mismatch,
    })

    # ② CLASS-COVERAGE：代码引用类名在 CSS 有规则（grep 级）
    used = set()
    for m in CLASS_USE_RE.finditer(impl_text):
        raw = m.group(1) or m.group(2) or ""
        for cls in raw.split():
            if cls and re.fullmatch(r"[A-Za-z0-9_-]+", cls):
                used.add(cls)
    defined = set(CSS_RULE_RE.findall(impl_text))
    # 排除明显动态/框架类（tailwind/uno 风格冒号、状态前缀）
    dynamic = {c for c in used if ":" in c or c.startswith("is-")}
    hanging = sorted(c for c in (used - defined - dynamic) if len(c) > 1)
    verdict = "REVIEW" if hanging else "PASS"
    checks.append({
        "check": "CLASS-COVERAGE", "verdict": verdict,
        "detail": f"{len(used) - len(hanging) - len(dynamic)}/{len(used) - len(dynamic)} 静态类名有规则"
                  + (f"；悬挂 {len(hanging)}: {hanging[:8]}" if hanging else "")
                  + "（grep 级——动态拼接类名不在此验）",
        "hanging": hanging,
    })

    # ③ RESIDUE-ZERO：旧值残留归零
    residues = [r.strip().lower() for r in residue_arg.split(",") if r.strip()]
    if residues:
        hits = {r: impl_text.lower().count(r) for r in residues}
        leftover = {r: n for r, n in hits.items() if n > 0}
        verdict = "FAIL" if leftover else "PASS"
        checks.append({
            "check": "RESIDUE-ZERO", "verdict": verdict,
            "detail": "旧值残留归零" if not leftover else f"残留: {leftover}",
            "leftover": leftover,
        })
    else:
        checks.append({
            "check": "RESIDUE-ZERO", "verdict": "REVIEW",
            "detail": "未给 --residue——无基线旧值可扫；换肤场景应显式列出被替换色值/色相",
        })

    evidence = {
        "tool": "check_tokens.py", "ts": int(time.time()),
        "design": design_src, "impl": impl_src,
        "tokenCount": total, "implFileCount": len(impl_files),
        "checks": [{k: v for k, v in c.items() if k in ("check", "verdict", "detail")} for c in checks],
        "details": checks,
    }
    fails = sum(1 for c in checks if c["verdict"] == "FAIL")
    print(f"check_tokens: {design_src} × {impl_src}")
    for c in checks:
        mark = {"PASS": "✅", "FAIL": "❌", "REVIEW": "🟡"}[c["verdict"]]
        print(f"  {mark} {c['check']:<16} {c['detail'][:110]}")
    print(f"  ── pass {sum(1 for c in checks if c['verdict']=='PASS')} / fail {fails} / "
          f"review {sum(1 for c in checks if c['verdict']=='REVIEW')}")
    if out:
        Path(out).write_text(json.dumps(evidence, ensure_ascii=False, indent=2))
        print(f"  evidence → {out}")
    return 1 if fails else 0


if __name__ == "__main__":
    sys.exit(main())
