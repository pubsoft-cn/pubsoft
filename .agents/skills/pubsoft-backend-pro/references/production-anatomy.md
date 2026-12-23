# 生产宿主解剖学 — 完整态微服务的骨架、装配与管道

> 单实例能跑不等于多实例正确。本文是生产形态宿主的骨架解剖：解决方案分层、装配顺序、
> 管道位置——每一步的顺序本身就是语义，打乱即埋雷。lite 形态（单项目 minimal API 平铺）
> 只用于快速装配验证；副本、审计、升级波进入生产语义后，宿主必须是本文的**完整态多项目微服务**。

## 解决方案骨架（完整态 = 多项目，不是"大一点的单项目"）

```
Xxx.sln
├── src/
│   ├── Xxx.Domain/               实体/枚举/状态机/领域 invariant——零框架依赖
│   ├── Xxx.Domain.Shared/        跨层枚举与常量（不放行为）
│   ├── Xxx.Application/          用例编排——事务边界/权限判定在这层
│   ├── Xxx.Application.Contracts/ DTO 与接口——消费方契约，不暴露实体类型
│   ├── Xxx.EntityFrameworkCore/  DbContext/映射/迁移——不写业务规则
│   ├── Xxx.HttpApi/              控制器——薄委托 Application，不堆业务逻辑
│   └── Xxx.ClientSdk/            下游消费契约（薄 HTTP 封装）
├── host/
│   ├── Xxx.Host/                 Program.cs 装配与管道（本文主体，不放领域代码）
│   └── Xxx.DbMigrator/           独立可部署单元——见共发布纪律
└── tests/                        不变量测试按层对齐
```

**依赖方向（只能沿箭头，反向引用是分层崩坏的第一信号）：**

```
HttpApi → Application.Contracts（拿 DTO/接口）
Host    → HttpApi + Application + EntityFrameworkCore（装配枢纽，唯一全知者）
Application → Domain + Application.Contracts
EntityFrameworkCore → Domain
Domain  → 不引用任何项目（纯）
DbMigrator → EntityFrameworkCore（只干迁移，不引用 Host）
ClientSdk → 零服务端引用（类型自持有，防服务端内部型号外泄）
```

**每层实物对照**（什么文件该出现在哪——模型最常见的错层就是把 EF 映射写进 Domain、把业务规则堆进控制器）：

| 项目 | 该出现的文件 | 永远不该出现 |
|---|---|---|
| Domain | 实体类、封闭枚举、invariant 校验方法 | DbContext、HTTP 类型、DI 注册 |
| Application | 用例服务（`XxxAppService`）、事务边界、权限判定 | 裸 SQL、HTTP 关切 |
| EntityFrameworkCore | DbContext、`IEntityTypeConfiguration` 映射、Migrations | 业务规则、用例编排 |
| HttpApi | Controller（薄：接 DTO→调 Application→回 DTO） | EF 直接查询、业务判断 |
| Host | Program.cs、中间件件、appsettings、启动诊断装配 | 实体、业务逻辑 |
| DbMigrator | 独立 Program：`dotnet run` 或容器入口执行 `MigrateAsync` 即退 | 长期驻留逻辑 |

**为什么控制器而不是 minimal API**：完整态用 HttpApi 项目承载 controller——
filter 管道、激活检查、按层测试都以此为基础。minimal API 平铺是 lite 形态特征，
不是错——但它不是生产形态的载体。判断标准：这个服务会有第二个副本吗？会就走完整态，
骨架一步到位比分期改造便宜一个数量级。

## csproj 装配矩阵（lift 后：预引机制退役——框架直接入住隐式命名空间）

**dev.20261223+/alpha.33 起秩序翻了**：框架 lift 把全部 DI 注册/中间件扩展直接迁入
`Microsoft.Extensions.DependencyInjection`/`Microsoft.AspNetCore.Builder`——
微软 2022 规约禁止三方库占用这两个空间，框架权衡后**故意破例**：九轮对照钻实证
missing-namespace 是消费侧第一摩擦类（占编译错误六成以上），而 agent 时代的消费者
读的是反馈回路推给它的东西，不是文档——结构消除优于文档劝诫。
Host 项目 ImplicitUsings 天然预引这两个空间，于是**装配层零 PubSoft using 成为框架供给，
不再是消费侧工程**。`<Using Include>` 预引机制完成历史使命，退役。

