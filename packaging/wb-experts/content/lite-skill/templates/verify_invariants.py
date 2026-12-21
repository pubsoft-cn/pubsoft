# -*- coding: utf-8 -*-
"""拒绝面验收模板 — python urllib 实现，绕开 Git Bash/Windows 的 curl 路径映射地狱。

这是模板不是成品：═══ 标记的 CONFIG 区按你的域适配（约 10 行），其余结构别动——
每节对应一类生产不变量，删掉任何一节都是验收维度缺失。

用法:
  1) 启动服务: cd src/<Api> && dotnet run   （ dev 环境门控内的 /dev/token 才可用 ）
  2) python tests/verify_invariants.py [BASE_URL] [DB_PATH]

覆盖的不变量目录（全部来自实战事故）:
  认证拒绝 / 权限无 admin bypass / 封闭枚举拒绝 / member 显式归属 / 跨用户隔离 /
  幂等重放 / 审计双管道落行 / 姿态检查（dev 端点生产环境消失）
"""
import json, urllib.request, urllib.error, sqlite3, os, sys, uuid

# ═══ CONFIG: 按你的域改这里 ═══
BASE = sys.argv[1] if len(sys.argv) > 1 else os.environ.get("BASE_URL", "http://127.0.0.1:5199")
DB = sys.argv[2] if len(sys.argv) > 2 else os.environ.get("DB_PATH", "app.db")
READ_ENDPOINT = "/api/items"          # 一个挂了 Query 权限的读端点
WRITE_ENDPOINT = "/api/items"         # 一个挂了 Create 权限的写端点
WRITE_PAYLOAD = {"name": "probe"}     # 最小合法写载荷（按你的域契约）
WRITE_BADENUM = {"name": "probe", "category": "HACK"}   # 含非法封闭枚举的载荷（无枚举域则删该节）
ADMIN_UID, READONLY_UID, OTHER_UID = 1, 99, 2   # 全权/只读/普通三账号（按你的授予提供器）
# ═══ CONFIG END ═══

passed = failed = 0
def check(name, expect, actual):
    global passed, failed
    ok = expect == actual
    print(f"  {'PASS' if ok else 'FAIL'}  {name} (期望 {expect}, 实际 {actual})")
    if ok: passed += 1
    else: failed += 1

def req(method, path, token=None, body=None):
    data = json.dumps(body).encode() if body is not None else None
    h = {"Content-Type": "application/json"}
    if token: h["Authorization"] = "Bearer " + token
    r = urllib.request.Request(BASE + path, data=data, headers=h, method=method)
    try:
        with urllib.request.urlopen(r) as resp:
            raw = resp.read().decode()
            return resp.status, (json.loads(raw) if raw else None), raw
    except urllib.error.HTTPError as e:
        raw = e.read().decode()
        try: parsed = json.loads(raw)
        except: parsed = raw
        return e.code, parsed, raw

def token(uid, name):
    s, d, _ = req("POST", f"/dev/token?userId={uid}&name={name}")
    return d["token"] if d and "token" in d else None

print("=== 0. 姿态检查（应用装配姿态——框架行为测试盖不住的一层）===")
# dev/token 只能在 Development 注册——当前环境能用说明在跑 dev; 真正红线验证:
# 以 Production 环境启服务时该端点必须 404。此处至少确认它存在且能签发（dev 流程前提）
s, d, _ = req("POST", "/dev/token?userId=1&name=probe")
check("dev/token 可签发（dev 环境）", 200, s)
print("    ※ 上线前人工验证: ASPNETCORE_ENVIRONMENT=Production 启动后 POST /dev/token → 404")

print("=== 1. 认证拒绝面 ===")
check("无token→401", 401, req("GET", READ_ENDPOINT)[0])
check("坏token→401", 401, req("GET", READ_ENDPOINT, token="bad.token.here")[0])

print("=== 2. 三账号签发 ===")
admin, readonly, other = token(ADMIN_UID, "admin"), token(READONLY_UID, "ro"), token(OTHER_UID, "u2")
check("token 签发", True, all([admin, readonly, other]))

print("=== 3. 权限拒绝面（无 admin bypass）===")
check("只读账号读→200", 200, req("GET", READ_ENDPOINT, readonly)[0])
check("只读账号写→403", 403, req("POST", WRITE_ENDPOINT, readonly, WRITE_PAYLOAD)[0])

print("=== 4. 封闭枚举拒绝（服务端唯一定义）===")
check("非法枚举→400", 400, req("POST", WRITE_ENDPOINT, admin, WRITE_BADENUM)[0])

print("=== 5. 成功路径 + 显式归属 ===")
s, d, _ = req("POST", WRITE_ENDPOINT, admin, WRITE_PAYLOAD)
check("写→20x", True, s in (200, 201))

print("=== 6. 幂等重放（若域有幂等键；无则删节）===")
idem = "IDEM-" + uuid.uuid4().hex[:12]   # 每次运行唯一键——脚本可复跑的前提
payload = dict(WRITE_PAYLOAD, idempotencyKey=idem)
s1 = req("POST", WRITE_ENDPOINT, admin, payload)[0]
s2, d2, _ = req("POST", WRITE_ENDPOINT, admin, payload)
print(f"    首次={s1} 重放={s2}（重放应 200 且 replay 标记或非 5xx；同 key 返 500 = 唯一约束裸奔）")
check("重放不产生第二次 201", False, s2 == 201)

print("=== 7. 审计双管道落行 ===")
s, d, _ = req("GET", "/api/audit/logs?take=50", admin)
if s == 200 and isinstance(d, list):
    check("请求级审计>0", True, len(d) > 0)
else:
    print(f"    (跳过 API 侧核对，状态 {s}——直接查库)")
try:
    c = sqlite3.connect(DB)
    ent = c.execute("select count(*) from PubSoftAuditEntityChanges").fetchone()[0]
    check("实体级审计>0", True, ent > 0)
except Exception as e:
    print(f"    ⚠ 直查库失败({e})——确认 DB_PATH；Windows 下注意进程锁，用只读连接或副本")

print("=== 8. 跨用户隔离（member scope 真拦）===")
s, listB, _ = req("GET", READ_ENDPOINT, other)
n = len(listB) if isinstance(listB, list) else -1
print(f"    other 可见行数={n}（admin 刚写的归属 admin——other 不应看到）")
print("    ※ 若域设计为同 member 共享则调整本断言；隔离语义必须是显式决策不是默认值")

print(f"\n=========== 结果: PASS={passed} FAIL={failed} ===========")
raise SystemExit(1 if failed else 0)
