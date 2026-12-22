#!/usr/bin/env python3
"""check-prototype.py — 渲染纪律机械五验（验收家族成员）

对高保真原型/管理台 HTML（单文件或目录）执行 grep 级五验：
  1. MOCK-CONCENTRATION  mock 数据是否集中（数据数组字面量散落度）
  2. ENUM-COVERAGE       给定枚举值是否全部出现（--enum status:draft,active,closed 可重复）
  3. ROLE-SWITCHER       角色切换器是否存在
  4. MATRIX-PRESENT      状态×操作矩阵是否落字
  5. SPEC-WEASEL-WORDS   规格废词扫描（pixel-spec/原型内联文案）

输出：统一证据 json（验收家族格式, acceptance.md 第四节）+ 人读 stdout。
退出码：任一 FAIL → 1；仅 REVIEW/PASS → 0（REVIEW 需人审裁断，不阻塞）。

用法：
  python check-prototype.py prototype.html [--enum status:draft,active,closed] [--out evidence.json]
  python check-prototype.py ./prototype-dir/ [--contrast text-1:canvas:4.5]

  --enum     field:v1,v2,v3  枚举值全覆盖验证（可重复）
  --contrast fgToken:bgToken:minRatio  对比度实测（可重复；token 为 CSS 自定义属性名,
                                       全主题变体取最差配比;hex/rgb/oklch 字面量）
"""
import json
import re
import sys
import time
from pathlib import Path

# ── 对比度实测（token 模式）──
# 支持 #rgb/#rrggbb、rgb()、oklch() 三色值形态；token 经 CSS 自定义属性解析。

def _linearize(c: float) -> float:
    return c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4


def parse_color(value: str):
    """解析色值为线性 RGB 三元组；不支持的形态返回 None。"""
    import math
    v = value.strip().lower()
    m = re.fullmatch(r"#([0-9a-f]{3}|[0-9a-f]{6})", v)
    if m:
        h = m.group(1)
        if len(h) == 3:
            h = "".join(c * 2 for c in h)
        r, g, b = (int(h[i:i + 2], 16) / 255 for i in (0, 2, 4))
        return (_linearize(r), _linearize(g), _linearize(b))
    m = re.fullmatch(r"rgb\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*\)", v)
    if m:
        r, g, b = (int(m.group(i)) / 255 for i in (1, 2, 3))
        return (_linearize(r), _linearize(g), _linearize(b))
    m = re.fullmatch(r"oklch\(\s*([\d.]+)%?\s+([\d.]+)\s+([\d.]+)\s*\)", v)
    if m:
        L = float(m.group(1))
        if L > 1.0:
            L /= 100.0  # 百分数与 0-1 两种写法兼容
        C, H = float(m.group(2)), math.radians(float(m.group(3)))
        a, b = C * math.cos(H), C * math.sin(H)
        l_ = L + 0.3963377774 * a + 0.2158037573 * b
        m_ = L - 0.1055613458 * a - 0.0638541729 * b
        s_ = L - 0.0894841775 * a - 1.2914855480 * b
        l3, m3, s3 = l_ ** 3, m_ ** 3, s_ ** 3
        r = +4.0767416621 * l3 - 3.3077115913 * m3 + 0.2309699292 * s3
        g = -1.2684380046 * l3 + 2.6097574011 * m3 - 0.3413193965 * s3
        b2 = -0.0041960863 * l3 - 0.7034186147 * m3 + 1.7076147010 * s3
        return (r, g, b2)  # oklch 直出线性 RGB
    return None


def luminance(lrgb) -> float:
    r, g, b = lrgb
    return 0.2126 * r + 0.7152 * g + 0.0722 * b


def contrast_ratio(fg, bg) -> float:
    l1, l2 = luminance(fg), luminance(bg)
    hi, lo = max(l1, l2), min(l1, l2)
    return (hi + 0.05) / (lo + 0.05)


