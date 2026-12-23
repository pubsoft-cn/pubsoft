using PubSoft.Scheduling;
using PubSoft.Scheduling.Conformance;

namespace PubSoft.Core.Tests;

/// <summary>
/// Conformance wiring for the in-process state store. Tenant isolation is NOT claimed: the store
/// keys one process-wide keyspace, so state written for a job is visible under every tenant -
/// the documented structural constraint of the development/test-grade implementation.
/// </summary>
public sealed class MemorySchedulerStateStoreConformanceTests : SchedulerStateStoreConformance
{
    protected override IStateStore? TryCreateStore() => new MemoryStateStore();
}
