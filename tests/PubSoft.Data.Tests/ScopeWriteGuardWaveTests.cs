using Microsoft.EntityFrameworkCore;
using PubSoft.Domain;
using PubSoft.EntityFrameworkCore;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class ScopeWriteGuardWaveTests
{
    private sealed class Tenant(long? id) : ITenantContext { public long? TenantId { get; } = id; }
    private sealed class Member(long? id, bool scoped) : IMemberScopeContext { public long? MemberId { get; } = id; public bool IsMemberScoped { get; } = scoped; }

    private sealed class E : Entity<int>, IMultiTenant, IMemberScoped
    {
        public long? TenantId { get; set; }
        public long? MemberId { get; set; }
    }

    private sealed class Ctx(DbContextOptions<Ctx> o, ITenantContext t, IMemberScopeContext? m)
        : PubSoftDbContext(o, t, m)
    {
        public DbSet<E> Es => Set<E>();
    }

    private static Ctx Setup(long? tenant, long? member, bool scoped)
    {
        var c = new Ctx(
            new DbContextOptionsBuilder<Ctx>().UseSqlite("Data Source=:memory:").Options,
            new Tenant(tenant), new Member(member, scoped));
        c.Database.OpenConnection();
        c.Database.EnsureCreated();
        return c;
    }

    [Fact]
    public void AddedEntityWithForeignTenantIdIsRejected()
    {
        var c = Setup(7, null, false);
        c.Es.Add(new E { TenantId = 8 });
        // Host code assigning a foreign TenantId would otherwise silently persist cross-tenant.
        Assert.Throws<InvalidOperationException>(() => c.SaveChanges());
    }

    [Fact]
    public void AddedEntityWithForeignMemberIdIsRejected()
    {
        var c = Setup(7, 3, true);
        c.Es.Add(new E { MemberId = 9 });
        Assert.Throws<InvalidOperationException>(() => c.SaveChanges());
    }

    [Fact]
    public void NullMemberEntityWithUnboundScopeIsRejected()
    {
        // The audit reproduction: member scope active but no member bound must fail
        // closed - null == null previously passed the guard and emitted ghost rows.
        var c = Setup(7, null, true);
        c.Es.Add(new E { MemberId = null });
        Assert.Throws<InvalidOperationException>(() => c.SaveChanges());
    }

    [Fact]
    public void BoundMemberEntityWithUnboundScopeIsRejected()
    {
        var c = Setup(7, null, true);
        c.Es.Add(new E { MemberId = 3 });
        Assert.Throws<InvalidOperationException>(() => c.SaveChanges());
    }

    [Fact]
    public void NullMemberEntityOutsideMemberScopeStillPersists()
    {
        // Shared/system rows remain legitimate when no member scope is active.
        var c = Setup(7, null, false);
        c.Es.Add(new E { MemberId = null });
        c.SaveChanges();
        Assert.Single(c.Es);
    }

    [Fact]
    public void AddedEntityWithinScopePersists()
    {
        var c = Setup(7, 3, true);
        c.Es.Add(new E { MemberId = 3 });
        c.SaveChanges();
        var e = c.Es.Single();
        Assert.Equal(7, e.TenantId);
        Assert.Equal(3, e.MemberId);
    }

    [Fact]
    public void ModifiedEntityRescopedToForeignTenantIsRejected()
    {
        var c = Setup(7, null, false);
        var e = new E();
        c.Es.Add(e);
        c.SaveChanges();
        e.TenantId = 8;
        Assert.Throws<InvalidOperationException>(() => c.SaveChanges());
    }

    [Fact]
    public void ModifiedEntityRescopedToForeignMemberIsRejected()
    {
        var c = Setup(7, 3, true);
        var e = new E { MemberId = 3 };
        c.Es.Add(e);
        c.SaveChanges();
        e.MemberId = 9;
        Assert.Throws<InvalidOperationException>(() => c.SaveChanges());
    }

    [Fact]
    public void DeletedEntityWithExplicitForeignTenantIdIsRejected()
    {
        var c = Setup(7, null, false);
        c.Es.Remove(new E { Id = 99, TenantId = 8 });
        Assert.Throws<InvalidOperationException>(() => c.SaveChanges());
    }

    [Fact]
    public void LoadThenDeleteWithinScopePersists()
    {
        var c = Setup(7, null, false);
        var e = new E();
        c.Es.Add(e);
        c.SaveChanges();
        c.Es.Remove(e);
        c.SaveChanges();
        Assert.Empty(c.Es.IgnoreQueryFilters());
    }

    [Fact]
    public void NullTenantContextAllowsExplicitIds()
    {
        var c = Setup(null, null, false);
        c.Es.Add(new E { TenantId = 8, MemberId = 4 });
        c.SaveChanges();
        // Write path allows explicit ids in global context; the read filter still
        // scopes rows to the current tenant, so assert via the bypass.
        Assert.Single(c.Es.IgnoreQueryFilters());
    }
}
