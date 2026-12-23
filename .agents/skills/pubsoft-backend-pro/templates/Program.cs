// ═══════════════════════════════════════════════════════════════════════
// PubSoft 宿主骨架 — 编译+运行时实测版 (CRUD/权限/隔离/软删/审计双管道)
// 每个关键装配行标注了它预解的陷阱编号 (见 references/traps.md)
// 用法: 复制改造, 勿从空文件开始. 生产密钥走 env/secret, 此处 dev 固定字节仅演示.
// ⚠ 形态警告: 本文件是 miniapi 单项目形态——只用于装配验证/一次性探测, **不是交付形态**。
//   生产绑定交付(上生产/内部系统/多副本任一命中)=完整态多项目骨架+controller 宿主,
//   见 references/production-anatomy.md。把本形态当交付 = 小开形态回退, 是形态事故不是风格差异.
// ═══════════════════════════════════════════════════════════════════════
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
// lift 后新秩序: DI注册/中间件扩展全部住隐式命名空间——零 PubSoft using 即可装配;
// 以下 only 业务类型 using(层3), 各住其家照旧
using PubSoft.AspNetCore;                 // DevSurfaceGuard(静态类型,层3)
using PubSoft.Authentication;             // SubjectClaimDialect
using PubSoft.Authentication.Jwt;         // JwtSigning
using PubSoft.Authorization;              // PermissionFlags/PermissionGrant/RequirePermissionAttribute 等
using PubSoft.Core;                       // IIdGenerator
using PubSoft.Domain;                     // ITenantContext/IMemberScopeContext/AmbientXxx

var builder = WebApplication.CreateBuilder(args);

// ── 1. JWT 对称模式 — kid 钉扎两侧一致 (半配置=启动告警, 别留中间态) ──
var devKeyBytes = SHA256.HashData("dev-key-change-me"u8);   // >= 256bit, 不足启动即抛
var keyMaterial = JwtSigning.ImportSymmetricKey("dev-hs-1", devKeyBytes);  // 签发侧带 kid
const string issuer = "your-issuer";
const string audience = "your-api";

builder.Services.AddAuthentication("Bearer")
    .AddPubSoftJwtBearer(options =>
    {
        options.Issuer = issuer;
        options.Audience = audience;
        options.SymmetricKey = devKeyBytes;
        options.SymmetricKeyId = "dev-hs-1";    // ← 与签发侧 kid 精确一致! (T1)
    });
builder.Services.AddAuthorization();

// ── 2. 主体/租户/member 基础设施 ──
builder.Services.AddSingleton<ITenantContext>(new AmbientTenantContext());  // 单租户/dev: 框架原生环境租户 (PubSoft.Domain)
// 多租户生产: AddPubSoftTenantContext() (HttpContext 解析 tid claim). 框架没有 NullTenantContext — 别自己发明.
// ⚠ 多租户适配三联动(陷阱 T5/T6): ①下行 accessor 加 tenantClaimType:"tid" ②dev/token 载荷加 tid
//   ③授权记录 PermissionGrant 的 null 租户改为请求租户——缺一=静默全量 403/拒权, 无异常无日志.
builder.Services.AddSingleton<IMemberScopeContext>(new AmbientMemberScopeContext());
builder.Services.AddAuthenticatedSubjectAccessor("sub", issuer);         // ← 权限过滤器依赖 (缺了编译期就报警)
builder.Services.AddCurrentSubjectAccessor(                              // 富 claim 可选补充, 非替代
    new SubjectClaimDialect { SubjectId = "sub", Name = "name" }, issuer);
builder.Services.AddCurrentSubjectAuditActor();
builder.Services.AddPubSoftIdGenerator(workerId: 1);

// ── 3. 权限: 定义注册表 + 授予提供器 + 规范注册 (无缓存 — 位求值纳秒级) ──
builder.Services.AddSingleton(new PermissionDefinitionRegistry([new AppPermissionProvider()]));
builder.Services.AddSingleton<IPermissionGrantProvider, AppGrantProvider>();
builder.Services.AddPubSoftPermissionAuthorization();   // services 侧规范注册: PermissionAuthorizationService
//   + 启动验证器(缺 accessor/tenant/grants 启动即炸, 不等到首请求 500) — 手动 AddScoped 拿不到验证器!

