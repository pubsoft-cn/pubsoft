using Xunit;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PubSoft.Domain;
using PubSoft.EntityFrameworkCore;
using PubSoft.Scheduling;
using PubSoft.Scheduling.Conformance;
using PubSoft.Scheduling.EntityFrameworkCore;

namespace PubSoft.Core.Tests;

/// <summary>
/// Conformance wiring for the EF Core state store over SQLite in-memory. Tenant isolation is
/// claimed: the store derives a tenant scope per operation from the ambient context.
/// </summary>
public sealed class EfCoreSchedulerStateStoreConformanceTests : SchedulerStateStoreConformance, IDisposable
{
    private ServiceProvider? _provider;
    private SqliteConnection? _connection;
    private ConformanceTenantContext? _tenantContext;

    protected override bool SupportsTenantIsolation => true;

    protected override void SwitchTenant(long? tenantId)
    {
        Assert.NotNull(_tenantContext);
        _tenantContext.TenantId = tenantId;
    }

    protected override IStateStore? TryCreateStore()
    {
        if (_provider is not null)
            return _provider.GetRequiredService<IStateStore>();

        // xunit creates one class instance per case, so the per-instance connection, tenant
        // context, and provider never leak across cases.
        _connection = new SqliteConnection($"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        _connection.Open();
        _tenantContext = new ConformanceTenantContext(null);
        var services = new ServiceCollection();
        services.AddDbContext<ConformanceStateDbContext>(options => options.UseSqlite(_connection));
        services.AddSingleton<ITenantContext>(_tenantContext);
        services.AddPubSoftEfCoreSchedulerStateStore<ConformanceStateDbContext>();
        _provider = services.BuildServiceProvider();
        using (var scope = _provider.CreateScope())
            scope.ServiceProvider.GetRequiredService<ConformanceStateDbContext>().Database.EnsureCreated();
        return _provider.GetRequiredService<IStateStore>();
    }

    public void Dispose()
    {
        _provider?.Dispose();
        _connection?.Dispose();
    }

    private sealed class ConformanceStateDbContext(DbContextOptions<ConformanceStateDbContext> options, ITenantContext tenantContext)
        : PubSoftDbContext(options, tenantContext)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.ConfigurePubSoftSchedulerState();
        }
    }

    private sealed class ConformanceTenantContext(long? tenantId) : ITenantContext
    {
        public long? TenantId { get; set; } = tenantId;
    }
}
