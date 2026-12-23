#!/usr/bin/env bash
# selfcheck.sh — 技能自检流水线（验收家族收口件）
#
# 把"预检→模板编译零警告→宿主启动→拒绝面实证→交接棒生成非空"固化为一次可复跑验证。
# 一次 green run 是技能没漂移的证据——PubSoft 版本波/技能编辑后必跑。
#
# 用法：
#   bash tools/selfcheck.sh [--keep] [--version 0.1.0-alpha.31] [--ef 10.0.x]
#   --keep    保留临时目录供调试（默认失败时保留、成功时清理）
#   --version 钉 PubSoft 版本（默认 nuget.org 最高版——漂移检测正是目的）
#   --ef      钉 EF Core 版本（默认从 PubSoft.EntityFrameworkCore nuspec 声明提取——与 preflight 同源）
#
# 注意：Docs 接线在临时副本注入（模板本体保持最小装配形态）——
# 交接棒链路端到端验证是 wave-1 工具链的自检，不是模板形态声明。
set -uo pipefail

SKILL_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
KEEP=0
PUBSOFT_VERSION=""
EF_VERSION=""
PORT=$((14200 + RANDOM % 800))

while [ $# -gt 0 ]; do
  case "$1" in
    --keep) KEEP=1; shift ;;
    --version) PUBSOFT_VERSION="$2"; shift 2 ;;
    --ef) EF_VERSION="$2"; shift 2 ;;
    *) echo "unknown arg: $1"; exit 2 ;;
  esac
done

FAIL=0
stage() { echo ""; echo "═══ stage $1: $2 ═══"; }

# ── stage 0: 预检 ──
stage 0 "preflight"
python3 "$SKILL_DIR/scripts/preflight.py" || echo "  ⚠ preflight 有警告——继续但注意输出"

