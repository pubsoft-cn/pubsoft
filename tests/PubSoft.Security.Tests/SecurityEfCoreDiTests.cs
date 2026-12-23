using Microsoft.Extensions.DependencyInjection;
using PubSoft.Authorization;
using PubSoft.Domain;
using PubSoft.EntityFrameworkCore;
using PubSoft.Security.EntityFrameworkCore;
using Xunit;

namespace PubSoft.Security.Tests;

public sealed class SecurityEfCoreDiTests
{
    private sealed class Tenant : ITenantContext { public long? TenantId => null; }
    private sealed class Ctx(Microsoft.EntityFrameworkCore.DbContextOptions<Ctx> o) : PubSoftDbContext(o, new Tenant()) { }

    [Fact]
    public void GrantProviderRegistered()
    {
        var s = new ServiceCollection().AddPubSoftEfCorePermissionGrantProvider<Ctx>();
        Assert.Contains(s, d => d.ServiceType == typeof(IPermissionGrantProvider) && d.ImplementationType == typeof(EfCorePermissionGrantProvider<Ctx>));
    }

    [Fact]
    public void GrantManagerAndScopeProviderRegistered()
    {
        var s = new ServiceCollection()
            .AddPubSoftEfCorePermissionGrantManager<Ctx>()
            .AddPubSoftEfCoreRoleDataScopeProvider<Ctx>();
        Assert.Contains(s, d => d.ServiceType == typeof(EfCorePermissionGrantManager<Ctx>));
        Assert.Contains(s, d => d.ServiceType == typeof(IRoleDataScopeProvider));
    }
}
