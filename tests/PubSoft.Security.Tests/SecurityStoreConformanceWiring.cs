using PubSoft.Security;
using PubSoft.Security.Conformance;

namespace PubSoft.Core.Tests;

/// <summary>Conformance wiring: the in-process nonce store is always available.</summary>
public sealed class MemoryNonceStoreConformanceTests : NonceStoreConformance
{
    protected override INonceStore? TryCreateStore() => new MemoryNonceStore();
}

/// <summary>Conformance wiring: the in-process token denylist is always available.</summary>
public sealed class MemoryTokenDenylistConformanceTests : TokenDenylistConformance
{
    protected override ITokenDenylist? TryCreateDenylist() => new MemoryTokenDenylist();
}

/// <summary>Conformance wiring: the in-process refresh-token family store is always available.</summary>
public sealed class MemoryRefreshTokenFamilyStoreConformanceTests : RefreshTokenFamilyStoreConformance
{
    protected override IRefreshTokenFamilyStore? TryCreateStore() => new MemoryRefreshTokenFamilyStore();
}

/// <summary>Conformance wiring: the in-process subject revocation epoch store is always available.</summary>
public sealed class MemorySubjectRevocationEpochStoreConformanceTests : SubjectRevocationEpochStoreConformance
{
    protected override ISubjectRevocationEpochStore? TryCreateStore() => new MemorySubjectRevocationEpochStore();
}
