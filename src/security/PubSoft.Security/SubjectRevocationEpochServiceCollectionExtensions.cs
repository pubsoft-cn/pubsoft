using Microsoft.Extensions.DependencyInjection.Extensions;
using PubSoft.Security;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>DI registration for subject revocation epoch stores.</summary>
public static class SubjectRevocationEpochServiceCollectionExtensions
{
    /// <summary>
    /// Registers the bounded in-process <see cref="ISubjectRevocationEpochStore"/>. Single-instance
    /// deployments only - register a shared implementation (e.g. Redis) for multi-instance, or
    /// revocation events never reach sibling validator instances.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="maxEntries">Hard cap on retained entries.</param>
    public static IServiceCollection AddPubSoftMemorySubjectRevocationEpochStore(this IServiceCollection services, int maxEntries = 100_000)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEntries, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxEntries, 1_000_000);
        services.TryAddSingleton<ISubjectRevocationEpochStore>(_ => new MemorySubjectRevocationEpochStore(maxEntries));
        return services;
    }
}
