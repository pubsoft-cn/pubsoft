using System.Text;

namespace PubSoft.AspNetCore;


/// <summary>Tee stream for response-body audit capture: every write passes through to the
/// underlying stream untouched while a prefix of the bytes is mirrored into a bounded capture
/// buffer. Never buffers the full response - streaming and large responses pass through with
/// constant memory; capture stops at the byte budget and overflow is recorded so the caller
/// can mark the excerpt as truncated.</summary>
internal sealed class AuditResponseTeeStream : Stream
{
    private readonly Stream _inner;
    private readonly byte[] _capture;
    private readonly int _budget;
    private int _captured;
    private bool _overflow;

    public AuditResponseTeeStream(Stream inner, int byteBudget)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _budget = byteBudget;
        _capture = new byte[byteBudget];
    }

    /// <summary>Bytes mirrored into the capture buffer (at most the budget).</summary>
    public int CapturedCount => _captured;
    /// <summary>Whether more bytes were written than the budget could hold.</summary>
    public bool Overflowed => _overflow;

    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => _inner.CanSeek;
    public override bool CanWrite => _inner.CanWrite;
    public override long Length => _inner.Length;
    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    /// <summary>Decodes the captured prefix as UTF-8 with replacement fallback - a multi-byte
    /// character split at the budget boundary degrades to U+FFFD rather than throwing.</summary>
    public string GetCapturedText()
        => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false)
            .GetString(_capture, 0, _captured);

    public override void Write(byte[] buffer, int offset, int count)
    {
        Capture(buffer.AsSpan(offset, count));
        _inner.Write(buffer, offset, count);
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        Capture(buffer);
        _inner.Write(buffer);
    }

    public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        Capture(buffer.AsSpan(offset, count));
        await _inner.WriteAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        Capture(buffer.Span);
        await _inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
    }

    // Writes are the capture surface; everything else delegates verbatim.
    public override void Flush() => _inner.Flush();
    public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);
    public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
    public override void SetLength(long value) => _inner.SetLength(value);

    private void Capture(ReadOnlySpan<byte> bytes)
    {
        if (_captured >= _budget)
        {
            if (bytes.Length > 0)
                _overflow = true;
            return;
        }
        var take = Math.Min(bytes.Length, _budget - _captured);
        bytes.Slice(0, take).CopyTo(_capture.AsSpan(_captured));
        _captured += take;
        if (take < bytes.Length)
            _overflow = true;
    }
}
