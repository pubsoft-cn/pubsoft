#!/usr/bin/env python3
"""Assemble WorkBuddy expert+skill zips for validation.

Content sources: pro skill lives in .agents/skills/pubsoft-backend-pro/ (the repo's
single open-standard skill — full-spectrum since 0.2.0: correct assembly absorbed
the retired lite expert's proven tooling and trap knowledge); lite skill is a
wb-channel-only asset in packaging/wb-experts/content/lite-skill/. This script
overlays wb-specific frontmatter. Expert personas live in packaging/wb-experts/.

Artifact model (wb-native, per platform mechanism research):
- Expert zips are SELF-CONTAINED: the bundled skill ships inside the expert package
  at skills/<skill-name>/ and is declared in plugin.json's "skills" field — summoning
  the expert auto-enables its skill, no manual binding step.
- plugin.json lives at <expert>/.codebuddy-plugin/plugin.json (canonical location;
  .workbuddy-plugin/ is the compatible alternative — root-level is NOT documented).
- The lite EXPERT persona (小开) is retired: PubSoft is professional-grade and its
  correctness discipline has no simplified form — the lite positioning was a category
  error, and the lightweight-backend lane in wb is already served first-party by the
  official CloudBase experts. The standalone lite SKILL zip is kept for the skill
  marketplace channel (passive auto-triggering); its content remains valid assembly
  knowledge and its upgrade path now points at the full-spectrum pro expert.

Output: dist/wb/*.zip (2 artifacts). Validation: structure, YAML pitfalls, 3MB cap,
required plugin.json fields, declared-skill presence.
"""
import json
import re
import shutil
import sys
import tempfile
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "dist" / "wb"

EXCLUDED_SKILL_FILES = {"persona.md", "PACKAGE-NOTES.md"}  # wb-marketplace scaffolding, not skill content
EXCLUDED_SKILL_DIRS = {"__pycache__", "selfcheck-evidence"}  # python residue + run-evidence must never ship in packages
EXCLUDED_SKILL_SUFFIXES = {".pyc"}


def plugin_json(name: str, desc_en: str, agent: str, display_en: str, display_zh: str,
                prof_en: str, prof_zh: str, desc_zh: str, init_zh: str, init_en: str,
                tags: list, prompts: list, skills: list, version: str) -> str:
    return json.dumps({
        "name": name,
        "version": version,
        "description": desc_en,
        "author": {"name": "PubSoft Contributors", "email": "pubsoft@gmail.com"},
        "license": "MIT",
        "agents": [f"./agents/{agent}.md"],
        "skills": [f"./skills/{s}" for s in skills],
        "expertType": "agent",
        "agentName": agent,
        "displayName": {"en": display_en, "zh": display_zh},
        "profession": {"en": prof_en, "zh": prof_zh},
        "displayDescription": {"en": desc_en, "zh": desc_zh},
        "avatar": "avatars/expert.png",
        "categoryId": "02-Engineering",
        "defaultInitPrompt": {"zh": init_zh, "en": init_en},
        "plugin": name,
        "tags": [{"en": t[0], "zh": t[1]} for t in tags],
        "quickPrompts": [{"en": p[0], "zh": p[1]} for p in prompts],
        # 兼容性是数据不是版本体操(Helm appVersion 教训): 版本号答"第几版", 此字段答"配哪个框架"。
        # 证词语义(WordPress tested-up-to 教训): 填的是实际验证基准不是意图目标——
        # 与 preflight 运行时断言同源, 防止"声明兼容但从未验证"的静默撒谎。
        "pubsoftBaseline": SKILL_BASELINE_FULL,
    }, ensure_ascii=False, indent=2)