```
Host（装配层）:
  <Project Sdk="Microsoft.NET.Sdk.Web">     ← Web SDK 隐式导入含 Microsoft.AspNetCore.Http
                                              (StatusCodes 免费) + 注册扩展两个隐式命名空间
  <ImplicitUsings>enable</ImplicitUsings>    ← 全部项目必须开, System.Linq 等平台族摩擦归零
  (无需任何 PubSoft 预引——注册/中间件扩展零 using 是框架供给;
   业务类型 using 走文件级显式, 显式即教学)

Application / Domain / Contracts（非装配层）:
  <Project Sdk="Microsoft.NET.Sdk">          ← 类库不碰 Web SDK
  <ImplicitUsings>enable</ImplicitUsings>
  <Using Include="PubSoft.Core" />           ← 保留项: Result/Guard/DomainException 是高频类型,
                                               层3 类型不享受隐式空间待遇, 预引仍是正净值;
                                               层内出现 EF/AspNet 命名空间需求=分层泄漏信号, 不是加 using
```

**包引用拓扑（lift 迁家后新版图——引错即 csproj 层雪崩）**：
- 审计持久化三件套 → `PubSoft.Auditing.EntityFrameworkCore`（原随 EFCore 原语包,已迁出）
- 权限/数据范围/refresh族/denylist 的 EF 提供器 → `PubSoft.Security.EntityFrameworkCore`
- 层级带常识：`PubSoft.{能力}`=技术无关契约+机制，`PubSoft.{能力}.{技术}`=提供器——
  自定义存储实现只引契约包，永远不被拖入 EF/Redis 依赖（capability/integration 带秩序,
  架构门机械执法）

**版本断层考古**：alpha.32 及以前注册扩展住各包根命名空间——消费旧包仍需预引或文件级
using（`PubSoft.{包名}`）；alpha.31 及以前更有五个子空间例外。钻探/考古场景按此处理。

## member 隔离适用边界（主体归属事实 vs 组织共享事实）

## member 隔离适用边界（主体归属事实 vs 组织共享事实）

`IMemberScoped` 的正确对象是**主体归属事实**——由某个 member 创建/拥有的记录
（工单、草稿、个人动作、私有配置）。隔离语义 = 所有者可见性，跨用户互相不可见。

**错误对象是组织共享事实**——台账、团队目录、知识库、配置基线、字典数据。
若给这类实体套 member 隔离：seed/基线数据不属于任何 member，对**所有**登录用户不可见，
共享语义直接被破坏。这类数据的可见性走**角色×scope 权限**，不做归属隔离。

判别问句：**这条记录的合法读者是"创建者本人"还是"组织内某角色"？**

```
创建者本人   → IMemberScoped，写入必须显式归属当前 member
组织角色     → 共享事实——不加 member 隔离，权限位控制读写面
```

红线：不要为了让守卫"看起来在工作"而给共享事实加隔离——守卫的正确性体现在**放对了地方**，
不是放得多。隔离错配的两个方向都是事故：该隔离没隔离 = 跨用户数据泄漏；
不该隔离乱隔离 = 基线数据全员工不可见且极难排查。

## 装配签名（services 顺序——先地基后验证）

```
1. 密钥/配置前置校验（非 dev 环境先炸，不做无用功）
   —— Jwt/加密主密钥长度不足直接 throw，在第一个服务注册之前
2. dev 限定 ValidateOnBuild + ValidateScopes——构造图错误编译期暴露
3. 基础设施地基：雪花 ID（workerId 走配置，永不硬编码）→ 追踪 → 事件
4. 状态件降级对：cache 与 distributed lock 必须同源——
   要么同 Redis 要么同进程内，禁止劈叉（cache Redis + lock 进程内
   = 防重放在多副本下失效而缓存看似正常，比全内存更危险）
5. denylist / 审计持久化 / 调度器 / EF defaults
6. 启动诊断三件套：姿态诊断 + 各能力连接诊断 + hosted service
   ——诊断注册在服务装配完成之后（它验证的是终态）
7. AddPubSoftControllerActivationCheck——控制器构造图启动期全验，
   构造失败在服务上线前显形（不是第一个请求才 500）
8. BinaryIntegrityProbe（build 后立即）——版本波二进制核验，
   依赖错配在第一个请求前显形
```

