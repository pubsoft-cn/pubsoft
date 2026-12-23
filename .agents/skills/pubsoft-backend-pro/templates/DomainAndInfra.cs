// ═══════════════════════════════════════════════════════════════════════
// 领域 + 基础设施支撑类型 — 与 Program.cs 配套
// 全部签名经 pubsoft 源码核对
// 关键纪律: long Snowflake 主键 (禁 GUID) · IMemberScoped 显式归属 · 权限定义为 record
// ═══════════════════════════════════════════════════════════════════════
using Microsoft.EntityFrameworkCore;
using PubSoft.Authorization;
using PubSoft.Domain;
using PubSoft.EntityFrameworkCore;
using PubSoft.Auditing.EntityFrameworkCore;   // ConfigurePubSoftAuditPersistence 在这(lift 后新包)

// ── 实体: 接口即契约, 框架行为由接口驱动 ──
public class Item : IMemberScoped, ISoftDelete     // IMultiTenant 按需追加 (TenantId 自动赋值)
{
    public long Id { get; set; }                   // Snowflake, ValueGenerated.Never
    public long? MemberId { get; set; }            // IMemberScoped — 写入时必须显式赋值!
    public string Title { get; set; } = "";

    // ISoftDelete 三件套, 一个不能少 (注意: 不是 ISoftDeletable, 成员是 DeleterId/DeletionTime)
    public bool IsDeleted { get; set; }
    public long? DeleterId { get; set; }
    public DateTime? DeletionTime { get; set; }
}

// 便利基类备选: FullAuditedEntity<TKey> 已内置 Id/ISoftDelete 三件套 (PubSoft.Domain),
// 需要审计字段一体化时直接继承它而不是手实现接口——两条路互斥:
// 继承后严禁再声明 Id/IsDeleted/DeleterId/DeletionTime (隐藏警告+语义重复)

// ── DbContext: 基座构造注入租户/member 上下文, 行为自动生效 ──
public class AppDbContext(
    DbContextOptions<AppDbContext> options,
    ITenantContext tenantContext,
    IMemberScopeContext? memberScope = null,
    ISaveChangesHook? saveChangesHook = null)   // ← 必须声明并透传 (漏了编译期 PUBSOFT063 报警)
    : PubSoftDbContext(options, tenantContext, memberScope, saveChangesHook: saveChangesHook)
{
    public DbSet<Item> Items => Set<Item>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);        // ← 必须调用! 全局过滤器/软删配置在此 (漏了 PUBSOFT064)
        modelBuilder.ConfigurePubSoftAuditPersistence();   // ← 审计表的真正来源 (漏了 PUBSOFT065)
        modelBuilder.Entity<Item>().Property(x => x.Id).ValueGeneratedNever();
    }
}

// ── 权限定义: record + GetDefinitions(), 注册期验证, 无 magic string ──
// (注意: 不是 Define/AddModule 形态 — PermissionDefinition 是 sealed record,
//  required ModuleKey/Flags/DisplayName; ApiPaths/FrontendRoutes 可携带全栈投影)
public class AppPermissionProvider : IPermissionDefinitionProvider
{
    public IReadOnlyList<PermissionDefinition> GetDefinitions() =>
    [
        new PermissionDefinition
        {
            ModuleKey = "items",
            DisplayName = "条目",
            Flags = PermissionFlags.Query | PermissionFlags.Create | PermissionFlags.Modify | PermissionFlags.Delete,
            Description = "业务条目模块"
            // 可选: ApiPaths = ["/api/items"], FrontendRoutes = ["/items"] — 菜单/路由同源投影
        }
    ];
    // 重复 (ClientCode, ModuleKey, Flags, ExtFlag) 组合在 PermissionDefinitionRegistry 构造期爆炸 — fail-fast 在最早期
}

// ── 授予提供器: 演示用内存版 — 生产接库表/目录服务 ──
// 签名: (long subjectId, long? tenantId, CancellationToken) → IReadOnlyList<PermissionGrant>
public class AppGrantProvider : IPermissionGrantProvider
{
    public Task<IReadOnlyList<PermissionGrant>> GetGrantsAsync(
        long subjectId, long? tenantId, CancellationToken cancellationToken)
    {
        // 演示: 统一授予; 真实场景按 subjectId 查库. 无 admin bypass, 未授予即拒绝.
        // 例外演示: subjectId==99 只读 (验证 403 语义用)
        var flags = subjectId == 99
            ? PermissionFlags.Query
            : PermissionFlags.Query | PermissionFlags.Create | PermissionFlags.Modify | PermissionFlags.Delete;
        IReadOnlyList<PermissionGrant> grants = [new PermissionGrant(null, "items", flags)];
        return Task.FromResult(grants);
    }
}