def skill_entries(src: Path, overlay: dict):
    """Yield (relative_path, bytes) for a skill source tree with wb frontmatter overlaid."""
    for f in sorted(src.rglob("*")):
        if not f.is_file() or f.name in EXCLUDED_SKILL_FILES:
            continue
        if any(part in EXCLUDED_SKILL_DIRS for part in f.parts) or f.suffix in EXCLUDED_SKILL_SUFFIXES:
            continue
        rel = f.relative_to(src)
        data = f.read_bytes()
        if rel.name == "SKILL.md":
            text = data.decode("utf-8")
            fm = re.search(r"^(---\n)(.*?)(\n---)", text, re.S)
            body = fm.group(2)
            for key, value in overlay.items():
                if re.search(rf"^{key}:", body, re.M):
                    body = re.sub(rf"^{key}:.*$", f"{key}: {value}", body, flags=re.M)
                else:
                    body += f"\n{key}: {value}"
            data = (fm.group(1) + body + fm.group(3) + text[fm.end():]).encode("utf-8")
        yield rel, data


def write_skill_zip(name: str, src: Path, overlay: dict, out: Path):
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
        for rel, data in skill_entries(src, overlay):
            if len(rel.parts) > 2:
                raise SystemExit(f"standalone skill source has >2-level path: {rel}")
            z.writestr(f"{name}/{rel}", data)


def write_expert_zip(out: Path, expert: str, pj: str, agent_md: Path, agent_name: str,
                     avatar: Path, skill_name: str, skill_src: Path, skill_overlay: dict):
    """Self-contained expert package: <expert>/ top folder with bundled skill inside."""
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
        z.writestr(f"{expert}/.codebuddy-plugin/plugin.json", pj)
        z.writestr(f"{expert}/agents/{agent_name}.md", agent_md.read_bytes())
        z.writestr(f"{expert}/avatars/expert.png", avatar.read_bytes())
        for rel, data in skill_entries(skill_src, skill_overlay):
            z.writestr(f"{expert}/skills/{skill_name}/{rel}", data)


def validate_frontmatter(head: str, problems: list, where: str):
    fm = re.search(r"^---\n(.*?)\n---", head, re.S)
    if not fm:
        problems.append(f"{where}: no frontmatter")
        return
    body = fm.group(1)
    for field in ["name", "display_name", "display_name_en", "description",
                  "description_zh", "description_en", "version", "author"]:
        if not re.search(rf"^{field}:", body, re.M):
            problems.append(f"{where}: frontmatter missing {field}")
    if re.search(r"[“”]", body):
        problems.append(f"{where}: chinese quotes in frontmatter")


def validate_zip(zpath: Path, kind: str) -> list[str]:
    problems = []
    size = zpath.stat().st_size
    if size > 3 * 1024 * 1024:
        problems.append(f"size {size} exceeds 3MB")
    with zipfile.ZipFile(zpath) as z:
        names = z.namelist()
        if kind == "skill":
            for n in names:
                depth = len([p for p in n.split("/") if p])
                if depth > 3 + 1:
                    problems.append(f"deep path {n}")
            skill_md = [n for n in names if n.endswith("SKILL.md")]
            if not skill_md:
                problems.append("missing SKILL.md")
            for n in skill_md:
                validate_frontmatter(z.read(n).decode("utf-8")[:3000], problems, n)
        else:
            pj_paths = [n for n in names if n.endswith(".codebuddy-plugin/plugin.json")]
            if not pj_paths:
                problems.append("missing .codebuddy-plugin/plugin.json")
            else:
                pj = json.loads(z.read(pj_paths[0]).decode("utf-8"))
                for field in ["name", "version", "description", "expertType", "agentName",
                              "displayName", "profession", "displayDescription", "categoryId",
                              "defaultInitPrompt", "tags", "quickPrompts", "plugin", "skills"]:
                    if field not in pj:
                        problems.append(f"plugin.json missing {field}")
                if len(pj.get("tags", [])) != 3:
                    problems.append("tags must be exactly 3")
                if len(pj.get("quickPrompts", [])) != 3:
                    problems.append("quickPrompts must be exactly 3")
                if pj.get("defaultInitPrompt", {}).get("zh") != (pj.get("quickPrompts", [{}])[0].get("zh") if pj.get("quickPrompts") else None):
                    problems.append("defaultInitPrompt.zh must equal quickPrompts[0].zh")
                expert_root = pj_paths[0].split("/")[0]
                if not any(n.startswith(f"{expert_root}/agents/") and n.endswith(".md") for n in names):
                    problems.append("missing agents/*.md")
                if not any(n.startswith(f"{expert_root}/avatars/") for n in names):
                    problems.append("missing avatars/")
                for decl in pj.get("skills", []):
                    skill_dir = decl.removeprefix("./")
                    md = f"{expert_root}/{skill_dir}/SKILL.md"
                    if md not in names:
                        problems.append(f"declared skill {decl} has no SKILL.md in package")
                    else:
                        validate_frontmatter(z.read(md).decode("utf-8")[:3000], problems, md)
    return problems


