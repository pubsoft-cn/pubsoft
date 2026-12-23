namespace PubSoft.Core;

/// <summary>
/// Stability tier of a public API surface - the tiered breakage promise the framework makes
/// per type, so consumers can choose their exposure instead of treating every alpha-wave
/// upgrade as uniformly unsafe. Enforcement is mechanical: PUBSOFT067 forbids a Stable type
/// from exposing less-stable or unrated types in its public signature.
/// </summary>
[ApiLevel(ApiStability.Stable, "0.1.0-alpha.33")]
public enum ApiStability
{
    /// <summary>
    /// Frozen within the major version: no breaking change, only additive evolution.
    /// Depending on a Stable type is depending on the strongest promise the framework makes.
    /// </summary>
    Stable = 0,

    /// <summary>
    /// May change between minor versions; every change is documented in the upgrade notes.
    /// The default tier for surfaces still converging toward their final shape.
    /// </summary>
    Preview = 1,

    /// <summary>
    /// May change shape or disappear in any wave without a deprecation window - consumers
    /// opt in knowing the surface is a probe, and feedback shapes what survives.
    /// </summary>
    Experimental = 2,
}