def resolve_theme_pairs(text: str) -> list[dict[str, str]]:
    """按规则块分组提取 token 定义——跨主题交叉配对是语义 nonsense（light 文配 dark 底
    永远不达标的假阳性）。返回若干主题块，每块为 {token: value} 字典；
    同块内 fg/bg 都齐才构成可测配对。"""
    blocks: list[dict[str, str]] = []
    # 抓取 selector { body } 块（不处理嵌套——@media 内层块由扁平化近似覆盖）
    for m in re.finditer(r"([^{}]+)\{([^{}]*)\}", text):
        body = m.group(2)
        tokens: dict[str, str] = {}
        for tm in re.finditer(r"(--[\w-]+)\s*:\s*([^;}]+?)\s*;", body):
            val = tm.group(2).strip()
            if re.fullmatch(r"(#[0-9a-fA-F]{3,6}|rgb\([^)]+\)|oklch\([^)]+\))", val):
                tokens[tm.group(1)] = val
        if tokens:
            blocks.append(tokens)
    return blocks


def evaluate_contrast_in_blocks(blocks: list[dict[str, str]], fg_tok: str, bg_tok: str):
    """逐主题块评估 fg-on-bg 配对；返回 (最差配比, 配对色值, 测了几个块)。"""
    worst, worst_pair, measured = 999.0, None, 0
    for blk in blocks:
        fv, bv = blk.get(fg_tok), blk.get(bg_tok)
        if not fv or not bv:
            continue
        fc, bc = parse_color(fv), parse_color(bv)
        if fc and bc:
            r = contrast_ratio(fc, bc)
            measured += 1
            if r < worst:
                worst, worst_pair = r, (fv, bv)
    return worst, worst_pair, measured


def check_contrast(text: str, specs: list[tuple[str, str, float]]) -> list[dict]:
    rows = []
    blocks = resolve_theme_pairs(text)
    for fg_tok, bg_tok, need in specs:
        fg_name = fg_tok if fg_tok.startswith("--") else "--" + fg_tok
        bg_name = bg_tok if bg_tok.startswith("--") else "--" + bg_tok
        worst, worst_pair, measured = evaluate_contrast_in_blocks(blocks, fg_name, bg_name)
        if measured == 0:
            fg_seen = any(fg_name in b for b in blocks)
            bg_seen = any(bg_name in b for b in blocks)
            rows.append({
                "id": f"CONTRAST:{fg_tok}-on-{bg_tok}", "status": "REVIEW",
                "measured": (f"无可测主题块（fg {'有' if fg_seen else '无'}定义/"
                             f"bg {'有' if bg_seen else '无'}定义）——两 token 须同块成对出现;"
                             "var() 间接引用或异文件定义需人工核对"),
                "adjudication": "",
            })
            continue
        ok = worst >= need
        rows.append({
            "id": f"CONTRAST:{fg_tok}-on-{bg_tok}",
            "status": "PASS" if ok else "FAIL",
            "measured": f"最差配比 {worst:.2f}:1（要求 {need}:1，测了 {measured} 个主题块）"
                        f"@ {worst_pair[0]} on {worst_pair[1]}"
                        + ("，AA 达标" if ok else "——不达 AA"),
            "adjudication": "",
        })
    return rows


WEASEL_WORDS = [
    "过渡自然", "适当留白", "合理布局", "简约大方", "美观大方", "简洁美观",
    "配色和谐", "层次分明且美观", "user-friendly", "seamless", "beautiful",
    "modern and clean", "it looks good", "看起来不错", "效果较好",
]

# 数据数组字面量：const X = [{ 或 let/var/= [{（对象数组是 mock 的典型形态）
DATA_ARRAY_RE = re.compile(r"(?:const|let|var)\s+(\w+)\s*=\s*\[\s*\{")
ROLE_PATTERNS = re.compile(
    r"role[-_]?switcher|switchRole|currentRole|activeRole|角色切换|切换角色|viewAs|view-as"
    r"|切换身份|身份切换|switchIdentity|switch[-_]?user|user[-_]?switch|currentUser"
    r"|persona[-_]?switch|impersonat",
    re.I,
)
MATRIX_PATTERNS = re.compile(
    r"状态\s*[×xX]\s*操作|状态×操作|state[-_ ]?operation[-_ ]?matrix|STATE_MATRIX|状态矩阵",
    re.I,
)