LITE_SKILL_SRC = ROOT / "packaging/wb-experts/content/lite-skill"
PRO_SKILL_SRC = ROOT / ".agents/skills/pubsoft-backend-pro"


def read_framework_version() -> str:
    """框架单一来源: 根 Directory.Build.props 的 PubSoftVersion (如 0.1.0-alpha.32)。"""
    text = (ROOT / "Directory.Build.props").read_text(encoding="utf-8")
    m = re.search(r"<PubSoftVersion>([^<]+)</PubSoftVersion>", text)
    if not m:
        raise SystemExit("根 Directory.Build.props 缺 PubSoftVersion——版本单一来源缺失, 拒构建")
    return m.group(1).strip()


def read_skill_baseline() -> str:
    """技能核对基准: preflight.py 的 SKILL_BASELINE (如 alpha.31)。"""
    text = (PRO_SKILL_SRC / "scripts/preflight.py").read_text(encoding="utf-8")
    m = re.search(r'SKILL_BASELINE\s*=\s*"([^"]+)"', text)
    if not m:
        raise SystemExit("preflight.py 缺 SKILL_BASELINE——技能基准单一来源缺失, 拒构建")
    return m.group(1).strip()


def baseline_gate() -> str:
    """版本互锁门 (专家发布必咬最新框架): 技能基准 != 框架当前版本即拒构建。
    过渡期显式 opt-in: --allow-stale-baseline (遗留痕迹在输出, 静默不可能)。"""
    fw = read_framework_version()                      # 0.1.0-alpha.32
    fw_alpha = fw.removeprefix("0.1.0-")               # alpha.32
    baseline = read_skill_baseline()                   # alpha.31
    if baseline != fw_alpha:
        if "--allow-stale-baseline" in sys.argv:
            print(f"!! 基线错位 opt-in: 技能基准 {baseline} < 框架 {fw_alpha} —— 此包不得发布, 仅过渡验证用")
        else:
            raise SystemExit(
                f"基线错位拒构建: 技能基准 {baseline} != 框架版本 {fw_alpha}\n"
                f"  不变量: 专家发布必咬最新框架(过时专家是静默误导源)。\n"
                f"  对齐工序: ApiProbe 重测 → cheatsheet/陷阱簿对账 → 钻矩阵复跑 → 抬 preflight 基准。\n"
                f"  过渡期确需出包: --allow-stale-baseline (输出带错位警告, 不得发布)")
    return fw


FRAMEWORK_VERSION = baseline_gate()
SKILL_BASELINE_FULL = "0.1.0-" + read_skill_baseline()  # 证词完整形态: 0.1.0-alpha.31

OUT.mkdir(parents=True, exist_ok=True)
for stale in OUT.glob("*.zip"):
    stale.unlink()
failures = []


# lite skill 同步集: 这些文件在 lite 中无任何有意裁剪(diff 全为单向漂移),
# 打包时从 pro 复制——content/lite-skill/ 只手工维护 SKILL.md 与 wb 包装脚手架,
# 漂移面结构性消除。references/production-anatomy.md 在列是引用闭合需要
# (templates/Program.cs 注释引用它, 其自身无进一步引用, 自闭合)。
LITE_SYNC_FROM_PRO = [
    "scripts/preflight.py",
    "tools/Program.cs",
    "tools/ApiProbe.csproj",
    "references/traps.md",
    "references/philosophy.md",
    "references/api-cheatsheet.md",
    "references/production-anatomy.md",
    "templates/Program.cs",
    "templates/DomainAndInfra.cs",
    "templates/verify_invariants.py",
]


