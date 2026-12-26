using Xunit;

namespace PubSoft.Core.Tests;

public sealed class ApiLevelWaveTests
{
    [Fact]
    public void EveryPublicCoreTypeCarriesAnExplicitApiLevel()
    {
        var unrated = typeof(ApiStability).Assembly.GetExportedTypes()
            .Where(type => type.GetCustomAttributes(typeof(ApiLevelAttribute), inherit: false).Cast<ApiLevelAttribute>().SingleOrDefault() is null)
            .Select(type => type.FullName)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.True(unrated.Length == 0, "Unrated public types: " + string.Join(", ", unrated));
    }

    [Fact]
    public void LeafStabilityTiersMatchTheDocumentedCoreSplit()
    {
        var stable = new HashSet<Type>
        {
            typeof(ApiLevelAttribute),
            typeof(ApiResponse),
            typeof(ApiResponse<>),
            typeof(ApiStability),
            typeof(BoundedCostAttribute),
            typeof(BoundedJitter),
            typeof(DomainException),
            typeof(GateEmptyPolicy),
            typeof(GateResult),
            typeof(IIdGenerator),
            typeof(IpAllowList),
            typeof(JsonAllowList),
            typeof(PagedResultDto<>),
            typeof(RegistersServicesAttribute),
            typeof(RequiresServicesAttribute),
            typeof(Result<>),
            typeof(ResultError),
            typeof(SnowflakeIdGenerator),
        };
        var preview = new HashSet<Type>
        {
            typeof(Gender),
            typeof(Guard),
            typeof(ISpecification<>),
            typeof(Money),
            typeof(Specification<>),
        };

        foreach (var type in typeof(ApiStability).Assembly.GetExportedTypes())
        {
            if (stable.Contains(type))
                Assert.Equal(ApiStability.Stable, LevelOf(type));
            else if (preview.Contains(type))
                Assert.Equal(ApiStability.Preview, LevelOf(type));
            else
                Assert.Fail($"Public type {type.FullName} has no deliberate stability-tier expectation in this test.");
        }
    }

    private static ApiStability LevelOf(Type type)
        => type.GetCustomAttributes(typeof(ApiLevelAttribute), inherit: false)
            .Cast<ApiLevelAttribute>()
            .Single()
            .Stability;
}
