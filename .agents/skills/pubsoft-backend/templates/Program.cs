// ═══════════════════════════════════════════════════════════════════════
// PubSoft 宿主骨架 — 编译+运行时实测版 (CRUD/权限/隔离/软删/审计双管道)
// 每个关键装配行标注了它预解的陷阱编号 (见 references/traps.md)
// 用法: 复制改造, 勿从空文件开始. 生产密钥走 env/secret, 此处 dev 固定字节仅演示.
// ═══════════════════════════════════════════════════════════════════════
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using PubSoft.AspNetCore;
using PubSoft.AspNetCore.Auditing;
using PubSoft.AspNetCore.Authentication;
using PubSoft.AspNetCore.Authorization;
using PubSoft.Authentication;
using PubSoft.Authentication.Jwt;
using PubSoft.Authentication.Jwt.AspNetCore;
using PubSoft.Core;
using PubSoft.DependencyInjection;
using PubSoft.EntityFrameworkCore.Auditing;
using PubSoft.Authorization;
using PubSoft.Domain;
using PubSoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// ── 1. JWT 对称模式 — kid 钉扎两侧一致 (预解 T1: 静默401) ──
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
// 多租户生产: AddPubSoftTenantContext() (HttpContext 解析). 框架没有 NullTenantContext — 别自己发明.
builder.Services.AddSingleton<IMemberScopeContext>(new AmbientMemberScopeContext());
builder.Services.AddAuthenticatedSubjectAccessor("sub", issuer);         // ← 权限过滤器依赖 (预解 T2)
builder.Services.AddCurrentSubjectAccessor(                              // 富 claim 可选补充, 非替代
    new SubjectClaimDialect { SubjectId = "sub", Name = "name" }, issuer);
builder.Services.AddCurrentSubjectAuditActor();
builder.Services.AddPubSoftIdGenerator(workerId: 1);

// ── 3. 权限: 定义注册表 + 授予提供器 (无缓存 — 位求值纳秒级) ──
builder.Services.AddSingleton(new PermissionDefinitionRegistry([new AppPermissionProvider()]));
builder.Services.AddSingleton<IPermissionGrantProvider, AppGrantProvider>();
builder.Services.AddScoped<PermissionAuthorizationService>();

// ── 4. 数据 + 审计 ──
builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite("Data Source=app.db"));
builder.Services.AddPubSoftAuditChangeCapture();
builder.Services.AddPubSoftEfCoreAuditPersistence<AppDbContext>();
builder.Services.AddPubSoftAudit(o =>                       // 自动挂载中间件, 选项从此进 (T9)
{
    o.CaptureClientIp = true;    // 取证字段 opt-in (T5) — 隐私最小化默认全关
    o.CaptureUserAgent = true;
    o.CaptureActor = true;
});
// ⚠️ 不要再调 app.UsePubSoftAudit() — 显式挂载会以默认全关选项压制此配置 (T9)

var app = builder.Build();

using (var scope = app.Services.CreateScope())
    scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();

app.UseAuthentication();
app.UseAuthorization();

// ── 5. member 环境作用域中间件: 认证后按 sub 设置 AsyncLocal (T3 的基础设施半) ──
app.Use(async (ctx, next) =>
{
    var memberCtx = ctx.RequestServices.GetRequiredService<IMemberScopeContext>();
    if (memberCtx is AmbientMemberScopeContext ambient &&
        long.TryParse(ctx.User.FindFirst("sub")?.Value, out var memberId))
    {
        using (ambient.Change(memberId, isMemberScoped: true))
        {
            await next();
            return;
        }
    }
    await next();
});

// 审计中间件已由 AddPubSoftAudit 自动挂载 — 无需 UsePubSoftAudit (T9)

// ── dev token 签发 (仅演示入口; 生产由认证服务签发) ──
app.MapPost("/dev/token", (long userId, string name) =>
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
        MemberId = long.Parse(user.FindFirst("sub")!.Value),  // ← 显式归属! 不依赖自动赋值 (T3)
        Title = req.Title
    };
    db.Items.Add(item);
    await db.SaveChangesAsync(ct);
    return Results.Created($"/api/items/{item.Id}", item);
}).WithMetadata(new RequirePermissionAttribute("items", PermissionFlags.Create));

// 软删: 自动转换 + 全局过滤器隐藏, 无需任何手写逻辑 (T6)
api.MapDelete("/items/{id:long}", async (AppDbContext db, long id, CancellationToken ct) =>
{
    var item = await db.Items.FindAsync([id], ct);
    if (item is null) return Results.NotFound();
    db.Items.Remove(item);              // SaveChanges 内自动转软删
    await db.SaveChangesAsync(ct);
    return Results.NoContent();
}).WithMetadata(new RequirePermissionAttribute("items", PermissionFlags.Delete));

// purge — 陷阱 T7 的正确姿势: RemoveRange+SaveChanges 会被拦截成又一次软删 (UPDATE),
// 返回的 purged 计数说谎! 必须 ExecuteDeleteAsync (绕过 SaveChanges 拦截管道).
// 且 IgnoreQueryFilters 会连 member 过滤器一起关掉 — 谓词必须显式重申归属, 否则跨用户清档!
api.MapPost("/items/purge", async (AppDbContext db, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
{
    var memberId = long.Parse(user.FindFirst("sub")!.Value);
    var purged = await db.Items.IgnoreQueryFilters()
        .Where(x => x.IsDeleted && x.MemberId == memberId)   // ← member 谓词重申, 安全关键!
        .ExecuteDeleteAsync(ct);
    return Results.Ok(new { purged });
}).WithMetadata(new RequirePermissionAttribute("items", PermissionFlags.Delete));

app.Run();

// 支撑类型见 templates/DomainAndInfra.cs (实体/权限提供器/授予提供器/DbContext)
public record ItemCreate(string Title);
