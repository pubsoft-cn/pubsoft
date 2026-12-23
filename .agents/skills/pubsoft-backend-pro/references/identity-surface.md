# 账号面（Identity Surface）— 认证故事装配手册

> brief 不提认证 ≠ 不需要认证。任何有角色/权限/member 隔离的系统都隐含一个认证故事——
> 上游沉默是**需求缺口**，不是豁免。本册回答：账号体系归谁、端点怎么组、框架原语怎么拼。

## 第〇问：账号体系归属三态（承接需求时必须显式定态）

| 态 | 判据 | 本宿主做什么 |
|---|---|---|
| **A·集成式账号面** | 业务方没有现成身份服务；系统自己管用户 | 建完整账号面（本册主体） |
| **B·外部 IdP** | 已有身份服务/企业 SSO/统一认证平台 | **不建账号面**——只做 token 验证方+profile 投影；注册登录是别人的事 |
| **C·未定** | brief 沉默或业务方答不上来 | **进未定项清单，写明阻塞面**——不允许静默跳过交付一个只有 dev/token 的系统 |

判据线索：多系统并存+统一登录入口 → B 态；独立产品/单体交付 → A 态；
B 态实证线索——brief 出现"对接/集成/统一认证/SSO/已有用户中心"任一。

**dev/token 的正名**：`MapDevelopmentOnlyPost("/dev/token", ...)` 是验收脚手架不是认证故事。
它的存在合法且必要（验收/联调/演示），但它回答的是"token 验证链是不是真的"，
不是"用户怎么进来"。交付物只有 dev/token = 认证故事缺失，三态终检不许称"就绪"。

## 账号面端点清单（A 态）

| 端点 | 语义 | 必需性 |
|---|---|---|
| `POST /auth/login` | 凭据换 access+refresh | 必需 |
| `POST /auth/refresh` | 旋转换新，复用检测 | 必需（有 refresh 就必需） |
| `POST /auth/logout` | 撤销 access（denylist）+ 按 familyId 撤销刷新族 | 必需 |
| `POST /auth/register` | 自助开户 | 按需求——后台代建账号的系统可以没有 |
| `POST /auth/password` | 改密（旧密验证→换哈希→stamp 轮换→撤会话） | 有密码就有 |
| `GET /auth/profile` | 当前用户 profile | 便宜且前端必用，默认给 |

端点全是 thin 组合层——业务逻辑在应用服务，原语全是框架件。**禁止重造原语**（见反模式表）。

## 组合模式·login（逐行源码核对）

```csharp
// 1. 查找——NormalizedUserName 是框架归一化产物(trim+ToUpperInvariant)，禁止自己 lower/upper
var user = await db.Users.SingleOrDefaultAsync(
    u => u.NormalizedUserName == normalizedInput && u.TenantId == tenantId, ct);

// 2. 验证口令——VerifyAndRehash 透明升级旧哈希(PBKDF2 600k,legacy SHA256 迁移内建)
//    用户不存在也要走一次 Verify 哑跑(对固定垃圾哈希)——否则响应时差泄露账号存在性
var verdict = PasswordHasher.VerifyAndRehash(password, user?.PasswordHash ?? DummyHash);

// 3. 锁定执行是宿主责任(框架给状态机不给策略)——先查锁定再判成败
if (user is not null && user.IsLockedOut(now))
    return Problem(423, "account_locked", "账号已锁定，稍后再试");

if (!verdict.Succeeded)
{
    if (user is not null)
    {
        user.RecordAccessFailure(maxFailedAttempts: 5, lockoutDuration: TimeSpan.FromMinutes(15), now: now);
        // 并发安全计数是宿主责任——乐观并发/行锁选一个,别假装单线程
        await db.SaveChangesAsync(ct);
    }
    return Problem(401, "invalid_credentials", "用户名或密码错误");  // 不区分哪种错——防枚举
}

// 4. 成功：清零失败计数；若 VerifyAndRehash 给了 ReplacementHash(算法升级)顺手落库
user.ResetAccessFailures();
if (verdict.ReplacementHash is not null) user.SetPasswordHash(verdict.ReplacementHash);
await db.SaveChangesAsync(ct);

// 5. 签发——JwtSigning + refresh 族双件
var access = JwtSigning.CreateAccessToken(keyMaterial, issuer, audience, claims, accessTtl);
var refresh = await refreshFamily.IssueAsync(subject: user.Id.ToString(), ct);
```

`Problem(...)` 形状按宿主异常/错误管道对齐；`DomainException` 带 `Code` 是域错误的正路
（alpha.32 起 `errorCode` 机器码贯通——见 cheatsheet 异常节）。

## 组合模式·refresh / logout / password

**refresh**——`RotateAsync` 的 verdict 枚举驱动，五个态都要处理：

```csharp
var rotation = await refreshFamily.RotateAsync(presentedToken, ct);
return rotation.Verdict switch
{
    RefreshRotationVerdict.Rotated       => Ok(new { access = MintNew(...), refresh = rotation.NewToken }),
    RefreshRotationVerdict.ReuseDetected => Problem(401, "refresh_reuse", "凭证已失效，请重新登录"),
        // 复用=盗用信号：框架已自动撤销全族——你的响应只要拒绝,别尝试"恢复"
    RefreshRotationVerdict.FamilyRevoked => Problem(401, "refresh_revoked", ...),
    RefreshRotationVerdict.Expired       => Problem(401, "refresh_expired", ...),
    _                                    => Problem(401, "refresh_invalid", ...),  // Unknown
};
```

