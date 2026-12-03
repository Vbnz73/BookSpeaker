namespace BookSpeaker.Formats.Security;

/// <summary>
/// Обёртка над потоком, жёстко ограничивающая число реально прочитанных байт
/// (защита от zip-бомб даже при поддельном размере в заголовке архива).
/// </summary>
internal sealed class BoundedReadStream : Stream
{
    private readonly Stream _inner;
    private readonly long _maxBytes;
    private readonly string _limitExceededMessage;
    private long _bytesRead;

    public BoundedReadStream(Stream inner, long maxBytes, string? limitExceededMessage = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        if (maxBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        }

        _maxBytes = maxBytes;
        _limitExceededMessage = limitExceededMessage
            ?? $"Превышен допустимый объём распакованных данных ({maxBytes / (1024 * 1024)} МБ).";
    }

    public long TotalBytesRead => _bytesRead;

    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => _bytesRead;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var read = _inner.Read(buffer, offset, count);
        AccountBytes(read);
        return read;
    }

    public override int Read(Span<byte> buffer)
    {
        var read = _inner.Read(buffer);
        AccountBytes(read);
        return read;
    }

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        var read = await _inner.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
        AccountBytes(read);
        return read;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        AccountBytes(read);
        return read;
    }

    private void AccountBytes(int count)
    {
        if (count <= 0)
        {
            return;
        }

        _bytesRead += count;
        if (_bytesRead > _maxBytes)
        {
            throw new BookFormatException(_limitExceededMessage);
        }
    }

    public override void Flush() => _inner.Flush();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _inner.Dispose();
        }

        base.Dispose(disposing);
    }

    public override ValueTask DisposeAsync() => _inner.DisposeAsync();
}
