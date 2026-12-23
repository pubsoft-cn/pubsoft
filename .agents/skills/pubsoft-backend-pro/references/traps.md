# PubSoft 陷阱簿 — 活陷阱版

> 集成前必读。症状→根因→正确姿势，每条经源码核对。
> 框架的异常消息是文档的一部分：失败后先完整读异常再动手。
>
> **本簿只收活陷阱**——框架已编译期/启动期强制的问题不在此列：
> 装配错配（缺 accessor/tenant/审计映射/hook 透传/权限模块键拼写）由 Roslyn 分析器
> 编译期报警（PUBSOFT039/063-066）+ 启动验证器异常兜底，两者都会精确告诉你修哪里。
> 看到异常照做即可，不需要文档。

## T1. member 不自动赋值 — 守卫拒绝 null 写入

**症状**：`Cannot write X with MemberId null outside the current member scope`。

**根因**：不对称设计——`TenantId` 缺失自动赋值，但 `MemberId` **不自动**（member 归属是
业务语义，框架拒绝猜测）。守卫正常，是集成者漏赋值。

**姿势**：写路径从已认证主体显式归属：

```csharp
var item = new Item {
    Id = ids.NextId(),
    MemberId = long.Parse(user.FindFirst("sub")!.Value),  // ← 显式!
};
```

后台服务无 HttpContext 时用环境作用域：`using var _ = memberScope.Change(ownerId);`

## T2. 命名地雷区 — 凭直觉猜名字必死

```
直觉 (其他框架的肌肉记忆)          框架真身
ISoftDeletable                   ISoftDelete (三件套 IsDeleted/DeleterId/DeletionTime)
NullTenantContext                不存在! 用 AmbientTenantContext (PubSoft.Domain)
Define/AddModule 流式注册         GetDefinitions() 返回 PermissionDefinition record 列表
DeletedAt                        DeletionTime
```

**不要猜，查**。cheatsheet 的命名空间表是唯一权威；拿不准用 reflection 枚举程序集
公开类型比猜三轮编译快。
**using 缺失形态（lift 后大半销账）**：CS1061 `does not contain a definition for AddPubSoftXxx`——
**注册/中间件扩展在 lift 后住隐式命名空间, 此坑对它们已结构性消灭**（dev.20261223+/alpha.33 起）。
残余形态只剩两类：ModelBuilder 映射扩展（using=包名）与业务类型（各住其家）——
见 cheatsheet 命名空间三层秩序。CS1061 仍出时先查 csproj 包引用拓扑再怀疑方法名。


## T3. 审计捕获标志 — 隐私最小化默认全关

**症状**：审计行有方法/路径/状态码，但 clientIp/userAgent/actor 全空。

**根因**：故意的——`CaptureClientIp`/`CaptureUserAgent`/`CaptureActor` 默认 false。

**姿势**：取证场景在 `AddPubSoftAudit(o => ...)` 里显式开。
业务语义字段（category/action/targetType）由业务方填充，管线只负责传输面事实。
**403 拒绝本身也会被记录**——越权取证闭环。

## T4. purge 正确姿势 — ExecuteDeleteAsync + 归属谓词重申

**根因**：`ISoftDelete` 实体的 `Remove`/`RemoveRange` 经 SaveChanges 一定转软删——
物理删除**只能**走 `ExecuteDeleteAsync`（绕过拦截管道是特性不是漏洞）。
但 `IgnoreQueryFilters` 连 member/tenant 过滤器一起关，**归属谓词必须显式重申**，
否则 purge 变跨用户/跨租户清档(多租户宿主: 注入 ITenantContext 重申 TenantId 谓词)——

```csharp
var purged = await db.Items.IgnoreQueryFilters()
    .Where(x => x.IsDeleted && x.MemberId == memberId)   // member 谓词重申, 安全关键!
    .ExecuteDeleteAsync(ct);
```

**验证纪律**：purge 验收必须查 SQL 物理行数，不能只看返回计数。

## T5. 租户三方一致性陷阱 — 静默全量 403, 无异常无日志(多租户第一陷阱)

**症状**：多租户宿主一切认证请求 403——token 有效、授权提供器**零调用**、
无任何异常/启动报警/日志线索。

**根因**：`PermissionEndpointFilter` 前置守卫 `subject.TenantId != tenantContext.TenantId → 403`。
`AddAuthenticatedSubjectAccessor("sub", issuer)` 不传第三参时 `subject.TenantId` 恒 null,
而 `AddPubSoftTenantContext()` 从 `tid` claim 解出真值——null ≠ 100, 授权还没开始就死了。

**姿势**：三处必须一致——缺任何一处都是静默死:
```
① JWT 载荷 claim 名(如 "tid")
② AddAuthenticatedSubjectAccessor("sub", issuer, tenantClaimType: "tid")  ← 多租户必传!
③ HttpContextTenantOptions.ClaimNames(默认 ["tid","tenant_id"])
```
模板不踩此坑只因 ambient 单租户 null==null 巧合成立——**首个多租户消费者必踩**。
(alpha.31 实证, 单脑复钻产出: 探针注入发现授权提供器零调用→源码定位前置守卫)

## T6. PermissionGrant 租户精确匹配 — null 不是通配