# ── 版本发现 ──
if [ -z "$PUBSOFT_VERSION" ]; then
  PUBSOFT_VERSION=$(python3 -c "
import json, urllib.request
try:
    with urllib.request.urlopen('https://api.nuget.org/v3-flatcontainer/pubsoft.aspnetcore/index.json', timeout=15) as r:
        print(json.loads(r.read().decode())['versions'][-1])
except Exception:
    pass")
  [ -z "$PUBSOFT_VERSION" ] && { echo "✗ 无法发现 PubSoft 版本且未 --version 指定"; exit 1; }
fi
echo "PubSoft 版本: $PUBSOFT_VERSION"
# dev 波: EF 钉版从 localfeed nupkg 内嵌 nuspec 提取(就地真相, 不走 nuget.org)
if [ -z "$EF_VERSION" ] && [[ "$PUBSOFT_VERSION" == *-dev.* ]]; then
  FEED="${PUBSOFT_LOCALFEED:-/root/wbspace/localfeed}"
  NUPKG="$FEED/PubSoft.EntityFrameworkCore.${PUBSOFT_VERSION}.nupkg"
  [ -f "$NUPKG" ] || { echo "✗ dev nupkg 缺失: $NUPKG"; exit 1; }
  EF_VERSION=$(NUPKG="$NUPKG" python3 <<'PYINNER'
import zipfile, re, sys, os
z = zipfile.ZipFile(os.environ["NUPKG"])
nuspec = z.read("PubSoft.EntityFrameworkCore.nuspec").decode()
m = re.search(r'id="Microsoft.EntityFrameworkCore"[^>]*version="\[?([0-9.]+)', nuspec) or \
    re.search(r"Microsoft.EntityFrameworkCore/([0-9.]+)", nuspec)
print(m.group(1) if m else "", end="")
sys.exit(0 if m else 1)
PYINNER
)
fi
if [ -z "$EF_VERSION" ]; then
  # EF 钉版的正确来源 = PubSoft.EntityFrameworkCore 自己声明的依赖(与 preflight 第 3 节同源)——
  # 不是 EF 自身的版本列表。钉版纪律是"与声明一致",声明在哪真相就在哪。
  # 拉取失败 = fail-closed: 网络可达性前置已过(stage 2),此处失败即现实不可审,不能静默回退到猜的钉版。
  EF_VERSION=$(python3 -c "
import re, sys, urllib.request
url = 'https://api.nuget.org/v3-flatcontainer/pubsoft.entityframeworkcore/${PUBSOFT_VERSION}/pubsoft.entityframeworkcore.nuspec'
try:
    with urllib.request.urlopen(url, timeout=15) as r:
        nuspec = r.read().decode()
    m = re.search(r'Microsoft\.EntityFrameworkCore\"?\s+(?:version|Version)=\"?\[?([0-9.]+)', nuspec) or \
        re.search(r'Microsoft\.EntityFrameworkCore[^/]*?([0-9]+\.[0-9]+\.[0-9]+)', nuspec)
    if m:
        print(m.group(1)); sys.exit(0)
    sys.exit(1)
except Exception:
    sys.exit(1)")
  if [ -z "$EF_VERSION" ]; then
    echo "✗ 无法从 PubSoft.EntityFrameworkCore $PUBSOFT_VERSION 的 nuspec 提取 EF 声明版本"
    echo "  钉版真相不可审——fail-closed 中止。可 --ef 显式指定跳过自动发现"
    exit 1
  fi
fi
echo "EF Core 版本: $EF_VERSION"

# ── stage 1: 脚手架 + 编译零警告 ──
stage 1 "模板编译（注入 Docs 接线）"
WORK=$(mktemp -d /tmp/pubsoft-selfcheck.XXXXXX)
echo "  workdir: $WORK"
cp "$SKILL_DIR/templates/Program.cs" "$SKILL_DIR/templates/DomainAndInfra.cs" "$SKILL_DIR/templates/App.csproj" "$WORK/"
mv "$WORK/App.csproj" "$WORK/selfcheck.csproj"

# dev 版本解析: 钉 dev.* 版本时注入 localfeed 源映射——nuget.org 上没有 dev 波;
# 正式版不受影响(localfeed 无对应版本号, 自然落 nuget.org)。localfeed 缺失即 fail-closed。
if [[ "$PUBSOFT_VERSION" == *-dev.* ]]; then
  FEED="${PUBSOFT_LOCALFEED:-/root/wbspace/localfeed}"
  [ -d "$FEED" ] || { echo "✗ dev 版本验证需要 localfeed: $FEED 不存在"; exit 1; }
  cat > "$WORK/NuGet.config" <<NUXML
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="localdev" value="$FEED" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" protocolVersion="3" />
  </packageSources>
  <!-- 全局配置的 packageSourceMapping 跨层级合并不清空——任一源开映射=全部源都要显式映射,
       否则版本静默不被考虑(NU1102 "were not considered"); clear 后逐源钉死 -->
  <packageSourceMapping>
    <clear />
    <packageSource key="localdev">
      <package pattern="PubSoft.*" />
    </packageSource>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
NUXML
  echo "  dev 波验证: localfeed 注入 ($FEED)"
fi

# Docs 接线注入：using + Add + Map（minimal API 需 IncludeNonActionEndpoints 才有非空目录）
python3 - "$WORK/Program.cs" <<'PYEOF'
import re, sys
p = sys.argv[1]
src = open(p, encoding='utf-8').read()
src = src.replace(
    "using PubSoft.AspNetCore;",
    "using PubSoft.AspNetCore;\nusing PubSoft.AspNetCore.Docs;", 1)
src = src.replace(
    "var builder = WebApplication.CreateBuilder(args);",
    "var builder = WebApplication.CreateBuilder(args);\n\nbuilder.Services.AddPubSoftApiDocs(o =>\n{\n    o.Title = \"selfcheck\";\n    o.CatalogPath = \"/docs/catalog\";\n    o.PagePath = null;\n    o.IncludeNonActionEndpoints = true;   // minimal API 宿主必须显式开\n});", 1)
src = src.replace(
    "app.Run();",
    "app.MapPubSoftApiDocs();\napp.Run();", 1)
open(p, 'w', encoding='utf-8').write(src)
print("  Docs 接线注入完成")
PYEOF

cd "$WORK" || exit 1
BUILD_OUT=$(dotnet build -c Release --nologo -p:PubSoftVersion="$PUBSOFT_VERSION" -p:EfCoreVersion="$EF_VERSION" 2>&1)
BUILD_RC=$?
WARN_COUNT=$(echo "$BUILD_OUT" | grep -cE 'warning [A-Z]+[0-9]+' || true)
ERR_COUNT=$(echo "$BUILD_OUT" | grep -cE 'error [A-Z]+[0-9]+' || true)
if [ $BUILD_RC -ne 0 ] || [ "$ERR_COUNT" -gt 0 ]; then
  echo "  ✗ 编译失败（rc=$BUILD_RC errors=$ERR_COUNT）"
  echo "$BUILD_OUT" | grep -E 'error|warning' | head -15
  FAIL=1
elif [ "$WARN_COUNT" -gt 0 ]; then
  echo "  ✗ 编译零警告门未过（$WARN_COUNT 个警告——含 Roslyn 分析器输出，全部要审）"
  echo "$BUILD_OUT" | grep -E 'warning' | head -10
  FAIL=1
else
  echo "  ✓ 编译通过，零警告零错误"
fi

# ── stage 2: 宿主启动 ──
HOST_PID=""
if [ $FAIL -eq 0 ]; then
  stage 2 "宿主启动"
  # 陷阱自证: 临时目录无 launchSettings.json, dotnet run 默认 Production——dev/token 消失。
  # 必须显式 Development(预检第 4 节预警的就是这个)。
  ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS="http://127.0.0.1:$PORT" \
    dotnet run -c Release --no-build --no-launch-profile >"$WORK/host.log" 2>&1 &
  HOST_PID=$!
  READY=0
  for i in $(seq 1 45); do
    if curl -s -o /dev/null -w '%{http_code}' "http://127.0.0.1:$PORT/dev/token?userId=1&name=probe" -X POST 2>/dev/null | grep -qE '200|401'; then
      READY=1; break
    fi
    sleep 1
  done
  if [ $READY -eq 1 ]; then
    echo "  ✓ 宿主已起（port $PORT）"
  else
    echo "  ✗ 宿主 45s 未就绪——host.log 尾部："
    tail -8 "$WORK/host.log"
    FAIL=1
  fi
fi

# ── stage 3: 拒绝面实证 ──
if [ $FAIL -eq 0 ]; then
  stage 3 "拒绝面验收（verify_invariants）"
  if python3 "$SKILL_DIR/templates/verify_invariants.py" "http://127.0.0.1:$PORT" "$WORK/app.db"; then
    echo "  ✓ 拒绝面全绿"
  else
    echo "  ✗ 拒绝面有 FAIL 项"
    FAIL=1
  fi
fi

# ── stage 4: 交接棒生成非空 ──
if [ $FAIL -eq 0 ]; then
  stage 4 "交接棒生成（apihandoff 端到端）"
  mkdir -p "$WORK/handoff"
  if node "$SKILL_DIR/scripts/apihandoff.mjs" --catalog "http://127.0.0.1:$PORT/docs/catalog" --out "$WORK/handoff" >"$WORK/handoff.log" 2>&1; then
    OPS=$(python3 -c "
import json
try:
    print(len(json.load(open('$WORK/handoff/api-facts.json')).get('operations', [])))
except Exception:
    print(0)" 2>/dev/null)
    DOMAIN_OPS=$(python3 -c "
import json
try:
    ops = json.load(open('$WORK/handoff/api-facts.json')).get('operations', [])
    print(sum(1 for o in ops if str((o.get('http') or {}).get('path', '')).startswith('/api/')))
except Exception:
    print(0)" 2>/dev/null)
    if [ "${OPS:-0}" -gt 0 ] && [ "${DOMAIN_OPS:-0}" -gt 0 ]; then
      echo "  ✓ api-facts.json 非空（$OPS 操作, 其中域端点 $DOMAIN_OPS）——机器交接链路端到端活"
    elif [ "${OPS:-0}" -gt 0 ]; then
      echo "  ✗ api-facts.json 有 $OPS 操作但零域端点——catalog 只收了 dev/docs 基础设施,域端点失踪"
      echo "    （非空不等于覆盖: Docs 接线部分断裂时此断言接住）"
      FAIL=1
    else
      echo "  ✗ api-facts.json 0 操作——Docs 接线或 catalog 有问题"
      FAIL=1
    fi
  else
    echo "  ✗ apihandoff 执行失败："
    tail -5 "$WORK/handoff.log"
    FAIL=1
  fi
fi

# ── 收口 ──
[ -n "$HOST_PID" ] && kill "$HOST_PID" 2>/dev/null
EVIDENCE_DIR="$SKILL_DIR/selfcheck-evidence"
mkdir -p "$EVIDENCE_DIR"
STAMP=$(date +%Y%m%dT%H%M%S)
{
  echo "selfcheck $STAMP"
  echo "pubsoft=$PUBSOFT_VERSION ef=$EF_VERSION"
  echo "verdict=$([ $FAIL -eq 0 ] && echo GREEN || echo RED)"
} > "$EVIDENCE_DIR/$STAMP.txt"

echo ""
if [ $FAIL -eq 0 ]; then
  echo "═══ SELFCHECK GREEN ($STAMP) ═══ 证据: $EVIDENCE_DIR/$STAMP.txt"
  [ $KEEP -eq 0 ] && rm -rf "$WORK"
  exit 0
else
  echo "═══ SELFCHECK RED ($STAMP) ═══ 现场保留: $WORK"
  echo "    漂移排查顺序: ①版本错位? ②模板腐烂? ③工具链断裂? ——对照 preflight 输出"
  exit 1
fi
