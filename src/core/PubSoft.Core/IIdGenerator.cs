namespace PubSoft.Core;

/// <summary>Generates unique 64-bit ids. The default implementation is <see cref="SnowflakeIdGenerator"/>.</summary>
[ApiLevel(ApiStability.Stable, "0.1.0-alpha.14")]
public interface IIdGenerator
{
    /// <summary>Issues the next unique id.</summary>
    long NextId();
}