**logout**——双撤销：access 进 denylist（活到令牌自然过期即可）+ `RevokeFamilyAsync(familyId)`
单设备退出；「退出所有设备」= `RevokeSubjectAsync(subject)`。

**password 变更**——旧密验证→`SetPasswordHash(PasswordHasher.Hash(newPwd))`→**stamp 自动轮换**
（框架实体行为）→ **宿主必须让既有会话失效**：token 校验管道比对 stamp 声明 vs 当前值，
不匹配即 401。stamp 不落 access token 声明 = 改密后旧 token 继续有效 = 改密毫无意义。

## security stamp 接线（框架明说"宿主责任"的那条缝）

`IdentityUser` 的 `SecurityStamp` 在 SetPasswordHash/RemovePassword 时自动轮换，但**框架
不在 token 验证里强制检查**——这是刻意的边界（校验策略归宿主）。接线方法：

1. 签发时把当前 stamp 放进 access token 声明（如 `"stamp"` claim）
2. 验证侧（`AddAuthenticatedSubjectAccessor` 之后的管道或授权过滤器）比对
   声明 stamp vs 库中当前 stamp——不一致即拒绝
3. 高频系统可做短 TTL 缓存（秒级）——stamp 变更不是毫秒级一致性需求，但**别不验**

## 存储与多副本姿态

| 件 | 单实例 | 多实例必须 |
|---|---|---|
| refresh 族 | `AddPubSoftMemoryRefreshTokenFamily` | `AddPubSoftRedisRefreshTokenFamilyStore(connection)` 注册存储 + `AddPubSoftRefreshTokenFamilyService()` 接入服务（两件都要——store 缺席时服务解析 fail-closed 爆炸；分布式状态册同款论证）。lift 新增第三选项 `AddPubSoftEfCoreRefreshTokenFamilyStore`（包 `PubSoft.Security.EntityFrameworkCore`）——关系库已就位且不想引 Redis 时的诚实替代 |
| 用户实体 | EF mapping `ConfigurePubSoftIdentityUsers()` / `ConfigurePubSoftIdentityUserLogins()`——opt-in 不自动建表，迁移宿主生成 | 同左 |
| 唯一性 | `(TenantId, NormalizedUserName)` 唯一索引兜底 + 写入前检查（索引是最后防线不是唯一防线——竞态下错误消息要翻译成 409 不是 500） | 同左 |

> lift 行为修复（c24d386）：过期 refresh token 消费一律报 `AlreadyConsumed`——永不区分
> "过期"与"已消费"（防枚举预言机）；过期记录在保存时即拒绝；带过去 deadline 的撤销是 no-op。
> 消费者无需动作，但依赖"过期≠已消费"可区分的既有代码是臆测——契约从未承诺过。

**Host 级用户（TenantId=null）唯一性**是 provider 相关的坑（NULL 唯一索引语义）——框架 README 明示，
宿主选定数据库后必须实测，别假设。

## 外部 IdP 姿态（B 态）

不建账号面，但要建三件事：
1. **验证链**：JWKS 拉取+kid 轮换——见 security-posture.md（本就覆盖）
2. **profile 投影**：`IdentityUserSnapshot` 或本地只读副本——权限/member 隔离需要本地 subject 锚点；
   首次登陆 provisioning 还是预同步是业务决策，落字
3. **登出语义说明**：本系统 logout 撤不了 IdP 会话——诚实标注保障边界，别装能

## Edge 客户端登录差异

移动/边缘端经 Edge 网关：签名密钥+会话是设备层凭证，**账号登录是用户层凭证**——两层正交不互替。
用户登录在 Edge envelope 内就是普通 `/auth/login` RPC；设备签名失效与用户登出互不影响。
别发明"设备即用户"的合体凭证——owner 多设备/设备多用户都炸裂。

## 反模式表（命中即架构错误）

| 反模式 | 后果 | 正路 |
|---|---|---|
| 自写 SHA256/MD5 口令散列 | 彩虹表秒破；无迭代无盐 | `PasswordHasher`——PBKDF2 600k+透明升级+legacy 迁移全内建 |
| 登录只验密码不查锁定 | 在线爆破无成本 | `IsLockedOut` 先查+`RecordAccessFailure` 计数 |
| refresh 不旋转/不检测复用 | 令牌被盗永久有效 | `RotateAsync`——ReuseDetected 自动灭族 |
| 改密不验 stamp | 改密后旧 token 照用——安全事故经典形态 | stamp 进 claim+验证侧比对 |
| dev/token 当交付认证故事 | 生产结构性缺席 dev 面=全员无门 | dev/token 是脚手架；A 态必须真账号面 |
| 用户不存在即返回"用户不存在" | 账号枚举 oracle | 统一"用户名或密码错误"+哑跑 Verify 抹平时差 |
| 唯一性只靠索引 | 竞态=500 不是 409 | 写入前检查+索引兜底+异常翻译 |

## 与审计的交汇

`IdentityUser.PasswordHash`/`SecurityStamp` 已在实体审计 `SensitiveProperties` 默认脱敏集内——
开实体审计不会泄露凭证（alpha.32 源码复验，见 traps.md T11）。但**两个例外敞口**：
ExtJson 里放敏感数据无字段级保护；`SensitiveProperties` 被赋值式覆盖会清空默认集。
开户/改密/锁定本身是安全事件——这些操作必须落在审计 actor 可归属的管道里
（`AddCurrentSubjectAuditActor`），否则取证时"谁重置了谁的密码"无据可查。

## 验收锚点

账号面验收族见 acceptance.md「认证面五验」——错密 401/锁定触发/旋转复用灭族/
logout 即失效/改密旧 token 死。五验不全不称就绪。
