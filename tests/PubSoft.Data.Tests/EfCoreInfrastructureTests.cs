using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PubSoft.EntityFrameworkCore;
using PubSoft.Identity;
using Xunit;

namespace PubSoft.Core.Tests;

public sealed class EfCoreInfrastructureTests
{
    private sealed class IdentityMappingContext(DbContextOptions<IdentityMappingContext> options) : DbContext(options)
    {
        public DbSet<IdentityUserLogin> UserLogins => Set<IdentityUserLogin>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.ConfigurePubSoftIdentityUserLogins();
    }

    [Fact]
    public async Task IdentityLoginMappingAppliesAppScopeColumnsAndIndexes()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        var ct = TestContext.Current.CancellationToken;
        await connection.OpenAsync(ct);
        var options = new DbContextOptionsBuilder<IdentityMappingContext>()
            .UseSqlite(connection)
            .Options;

        await using (var setup = new IdentityMappingContext(options))
        {
            await setup.Database.EnsureCreatedAsync(ct);
        }

        await using var db = new IdentityMappingContext(options);
        db.UserLogins.Add(IdentityUserLogin.CreateAppScoped(
            1, 11, "demo-provider", "demo-app", "app-open-id", unionId: "union-1", tenantId: 7));
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        var roundTrip = await db.UserLogins.SingleAsync(ct);
        Assert.Equal("demo-app", roundTrip.AppId);
        Assert.Equal("union-1", roundTrip.UnionId);
        Assert.Equal("app-open-id", roundTrip.ProviderKey);

        var columnRows = await db.Database.SqlQuery<ColumnRow>(
            $"SELECT name, type, [notnull] AS NotNullFlag FROM pragma_table_info('pubsoft_identity_user_login')")
            .ToListAsync(ct);
        var columns = columnRows.ToDictionary(row => row.Name, StringComparer.Ordinal);
        Assert.Equal(("TEXT", 1), (columns[nameof(IdentityUserLogin.AppId)].Type, columns[nameof(IdentityUserLogin.AppId)].NotNullFlag));
        Assert.Equal(("TEXT", 0), (columns[nameof(IdentityUserLogin.UnionId)].Type, columns[nameof(IdentityUserLogin.UnionId)].NotNullFlag));

        var indexes = await db.Database.SqlQuery<IndexRow>(
            $"SELECT name AS Name, [unique] AS IsUniqueFlag FROM pragma_index_list('pubsoft_identity_user_login')")
            .ToListAsync(ct);
        var indexShapes = new List<(IndexRow Row, string[] Columns)>();
        foreach (var index in indexes)
        {
            indexShapes.Add((index, await IndexColumnsAsync(db, index.Name, ct)));
        }

        var uniqueIndex = indexShapes.Single(row =>
            row.Row.IsUniqueFlag != 0 &&
            row.Columns.SequenceEqual(["TenantId", "LoginProvider", "AppId", "ProviderKey"]));
        Assert.Equal("IX_pubsoft_identity_user_login_TenantId_LoginProvider_AppId_ProviderKey", uniqueIndex.Row.Name);
        Assert.Contains(indexShapes, row =>
            row.Row.IsUniqueFlag == 0 &&
            row.Columns.SequenceEqual(["TenantId", "LoginProvider", "UnionId"]));
    }

    private static async Task<string[]> IndexColumnsAsync(DbContext db, string indexName, CancellationToken cancellationToken)
    {
        var rows = await db.Database.SqlQuery<IndexColumnRow>(
            $"SELECT name AS Name FROM pragma_index_info({indexName})")
            .ToListAsync(cancellationToken);
        return rows.Select(row => row.Name).ToArray();
    }

    private sealed record ColumnRow(string Name, string Type, long NotNullFlag);
    private sealed record IndexRow(string Name, long IsUniqueFlag);
    private sealed record IndexColumnRow(string Name);
}
