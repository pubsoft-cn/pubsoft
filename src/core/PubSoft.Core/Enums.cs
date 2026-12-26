namespace PubSoft.Core;

/// <summary>Gender marker for identity data.</summary>
[ApiLevel(ApiStability.Preview, "0.1.0-alpha.12")]
public enum Gender
{
    /// <summary>Unspecified.</summary>
    Unknown = 0,
    /// <summary>Male.</summary>
    Male = 1,
    /// <summary>Female.</summary>
    Female = 2
}