**症状**：多租户宿主照模板写 `new PermissionGrant(null, "module", flags)` → 全量拒权。

**根因**：`PermissionAuthorizationService` 匹配是 `grant.TenantId == tenantId` **精确相等**——
null 授权只在请求租户也是 null(ambient 单租户)时命中。它不是"所有租户通配"。

**姿势**：多租户宿主授权记录携带请求租户: `new PermissionGrant(tenantId, module, flags)`
(tenantId 即 GetGrantsAsync 入参)。注意 fail-closed 方向: 错配是拒权不是放行——
安全但系统死, 排查时先怀疑 T5/T6 这对孪生陷阱。

## T7. member-scope 误用于角色中介可见性 — 机制错配,三处错位

**症状**：登记员/管理员写资产被守卫拒绝("outside the current member scope"),
或管理员看不到全量,或被迫给 MemberId 赋语义诡异的值才能跑通。

**根因**：可见性需求是"角色×维度授权"(登记员代办/管理员监督/所有权可转移),
而 IMemberScoped 是"行为者即归属人"模型——owner 不是操作者、registrar 不是 member、
scope 绑定要按角色定制,三处错位。**能强行表达不等于正确机制**——条件绑定胶水
越厚,泄漏面越多。

**姿势**：角色中介可见性走 RoleDataScope 数据范围(cheatsheet 数据范围节):
维度注册表+角色授权+求值器三态(null=不限/空集=fail-closed/id 集)。
应用服务层统一施加谓词。判据: 可见性维度是"行为者本人"→member-scope;
是"数据字段+角色"→数据范围。(Mac 冷消费钻实证: 冷消费者反射发现机制并正确判决,
技能原文未载——本节即回填)

## T8. 环境摩擦（非框架责任）

- **launchSettings.json 覆盖端口**：`dotnet run` 读它，`ASPNETCORE_URLS` 被压过。
  验证/部署用 `--no-launch-profile`。
- **EF provider 版本对齐**：`Microsoft.EntityFrameworkCore.Sqlite` 版本须与目标框架一致。
- **软删后查询为空不是 bug**：全局过滤器隐藏 `ISoftDelete` 已删行；取证用 `IgnoreQueryFilters()`。

## T9. tid=0 / sub=0 哨兵——正整数门槛静默 401

**症状**： token 明明签发成功、claim 齐全, 请求却 401——尤其平台级/宿主级身份想用 `tid=0`
当"无租户/平台方"哨兵时。

**根因**： `CurrentSubjectResolver.TryReadPositiveId` 对 subject 与 tenant 都要求**严格正整数**
(`id > 0`——源码实证 security/PubSoft.Authentication)。tid=0 解析失败→主体解析整体返回 null
→认证中间件判未认证→401。**失败全程静默**, 日志里没有"0 被拒"的明示。

**姿势**： 平台方/宿主级身份用正整数哨兵(如 9000)并在身份面落字; 永远不要拿 0 当租户或主体 id。
排查 401 时先核 claim 值正整数性, 再核 claim 名方言(T5)。
(estate-r6 冷消费实证: 消费者实测撞出此陷阱并正确改用正整数哨兵——本节即回填)

## T10. Result 族双陷阱——撞名二义性 + 值类型臆测

**症状**： CS0104 `Result<>` 二义性(19例实证); CS0023 `?` 不能作用于 ResultError(8例);
编译红后反复修同一处还出新错。

**根因**： 两个独立臆测叠加——①你的项目/其他库有同名 `Result<>`, using 双引即撞车;
②`ResultError` 是 **readonly struct 值类型**不是可空 class, 永不为 null, `?.`/`!= null` 全部不适用。

**姿势**： 撞名用别名或全限定(`using PsResult = PubSoft.Core.Result<...>`), 不要双 using 硬碰;
判成败用 `result.IsOk`, Error 只在 IsOk=false 路径读(成功路径 Value/Error 访问 throw)。
精确形状见 cheatsheet「Result / ResultError 精确形状」节——先看再写, 不猜。
(Mac 开卷钻 deepseek 实证 27 例——本节即回填; 修复循环打地鼠形态见 cheatsheet 编译错误归并纪律)

## T11. 实体审计行"空值"两形态——一个是隐私默认，一个是脱敏生效

**症状 A**：审计行有属性名但前后值全空。
**根因**：`CaptureValues` 默认 false（隐私最小化）——框架测试 `Assert.False(...CaptureValues)` 钉死。
**姿势**：要值显式 `o.CaptureValues = true`；别以为是装配坏了去重造。

**症状 B**：值的位置是 "[REDACTED]"。
**根因**：不是 bug——敏感脱敏生效。`SensitiveProperties` 默认集覆盖 24 个凭证名
（PasswordHash/SecurityStamp/Token/ApiKey…），或属性标了 `[AuditSensitive]`。
**姿势**：自有敏感字段标 attribute 进保护；**别** `o.SensitiveProperties = new(){...}`
赋值式覆盖——那会清空默认集把 PasswordHash 曝回明文，正确姿势 `.Add(...)`。
ExtJson 聚合列无字段级脱敏——敏感数据别进 ExtJson，进了就把整列名加敏感集。
