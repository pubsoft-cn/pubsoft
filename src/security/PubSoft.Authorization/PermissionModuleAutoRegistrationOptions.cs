namespace PubSoft.Authorization;


/// <summary>Failure handling for permission module auto-registration.</summary>
public enum PermissionModuleRegistrationFailureMode
{
    /// <summary>Abort host startup when module registration fails (default - fail closed).</summary>
    Fail,

    /// <summary>
    /// Log the failure and continue startup; valid only as a deliberate topology decision when
    /// request-path enforcement does not depend on the registration surface and the host has
    /// monitoring plus a restart/retry/reconciliation path.
    /// </summary>
    Warn
}

/// <summary>How multiple registration sinks are selected.</summary>
public enum PermissionModuleRegistrationSinkResolution
{
    /// <summary>Invoke every registered sink in dependency-injection registration order (default).</summary>
    All,

    /// <summary>Invoke only the first registered sink; retained for compatibility with the original behavior.</summary>
    First
}

/// <summary>Options for permission module auto-registration.</summary>
public sealed class PermissionModuleAutoRegistrationOptions
{
    /// <summary>How registration failures are handled. Defaults to <see cref="PermissionModuleRegistrationFailureMode.Fail"/>.</summary>
    public PermissionModuleRegistrationFailureMode FailureMode { get; set; } = PermissionModuleRegistrationFailureMode.Fail;
    /// <summary>How multiple sinks are selected. Defaults to <see cref="PermissionModuleRegistrationSinkResolution.All"/>.</summary>
    public PermissionModuleRegistrationSinkResolution SinkResolution { get; set; } = PermissionModuleRegistrationSinkResolution.All;
}