def stage_lite_skill(staging: Path):
    """组装 lite 打包暂存: 手工壳 + 从 pro 同步的内容文件, 缺源即 fail。"""
    for f in sorted(LITE_SKILL_SRC.rglob("*")):
        if f.is_file():
            rel = f.relative_to(LITE_SKILL_SRC)
            if str(rel) in LITE_SYNC_FROM_PRO:
                raise SystemExit(
                    f"lite-skill repo 残留已生成化的文件 {rel}——"
                    "同步集内容只在 pro 维护, 请删除 lite 侧的冻结副本")
            dest = staging / rel
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(f, dest)
    missing = [rel for rel in LITE_SYNC_FROM_PRO if not (PRO_SKILL_SRC / rel).exists()]
    if missing:
        raise SystemExit(f"pro 技能缺 lite 同步集源文件: {missing}")
    for rel in LITE_SYNC_FROM_PRO:
        dest = staging / rel
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(PRO_SKILL_SRC / rel, dest)
LITE_OVERLAY = {"name": "pubsoft-backend-lite", "display_name": "PubSoft后端顾问（精简版）",
                "display_name_en": "PubSoft Backend Advisor", "author": "PubSoft Contributors"}
PRO_OVERLAY = {"name": "pubsoft-backend-pro", "display_name": "PubSoft生产化（增强版）",
               "display_name_en": "PubSoft Backend Pro", "author": "PubSoft Contributors"}

# ── pro expert (self-contained: pro skill bundled) ──
pro_pj = plugin_json(
    name="pubsoft-pro-architect",
    desc_en="Full-spectrum PubSoft backend architect: correct assembly and production hardening in one — authn/permissions/member isolation/audit, distributed state, Edge gateway, upgrade waves",
    agent="pubsoft-pro-architect",
    display_en="Backend Architect", display_zh="老稳",
    prof_en="PubSoft Backend Architect", prof_zh="PubSoft 后端架构师",
    desc_zh="PubSoft后端专家：正确装配与生产化一体——认证位权限行级隔离审计Edge分布式版本波",
    init_zh="我想用PubSoft做一个带权限和审计的多租户后端，该怎么规划落地",
    init_en="I want to land a multi-tenant backend with permissions and audit on PubSoft — how should I plan it",
    tags=[("Backend", "后端开发"), ("MultiTenant", "多租户"), ("Architecture", "架构治理")],
    prompts=[
        ("I want to land a multi-tenant backend with permissions and audit on PubSoft — how should I plan it",
         "我想用PubSoft做一个带权限和审计的多租户后端，该怎么规划落地"),
        ("Why is my member write rejected by the guard",
         "member写入被守卫拒绝了，正确的归属写法是什么"),
        ("Which state must go distributed when scaling to two replicas",
         "要上第二副本，哪些状态必须换分布式实现"),
    ],
    skills=["pubsoft-backend-pro"], version="0.1.2")  # pro: live marketplace version is 0.1.0; 0.1.2 = full-spectrum skill merge
write_expert_zip(OUT / "pubsoft-pro-architect-expert.zip", "pubsoft-pro-architect", pro_pj,
                 ROOT / "packaging/wb-experts/pro/agents_pubsoft-pro-architect.md",
                 "pubsoft-pro-architect",
                 # git-tracked master; expert avatar = project logo (unified brand)
                 ROOT / "docs/assets/logo.png",
                 "pubsoft-backend-pro", PRO_SKILL_SRC, PRO_OVERLAY)

# ── standalone lite skill (skill marketplace passive-trigger channel) ──
with tempfile.TemporaryDirectory() as tmp:
    lite_staging = Path(tmp) / "lite-skill"
    stage_lite_skill(lite_staging)
    write_skill_zip("pubsoft-backend-lite", lite_staging, LITE_OVERLAY,
                    OUT / "pubsoft-backend-lite-skill.zip")

print(f"{'artifact':<46} {'size':>8}  validation")
for z in sorted(OUT.glob("*.zip")):
    kind = "skill" if "-skill" in z.name else "expert"
    problems = validate_zip(z, kind)
    status = "PASS" if not problems else "FAIL: " + "; ".join(problems)
    print(f"{z.name:<46} {z.stat().st_size//1024:>6}KB  {status}")
    if problems:
        failures.append(z.name)
sys.exit(1 if failures else 0)
