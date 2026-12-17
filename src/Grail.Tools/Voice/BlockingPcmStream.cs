using System.Collections.Concurrent;

namespace Grail.Tools.Voice;

/// <summary>
/// Thread-safe, bounded blocking stream that feeds PCM chunks from <c>IAudioInputDevice</c>
/// into <c>System.Speech.Recognition.SpeechRecognitionEngine</c> without opening the microphone twice.
/// </summary>
internal sealed class BlockingPcmStream : Stream
{
    private const int MaxQueuedChunks = 32; // ~3.2s safety cap at 100ms chunks

    private readonly ConcurrentQueue<byte[]> _queue = new();
    private readonly SemaphoreSlim _dataAvailable = new(0);
    private readonly CancellationTokenSource _closeCts = new();
    private byte[]? _current;
    private int _currentOffset;
    private bool _disposed;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public void Enqueue(ReadOnlySpan<byte> pcmBytes)
    {
        if (_disposed || pcmBytes.IsEmpty)
        {
            return;
        }

        while (_queue.Count >= MaxQueuedChunks)
        {
            _ = _queue.TryDequeue(out _);
        }

        _queue.Enqueue(pcmBytes.ToArray());
        try
        {
            _dataAvailable.Release();
        }
        catch (ObjectDisposedException)
        {
            // Ignore.
        }
    }

    public void Clear()
    {
        while (_queue.TryDequeue(out _))
        {
            // Drain stale chunks.
        }

        _current = null;
        _currentOffset = 0;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        while (!_disposed && !_closeCts.IsCancellationRequested)
        {
            if (_current is not null && _currentOffset < _current.Length)
            {
                int toCopy = Math.Min(count, _current.Length - _currentOffset);
                Buffer.BlockCopy(_current, _currentOffset, buffer, offset, toCopy);
                _currentOffset += toCopy;
                if (_currentOffset >= _current.Length)
                {
                    _current = null;
                    _currentOffset = 0;
                }

                return toCopy;
            }

            if (_queue.TryDequeue(out byte[]? next))
            {
                _current = next;
                _currentOffset = 0;
                continue;
            }

            try
            {
                _dataAvailable.Wait(_closeCts.Token);
            }
            catch (OperationCanceledException)
            {
                return 0;
            }
            catch (ObjectDisposedException)
            {
                return 0;
            }
        }

        return 0;
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (disposing)
        {
            try { _closeCts.Cancel(); } catch { /* ignore */ }
            Clear();
            _dataAvailable.Dispose();
            _closeCts.Dispose();
        }

        base.Dispose(disposing);
    }
}
