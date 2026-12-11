namespace PubSoft.Edge;


/// <summary>
/// Shared bounded envelope reading for the gateway pipeline. The rate-limit middleware
/// and the gateway both inspect the envelope before authentication, so every read is
/// capped at the configured maximum envelope size and a successfully parsed envelope is
/// handed over through <see cref="ParsedRequestItemKey"/> instead of being parsed twice.
/// </summary>
internal static class EdgeEnvelopeReader
{
    /// <summary><see cref="Microsoft.AspNetCore.Http.HttpContext.Items"/> key carrying the
    /// <see cref="EdgeRpcRequest"/> parsed upstream in the pipeline.</summary>
    public static readonly object ParsedRequestItemKey = new();

    /// <summary>
    /// Reads the stream into memory, stopping at <paramref name="maxBytes"/> + 1 bytes.
    /// Returns null when the stream exceeds the cap - the caller must not consume the rest.
    /// </summary>
    public static async Task<byte[]?> ReadBoundedAsync(Stream stream, int maxBytes, CancellationToken cancellationToken)
    {
        var output = new MemoryStream();
        var buffer = new byte[8192];
        var total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
            if (read == 0)
                break;
            total += read;
            if (total > maxBytes)
                return null;
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }
}
