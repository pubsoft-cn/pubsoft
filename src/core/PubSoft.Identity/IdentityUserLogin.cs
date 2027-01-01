using PubSoft.Domain;

namespace PubSoft.Identity;

/// <summary>
/// External-login provider binding for an <see cref="IdentityUser"/> -- the row linking a
/// user to a third-party identity (WeChat/Alipay/...). App-scoped providers can issue a
/// different provider key for the same person under each application id, so the lookup tuple is
/// (LoginProvider, AppId, ProviderKey). One user may hold many bindings.
/// </summary>
public sealed class IdentityUserLogin : FullAuditedAggregateRoot
{
    private const int MaxProviderLength = 64;
    private const int MaxAppIdLength = 128;
    private const int MaxProviderKeyLength = 256;
    private const int MaxUnionIdLength = 256;
    private const int MaxDisplayNameLength = 128;

    /// <summary>
    /// Creates a legacy provider binding whose application scope is unknown.
    /// New app-scoped bindings should use <see cref="CreateAppScoped"/>; an empty
    /// <see cref="AppId"/> is the explicit legacy/unknown sentinel, not a valid new application id.
    /// </summary>
    public IdentityUserLogin(
        long id, long userId, string loginProvider, string providerKey,
        string? providerDisplayName = null, long? tenantId = null)
    {
        if (id <= 0)
            throw new ArgumentOutOfRangeException(nameof(id), "Login ID must be positive.");
        if (userId <= 0)
            throw new ArgumentOutOfRangeException(nameof(userId), "User ID must be positive.");
        if (tenantId is <= 0)
            throw new ArgumentOutOfRangeException(nameof(tenantId), "Tenant ID must be positive when specified.");

        Id = id;
        UserId = userId;
        TenantId = tenantId;
        SetProvider(loginProvider, providerKey);
        ProviderDisplayName = providerDisplayName;
    }

    private IdentityUserLogin() { }

    /// <summary>The user this binding belongs to.</summary>
    public long UserId { get; }
    /// <summary>Provider identifier (e.g. "wechat", "alipay") - keys the OAuth provider registry.</summary>
    public string LoginProvider { get; private set; } = string.Empty;
    /// <summary>
    /// Application id that scopes <see cref="ProviderKey"/> (mini-program/open-platform app id).
    /// Empty means a legacy binding whose application scope is not yet known; new app-scoped
    /// bindings must carry the real provider application id.
    /// </summary>
    public string AppId { get; private set; } = string.Empty;
    /// <summary>
    /// The user's unique id at the provider within <see cref="AppId"/> (typically the app-scoped openid).
    /// Do not substitute a cross-application union id when an app-scoped openid exists.
    /// </summary>
    public string ProviderKey { get; private set; } = string.Empty;
    /// <summary>Optional cross-application correlation id issued by the provider.</summary>
    public string? UnionId { get; private set; }
    /// <summary>Friendly provider-side name for UI.</summary>
    public string? ProviderDisplayName { get; private set; }

    /// <summary>Opaque provider-side payload (nickname, raw profile attributes, ...) -- not a key store.</summary>
    public string? ExtJson { get; set; }

    /// <summary>
    /// Creates a binding whose provider key is scoped to a concrete provider application.
    /// This is the required shape for multi-application providers: the same person may have
    /// different provider keys under different appIds, while <paramref name="unionId"/> is only
    /// an optional cross-application correlation key.
    /// </summary>
    public static IdentityUserLogin CreateAppScoped(
        long id, long userId, string loginProvider, string appId, string providerKey,
        string? unionId = null, string? providerDisplayName = null, long? tenantId = null)
    {
        var login = new IdentityUserLogin(id, userId, loginProvider, providerKey, providerDisplayName, tenantId);
        login.SetAppId(appId);
        login.SetUnionIdValue(unionId);
        return login;
    }

    /// <summary>
    /// Completes the application scope of a legacy binding exactly once. Existing scoped rows
    /// are immutable in their lookup identity; create a replacement binding for corrections.
    /// </summary>
    public void CompleteAppScope(string appId, string? unionId = null)
    {
        if (AppId.Length != 0)
            throw new InvalidOperationException("The application scope of this binding is already known.");
        ValidateUnionId(unionId);
        SetAppId(appId);
        if (unionId is not null)
            UnionId = unionId;
    }

    /// <summary>Records or corrects the provider-issued cross-application correlation id.</summary>
    public void SetUnionId(string unionId) => SetUnionIdValue(unionId);

    /// <summary>Updates the friendly provider-side name.</summary>
    public void SetProviderDisplayName(string? displayName)
    {
        if (displayName is { Length: > MaxDisplayNameLength })
            throw new ArgumentException($"Provider display names cannot exceed {MaxDisplayNameLength} characters.", nameof(displayName));
        ProviderDisplayName = displayName;
    }

    private void SetProvider(string loginProvider, string providerKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(loginProvider);
        ArgumentException.ThrowIfNullOrWhiteSpace(providerKey);
        if (loginProvider.Length > MaxProviderLength)
            throw new ArgumentException($"Login providers cannot exceed {MaxProviderLength} characters.", nameof(loginProvider));
        if (providerKey.Length > MaxProviderKeyLength)
            throw new ArgumentException($"Provider keys cannot exceed {MaxProviderKeyLength} characters.", nameof(providerKey));
        LoginProvider = loginProvider;
        ProviderKey = providerKey;
    }

    private void SetAppId(string appId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appId);
        if (appId.Length > MaxAppIdLength)
            throw new ArgumentException($"Provider application ids cannot exceed {MaxAppIdLength} characters.", nameof(appId));
        AppId = appId;
    }

    private void SetUnionIdValue(string? unionId)
    {
        ValidateUnionId(unionId);
        UnionId = unionId;
    }

    private static void ValidateUnionId(string? unionId)
    {
        if (unionId is null)
            return;
        ArgumentException.ThrowIfNullOrWhiteSpace(unionId);
        if (unionId.Length > MaxUnionIdLength)
            throw new ArgumentException($"Provider union ids cannot exceed {MaxUnionIdLength} characters.", nameof(unionId));
    }
}