// ── 4. 数据 + 审计 ──
builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite("Data Source=app.db"));
builder.Services.AddPubSoftAuditChangeCapture();
builder.Services.AddPubSoftEfCoreAuditPersistence<AppDbContext>();
builder.Services.AddPubSoftAudit(o =>                       // 自动挂载中间件, 无需再调 UsePubSoftAudit
{
    o.CaptureClientIp = true;    // 取证字段 opt-in (T3) — 隐私最小化默认全关
    o.CaptureUserAgent = true;
    o.CaptureActor = true;
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
    scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();

app.UseAuthentication();
app.UseAuthorization();

// ── 5. member 环境作用域: 框架机制, 勿手写 (手写变形是历史事故源) ──
// 同源铁律已由结构承载: 作用域与归属同走 ambient scope; 写入 MemberId 不等于作用域即运行时拒绝。
// 若用独立 member claim 归属, 传参 UsePubSoftMemberScope("member")——只此一处, 全局一致。
app.UsePubSoftMemberScope();   // 默认 "sub"; 必须在认证之后

// ── dev token 签发 (仅演示入口; 生产由认证服务签发) ──
// 框架门控机制: Development 外端点根本不注册 (结构上不存在, 不是文档约定"别用")。
// staging 确需时显式配置 PubSoft:DevEndpoints:Enabled=true (opt-in 入审查视野)。
app.MapDevelopmentOnlyPost("/dev/token", (long userId, string name) =>
{
    var token = JwtSigning.CreateAccessToken(keyMaterial, issuer, audience,
        new Dictionary<string, string> { ["sub"] = userId.ToString(), ["name"] = name },
        TimeSpan.FromHours(8));
    return Results.Ok(new { token });
});

// ── 业务端点: 组级挂权限过滤器, 端点级声明权限元数据 ──
var api = app.MapGroup("/api").RequireAuthorization().AddPubSoftPermissionAuthorization();

api.MapGet("/items", async (AppDbContext db, CancellationToken ct) =>
    Results.Ok(await db.Items.OrderByDescending(x => x.Id).Take(200).ToListAsync(ct)))
    .WithMetadata(new RequirePermissionAttribute("items", PermissionFlags.Query));

api.MapPost("/items", async (AppDbContext db, IIdGenerator ids, ItemCreate req,
    System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
{
    var item = new Item
    {
        Id = ids.NextId(),
        MemberId = long.Parse(user.FindFirst("sub")!.Value),  // ← 显式归属! 不依赖自动赋值 (T1)
        Title = req.Title
    };
    db.Items.Add(item);
    await db.SaveChangesAsync(ct);
    return Results.Created($"/api/items/{item.Id}", item);
}).WithMetadata(new RequirePermissionAttribute("items", PermissionFlags.Create));

// 软删: 自动转换 + 全局过滤器隐藏, 无需任何手写逻辑
api.MapDelete("/items/{id:long}", async (AppDbContext db, long id, CancellationToken ct) =>
{
    var item = await db.Items.FindAsync([id], ct);
    if (item is null) return Results.NotFound();
    db.Items.Remove(item);              // SaveChanges 内自动转软删
    await db.SaveChangesAsync(ct);
    return Results.NoContent();
}).WithMetadata(new RequirePermissionAttribute("items", PermissionFlags.Delete));

// purge — 陷阱 T4 的正确姿势: 物理删除必须 ExecuteDeleteAsync (Remove 永远只转软删).
// IgnoreQueryFilters 会连 member 过滤器一起关掉 — 谓词必须显式重申归属, 否则跨用户清档!
api.MapPost("/items/purge", async (AppDbContext db, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
{
    var memberId = long.Parse(user.FindFirst("sub")!.Value);
    var purged = await db.Items.IgnoreQueryFilters()
        .Where(x => x.IsDeleted && x.MemberId == memberId)   // ← member 谓词重申, 安全关键!
        .ExecuteDeleteAsync(ct);
    return Results.Ok(new { purged });
}).WithMetadata(new RequirePermissionAttribute("items", PermissionFlags.Delete));

// ── dev 表面环境探针: 全部端点映射之后、Run 之前接线 (BinaryIntegrityProbe 同款传播形态)。
// 手写 app.MapPost("/dev/...") 绕开 helper 时: 非 Development 启动即炸(除非显式 opt-in);
// Development 下自报家门(dev 表面在场提醒) — 勿删, 它是"脚手架混进生产"事故类的最后闸门。
// 完整态交付手写 Program.cs 同样适用, 接线是装配责任不是模板遗产(见 production-anatomy)。
DevSurfaceGuard.Enforce(app, app.Environment, builder.Configuration);

app.Run();

// 支撑类型见 templates/DomainAndInfra.cs (实体/权限提供器/授予提供器/DbContext)
public record ItemCreate(string Title);