## 管道排序（每位置即语义——默写顺序而不是拷贝）

| 序 | 中间件 | 为什么在这个位置 |
|---|---|---|
| 1 | `UseForwardedHeaders` | client IP 真相之源——限流/审计全依赖它，晚一步全链拿到代理 IP |
| 2 | 压缩/路由基础 | 框架件 |
| 3 | `UsePubSoftCorrelationId` | 一切下游日志挂 trace——必须在任何会写日志的件之前 |
| 4 | `UseExceptionHandler` | 业务异常的形状化——在所有可能抛业务错的件之前 |
| 5 | `UsePubSoftAudit` | 需在 correlation 之后（要 trace id）且在认证之前——**匿名与被拒请求也是审计对象** |
| 6 | 网关限流 | 预认证资源防线——未认证流量必须被限流挡在认证开销之前。**内置限流（alpha.31 实证）是进程级滑动窗口**——多副本各自独立计数，N 副本×限额=实际放大 N 倍。集群配额须自研（Redis Lua fixed-window 类）或接入外部限流层；别让"每副本 300/min"变成集群 600/min 还自以为有防线 |
| 7 | 认证 | 过了限流才值得验签 |
| 8 | `UsePubSoftMemberScope` | **必须在认证之后**——claim 此刻才存在；在授权之前。**死陷阱**：只有注册 `AmbientMemberScopeContext` 才真正建立 scope——其他 `IMemberScopeContext` 实现下中间件**静默 no-op**（无警告无异常），表现为 member 行互相可见/写入全拒。装配后必须实测隔离生效，不依赖"没报错" |
| 9 | 授权/端点 | 业务面 |

开发限定端点用 `MapDevelopmentOnlyGet/Post`——生产结构性不存在，不靠记得关。

## 迁移共发布纪律

`DbMigrator` 镜像与宿主镜像**必须同批发布**。PubSoft 升级引入审计表列漂移时
（如新增列），旧迁移镜像+新宿主 = 写库报 unknown column 事故。
发布编排：**迁移先行 → 宿主滚动** → 任何时刻代码与 schema 互相兼容。
DbMigrator 是执行完即退的独立进程/容器——不是宿主内的 hosted service，
否则多副本启动时迁移并发互踩。

工程注记（第一次搭必踩）：migration 在 EF 项目而启动项目是 DbMigrator 时，
DbMigrator 必须引用 `Microsoft.EntityFrameworkCore.Design` 否则 `dotnet ef` 直接失败；
直接跑编译输出时确保 appsettings 被复制且 content root 指向输出目录——
否则项目目录/输出目录读到不同配置，迁移连错库。

## 实战注记（drill 实证收割）

**MVC 权限入口**：完整态用 controller——权限强制走 MVC filter 注册
（`PubSoft.AspNetCore` README 的 MVC 段），不是 minimal API 的 group filter。
Authorization 包 README 主标题是 minimal 路径，别走错门。

**权限模块 auto-registration 的拓扑次序**：embedded identity 组合宿主中，若注册 sink
依赖 client 建档行，client 建档 hosted service 必须先于 `AddPermissionModuleAutoRegistration()`
注册——hosted service 默认按 DI 注册顺序逐个启动，顺序错时 registrar fail-closed 终止是
正确行为；启用 `ServicesStartConcurrently` 后该顺序保证消失，存在此依赖时禁止开并发启动。
更强替代是 ensure-then-register sink：在 `RegisterAsync` 内以宿主自有的幂等事务边界
建档/校验 client 行，根除顺序依赖。
`FailureMode` 是拓扑函数而不是"非生产"标签：进程内嵌入 sink 保持 `Fail`；只有请求路径
enforcement 不读登记面的拓扑（如 claims-carried token）才可把 `Warn` 当长期生产姿态，
且必须配套登记失败告警与重启/重试/补偿闭环（registrar 只随启动运行一次）。