def read_subject(path: Path) -> tuple[str, list[str]]:
    """返回 (合并文本, 文件清单)。目录则合并全部 html/js/vue/tsx 文本。"""
    if path.is_dir():
        chunks, names = [], []
        for ext in ("*.html", "*.js", "*.vue", "*.ts", "*.tsx", "*.jsx"):
            for f in sorted(path.rglob(ext)):
                if "node_modules" in f.parts or ".git" in f.parts:
                    continue
                chunks.append(f.read_text(encoding="utf-8", errors="ignore"))
                names.append(str(f.relative_to(path)))
        return "\n".join(chunks), names
    return path.read_text(encoding="utf-8", errors="ignore"), [str(path)]


def check_mock_concentration(text: str) -> dict:
    arrays = DATA_ARRAY_RE.findall(text)
    if not arrays:
        return {
            "id": "MOCK-CONCENTRATION", "status": "REVIEW",
            "measured": "未发现对象数组字面量——数据可能走真实 API（则本项不适用）或形态非常规",
            "adjudication": "",
        }
    # 集中度启发：同名前缀聚集（mock/MOCK/Mock）或单一区块
    mock_prefixed = [a for a in arrays if re.match(r"(?i)^(mock|fake|demo|sample)", a)]
    ratio = len(mock_prefixed) / len(arrays)
    if ratio >= 0.8 or len(arrays) == 1:
        why = "单一数据源天然集中" if len(arrays) == 1 else f"{len(mock_prefixed)}/{len(arrays)} mock 前缀命名（{ratio:.0%}）"
        return {
            "id": "MOCK-CONCENTRATION", "status": "PASS",
            "measured": f"{len(arrays)} 个数据数组——{why}",
            "adjudication": "",
        }
    return {
        "id": "MOCK-CONCENTRATION", "status": "FAIL",
        "measured": f"{len(arrays)} 个数据数组散落且仅 {len(mock_prefixed)} 个 mock 前缀命名（{ratio:.0%}）——"
                    f"数组: {', '.join(arrays[:12])}",
        "adjudication": "",
    }


def check_enum_coverage(text: str, enums: dict[str, list[str]]) -> list[dict]:
    rows = []
    for field, values in enums.items():
        missing = [v for v in values if v not in text]
        status = "PASS" if not missing else "FAIL"
        rows.append({
            "id": f"ENUM-COVERAGE:{field}", "status": status,
            "measured": f"{len(values) - len(missing)}/{len(values)} 出现"
                        + (f"；缺失: {', '.join(missing)}" if missing else "，全覆盖（含异常态/终态）"),
            "adjudication": "",
        })
    if not rows:
        rows.append({
            "id": "ENUM-COVERAGE", "status": "REVIEW",
            "measured": "未提供 --enum 参数，枚举覆盖未验——状态机枚举应逐个值参数化验证",
            "adjudication": "",
        })
    return rows


def check_role_switcher(text: str) -> dict:
    m = ROLE_PATTERNS.search(text)
    return {
        "id": "ROLE-SWITCHER",
        "status": "PASS" if m else "REVIEW",
        "measured": (f"发现角色切换机制（{m.group(0)!r}）" if m else
                     "未发现角色切换器特征——若需求含多角色权限差异，这是缺失；单角色系统裁断为不适用"),
        "adjudication": "",
    }


def check_matrix(text: str) -> dict:
    m = MATRIX_PATTERNS.search(text)
    return {
        "id": "MATRIX-PRESENT",
        "status": "PASS" if m else "FAIL",
        "measured": (f"状态×操作矩阵已落字（{m.group(0)!r}）" if m else
                     "未发现状态×操作矩阵落字——什么状态下什么角色能点什么是规格的一部分，不是渲染时的即兴"),
        "adjudication": "",
    }


