namespace PubSoft.Resilience.Http;

/// <summary>
/// Bounded response reads. Declared size limits checked after buffering the whole body do not
/// constrain memory - a hostile or broken endpoint can stream unbounded bytes first. These
/// helpers cap the stream while reading so the limit is real.
/// </summary>
public static class BoundedHttpContentExtensions
{
    /// <summary>Reads the content as a string, failing when the body exceeds <paramref name="maxBytes"/>.</summary>
    public static async Task<string> ReadAsStringBoundedAsync(
        this HttpContent content,
        int maxBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var bytes = await content.ReadAsByteArrayBoundedAsync(maxBytes, cancellationToken).ConfigureAwait(false);
        return System.Text.Encoding.UTF8.GetString(bytes);
    }

    /// <summary>Reads the content as bytes, failing when the body exceeds <paramref name="maxBytes"/>.</summary>
    public static async Task<byte[]> ReadAsByteArrayBoundedAsync(
        this HttpContent content,
        int maxBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (maxBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        if (content.Headers.ContentLength is long declared && declared > maxBytes)
            throw new InvalidOperationException($"Response body declares {declared} bytes, exceeding the {maxBytes}-byte cap.");

        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var buffer = new byte[Math.Min(maxBytes, 81920)];
        using var memory = new MemoryStream(maxBytes);
        var total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, maxBytes - total + 1)), cancellationToken).ConfigureAwait(false);
            if (read == 0)
                break;
            total += read;
            if (total > maxBytes)
                throw new InvalidOperationException($"Response body exceeds the {maxBytes}-byte cap.");
            memory.Write(buffer, 0, read);
        }
        return memory.ToArray();
    }
}