**PUBSOFT065 跨项目误报**：完整态结构（DbContext 在 EF 项目、注册在 Host）下，
分析器对引用程序集内的 context 误报"未配置审计持久化"——这是已知误报。
处理：最小范围 pragma 豁免 + 运行时验证审计行真实落库（用证据豁免，不是闭眼豁免）。

**审计行的 StatusCode 语义**：管道顺序下 exception handler 是 audit 外层——
下游异常行落库时响应尚未改写，可能是 `StatusCode=200 + FailureCode=RequestFailed`。
取证读 FailureCode 列，不看 StatusCode——异常行以 FailureCode 为准。

## 端点表面双层规范（成文法——此前是隐性惯例,代理摩擦实证后升格）

| 层 | 位置 | 成员 | 性质 |
|---|---|---|---|
| **业务合同面** | `/api/**` 唯一前缀 | 全部 controller/业务端点 | api-facts 抽取它、handoff 校验它、客户端消费它——它**是**合同 |
| **基础设施面** | 根级保留前缀 `/dev/*` `/docs/*` `/health*` | dev token/文档/健康检查 | **生产结构性缺席**（`MapDevelopmentOnly*` 非 Development 不映射），永不在 `/api` 下 |

- dev 脚手架住进 `/api` = 污染合同表面视觉完整性，api-facts 与消费者认知都要额外分辨
- 安全控制本体是结构性缺席不是路径隐蔽；但 hand-rolled `/dev/*` 端点绕开 helper 即失守——
  框架提供 `DevSurfaceGuard` 环境探针兜底（非 Development 环境发现 `/dev/*` 端点即炸，
  除非显式 opt-in `PubSoft:DevEndpoints:Enabled`），host 模板已接线
- 演示/代理配置按双前缀类对待：前端代理须同时盖 `/api` 与 dev 前缀（单 `/api` 规则必漏）

## 生产自查清单（机器可验——交付前逐条 grep）

```
骨架:
□ Xxx.sln 存在于仓库根——`dotnet build Xxx.sln -c Release` 一条命令全绿才是完工锚;
  逐 csproj 编译绿不算完工——无 sln = 无单一验收入口, CI/消费者/交接方全失锚
  (d3b 实证: 8 项目全对但无 sln, 验收断言找不到入口判 FAIL——对而无口=未完工)
  建制: dotnet new sln -n Xxx && dotnet sln add src/**/*.csproj host/**/*.csproj
□ 解决方案多项目分层,依赖方向无反向引用
□ 控制器薄委托——HttpApi 无 EF 直接查询/业务判断
□ DbMigrator 独立可部署,不驻留宿主
□ ClientSdk 零服务端项目引用
member 边界:
□ IMemberScoped 只加在主体归属事实上
□ 共享事实(台账/目录/知识/配置)未误加隔离,可见性走权限位
装配与管道:
□ UseForwardedHeaders 在一切 IP 依赖件之前
□ CorrelationId 在 ExceptionHandler 之前
□ 审计中间件在认证之前（匿名流量进审计）
□ 限流在认证之前（预认证防线）
□ UsePubSoftMemberScope 在认证之后、授权之前
□ cache 与 distributed lock 同源（无劈叉）
□ AddPubSoftControllerActivationCheck 已装配
□ client 建档 hosted service 先于权限模块 auto-registration（嵌入 identity 拓扑）
□ 权限登记 FailureMode 与拓扑匹配（Warn 仅用于 enforcement 不读登记面的形态）
□ workerId 来自配置且多副本互异（0-31）
□ 密钥无硬编码、非 dev 环境长度前置校验
□ BinaryIntegrityProbe 在 build 后立即执行
□ 认证故事归属显式定态（集成账号面/外部 IdP/未定阻塞）——三态路由见 identity-surface.md；集成态则五验全过（acceptance.md 第五目）
□ /dev/ 端点全部经 MapDevelopmentOnly*（生产无路由）
□ 存在 /dev/* 端点 ⇒ Program.cs 有 DevSurfaceGuard.Enforce 调用（grep 双锚互证）
□ ValidateOnBuild/ValidateScopes 仅 dev 开启
```

违反任意一条 = 一个确定的生产事故类，区别只是爆的时间。