def check_weasel(text: str) -> dict:
    hits = []
    for w in WEASEL_WORDS:
        for m in re.finditer(re.escape(w), text, re.I):
            line = text[:m.start()].count("\n") + 1
            hits.append(f"{w!r}@line{line}")
    return {
        "id": "SPEC-WEASEL-WORDS",
        "status": "FAIL" if hits else "PASS",
        "measured": (f"规格废词 {len(hits)} 处: {', '.join(hits[:10])}——数值或未定项，没有第三态"
                     if hits else "无规格废词"),
        "adjudication": "",
    }


# 选择即行为律（design-system-default 二·七）：camelCase selectedXxx 键带非空字符串字面初值
# = 预制选中态。豁免场景（会话恢复）是动态加载不是硬编码字面量，故字面量命中即违例。
PREFAB_SELECTED = re.compile(r"\bselected[A-Z][A-Za-z0-9]*\s*:\s*['\"][^'\"]")


def check_prefab_selection(text: str) -> dict:
    hits = []
    for m in PREFAB_SELECTED.finditer(text):
        line = text[:m.start()].count("\n") + 1
        hits.append(f"{m.group(0)[:40]!r}@line{line}")
    return {
        "id": "SELECTION-PREFABRICATED",
        "status": "FAIL" if hits else "PASS",
        "measured": (f"预制选中态 {len(hits)} 处: {', '.join(hits[:6])}——选中态是用户意图镜像,"
                     "初始态必须是未选择真空态（选择即行为律,二·七）"
                     if hits else "无预制选中态——初始为真空态"),
        "adjudication": "",
    }


def main() -> int:
    args = sys.argv[1:]
    if not args or args[0] in ("-h", "--help"):
        print(__doc__)
        return 2
    subject = Path(args[0])
    enums: dict[str, list[str]] = {}
    contrast_specs: list[tuple[str, str, float]] = []
    out_path = None
    i = 1
    while i < len(args):
        if args[i] == "--enum" and i + 1 < len(args):
            field, _, values = args[i + 1].partition(":")
            enums[field] = [v.strip() for v in values.split(",") if v.strip()]
            i += 2
        elif args[i] == "--contrast" and i + 1 < len(args):
            parts = args[i + 1].split(":")
            if len(parts) == 3:
                try:
                    contrast_specs.append((parts[0], parts[1], float(parts[2])))
                except ValueError:
                    pass
            i += 2
        elif args[i] == "--out" and i + 1 < len(args):
            out_path = args[i + 1]
            i += 2
        else:
            i += 1

    if not subject.exists():
        print(f"subject not found: {subject}", file=sys.stderr)
        return 2

    text, files = read_subject(subject)
    rows = [check_mock_concentration(text)]
    rows.extend(check_enum_coverage(text, enums))
    rows.extend([check_role_switcher(text), check_matrix(text), check_weasel(text), check_prefab_selection(text)])
    rows.extend(check_contrast(text, contrast_specs))

    summary = {
        "pass": sum(1 for r in rows if r["status"] == "PASS"),
        "fail": sum(1 for r in rows if r["status"] == "FAIL"),
        "review": sum(1 for r in rows if r["status"] == "REVIEW"),
    }
    evidence = {
        "tool": "check-prototype", "version": "1", "subject": str(subject),
        "files": files, "timestamp": time.strftime("%Y-%m-%dT%H:%M:%S%z"),
        "rows": rows, "summary": summary,
    }

    icon = {"PASS": "✅", "FAIL": "❌", "REVIEW": "🟡"}
    print(f"check-prototype: {subject}")
    for r in rows:
        print(f"  {icon[r['status']]} {r['id']:<28} {r['measured']}")
    print(f"  ── pass {summary['pass']} / fail {summary['fail']} / review {summary['review']}"
          f"（REVIEW 项需人审裁断落字进 adjudication）")

    if out_path:
        Path(out_path).write_text(json.dumps(evidence, ensure_ascii=False, indent=2), encoding="utf-8")
        print(f"  evidence → {out_path}")
    return 1 if summary["fail"] else 0


if __name__ == "__main__":
    sys.exit(main())
