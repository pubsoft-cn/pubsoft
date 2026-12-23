namespace PubSoft.Core;

/// <summary>
/// Declares the stability tier and first-introduced framework version of a public type or
/// member. Types without the annotation are unrated: they make no promise, and PUBSOFT067
/// treats a reference to them from a Stable signature as a violation - the honest reading of
/// "no promise given". Adoption is leaf-first: annotate dependency-free types Stable, then
/// let the tier climb the dependency graph as surfaces prove themselves across waves.
/// </summary>
[AttributeUsage(AttributeTargets.All, Inherited = false, AllowMultiple = false)]
[ApiLevel(ApiStability.Stable, "0.1.0-alpha.33")]
public sealed class ApiLevelAttribute : Attribute
{
    /// <summary>Declares the tier; <paramref name="since"/> is the framework version that first shipped the annotated symbol.</summary>
    public ApiLevelAttribute(ApiStability stability, string since)
    {
        if (string.IsNullOrWhiteSpace(since))
            throw new ArgumentException("API level declarations must state the introducing version.", nameof(since));
        Stability = stability;
        Since = since;
    }

    /// <summary>The promised stability tier.</summary>
    public ApiStability Stability { get; }

    /// <summary>Framework version that first shipped the annotated symbol.</summary>
    public string Since { get; }

    /// <summary>
    /// Version the surface is scheduled to turn <see cref="ApiStability.Stable"/> - meaningful
    /// only for <see cref="ApiStability.Preview"/>, and a commitment device rather than a guarantee.
    /// </summary>
    public string? ScheduledStable { get; init; }
}
