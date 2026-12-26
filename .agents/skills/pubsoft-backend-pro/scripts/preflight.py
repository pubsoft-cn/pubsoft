# -*- coding: utf-8 -*-
"""PubSoft 装配环境预检 — 写代码前必跑（30 秒换掉半小时试错）。

回答四个决定所有后续写法的问题：
  1. dotnet SDK 在不在、版本够不够（net10 需 10.x）
  2. nuget.org 能不能通、PubSoft 实际能拿到的最高版本是哪个
  3. 该版本 PubSoft.EntityFrameworkCore 要求钉的 EF Core 精确版本
  4. 平台摩擦预警（Windows/Git Bash 下 curl 路径、进程管理、文件锁）

用法: python scripts/preflight.py
退出码 0 = 可开工；非零输出本身即修复指引。
"""
import json, os, platform, re, subprocess, sys, urllib.request

SKILL_BASELINE = "alpha.34"   # 本技能 cheatsheet/模板的核对基准——不一致时 API 面以反射实测为准

def sh(cmd):
    try:
        return subprocess.run(cmd, capture_output=True, text=True, timeout=30,
                              shell=isinstance(cmd, str)).stdout.strip()
    except Exception as e:
        return ""

print("═══ 1. dotnet SDK ═══")
ver = sh(["dotnet", "--version"])
if not ver:
    print("  ✗ dotnet 不在 PATH——装 .NET 10 SDK 或确认环境；没有 SDK 一切免谈")
    sys.exit(1)
major = int(ver.split(".")[0]) if ver[0].isdigit() else 0
print(f"  {'✓' if major >= 10 else '✗'} dotnet {ver}" + ("" if major >= 10 else "——net10 需要 10.x，版本不够"))

print("═══ 2. NuGet 可达性与真实版本 ═══")
def get_json(url):
    try:
        with urllib.request.urlopen(url, timeout=15) as r:
            return json.loads(r.read().decode())
    except Exception:
        return None

idx = get_json("https://api.nuget.org/v3-flatcontainer/pubsoft.aspnetcore/index.json")
if not idx:
    print("  ✗ nuget.org 直连不通——排查代理；公司镜像先验证再用（坏镜像比没镜像更糟：静默给旧版）")
    latest = None
else:
    latest = idx["versions"][-1]
    print(f"  ✓ nuget.org 可达；PubSoft.AspNetCore 最高版本 = {latest}")
    base_num = SKILL_BASELINE.replace("alpha.", "")
    lat_num = latest.split("-alpha.")[-1] if "-alpha." in latest else "?"
    if lat_num != base_num:
        print(f"  ⚠ 版本错位: 技能基准 {SKILL_BASELINE} ≠ 可得 {latest}")
        print("    模板/cheatsheet 的 API 面以 main 为准——错位时禁止臆测，用反射拿真实签名：")
        print(f"    ① cp tools/ApiProbe.csproj tools/Program.cs <空目录>/ && cd <空目录>")
        print(f"       dotnet run -p:PubSoftVersion={latest} -p:EfCoreVersion=<下方第 3 节值>   ← 版本由本预检生成，csproj 无默认值是刻意的")
        print("    ② 或对照 GitHub release 的 breaking manifest 逐个版本核对差异")
        try:
            if lat_num.isdigit() and base_num.isdigit() and int(lat_num) > int(base_num):
                print(f"  ⚠ 可得版本新于技能基准——技能内全部 \"alpha.N 实证\" 版本化断言进入待复验状态；")
                print("    凡依赖行为细节的决策，先以 ① 反射核实当前版本实际行为")
        except (ValueError, TypeError):
            pass

print("═══ 3. EF Core 钉版（nearest-wins 陷阱预解）═══")
if latest:
    nuspec_url = f"https://api.nuget.org/v3-flatcontainer/pubsoft.entityframeworkcore/{latest}/pubsoft.entityframeworkcore.nuspec"
    try:
        with urllib.request.urlopen(nuspec_url, timeout=15) as r:
            nuspec = r.read().decode()
        m = re.search(r'Microsoft\.EntityFrameworkCore"?\s+(?:version|Version)="?\[?([0-9.]+)', nuspec)
        if not m:
            m = re.search(r'Microsoft\.EntityFrameworkCore[^/]*?([0-9]+\.[0-9]+\.[0-9]+)', nuspec)
        if m:
            ef_pin = m.group(1)
            print(f"  ✓ PubSoft {latest} 声明 EF Core 依赖 {ef_pin}——csproj 里 EF/Sqlite 必须钉同一版本")
            print("    不钉 = NuGet nearest-wins 静默抬升，拉到的版本可能不支持你的 TFM（实测: Sqlite 11.x 不吃 net10）")
    except Exception:
        print("  ⚠ nuspec 拉取失败——restore 后自己看 obj/project.assets.json 里 PubSoft 的依赖声明")

# ── 粘贴即用钉版块（csproj 无默认值是刻意的——此处是唯一直接来源）──
if latest:
    print("═══ 钉版决策块（复制进 csproj PropertyGroup, 或 -p: 传参）═══")
    print(f"    <PubSoftVersion>{latest}</PubSoftVersion>")
    if "ef_pin" in dir():
        print(f"    <EfCoreVersion>{ef_pin}</EfCoreVersion>")
    print("  钉版无默认值的设计: 任何默认都会静默过期——照抄吃旧版 API 比编译错误更贵。")
    print("  未钉直接构建会遇到 PUBSOFT_VERSION_UNSET 阀门——那不是故障, 是设计在拦你。")

print("═══ 4. 平台摩擦预警 ═══")
msys = os.environ.get("MSYSTEM", "")
on_win = platform.system() == "Windows" or msys
if on_win:
    print("  Windows/Git Bash 环境，已知坑（每个都真实咬过人）：")
    print("  · curl/python 是 Windows 程序——传 Windows 路径 C:\\... 不传 /c/...（Git Bash 路径映射只帮 shell 内建）")
    print("  · 更稳：HTTP 验证脚本直接用 python urllib 写，不碰 curl（templates/verify_invariants.py 即此姿势）")
    print("  · pkill -f 匹配不到 Windows 进程名——taskkill //PID <pid> //F")
    print("  · SQLite db 被进程锁定时删不掉、rm 可能被安全策略拦——别删，换带时间戳的新 db 路径")
else:
    print("  ✓ 非 Windows 环境，经典路径映射坑不适用")
print("  通用: ASPNETCORE_ENVIRONMENT 未设置时默认 Production——dev/token 等门控端点会消失，")
print("        本地跑用 dotnet run（launchSettings 自动带 Development）或显式设环境变量")

print("═══ 预检完成 ═══")
sys.exit(0)
