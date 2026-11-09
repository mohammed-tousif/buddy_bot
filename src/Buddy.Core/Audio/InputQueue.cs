namespace Buddy.Core.Audio;

public enum InputKind { Audio, ActivityStart, ActivityEnd, AudioStreamEnd, Video }

public readonly record struct InputItem(InputKind Kind, byte[]? Audio)
{
    public static InputItem Chunk(byte[] pcm) => new(InputKind.Audio, pcm);
    /// <summary>A JPEG screen frame; at most one is queued at a time (a newer frame replaces an unsent older one).</summary>
    public static InputItem Frame(byte[] jpeg) => new(InputKind.Video, jpeg);
    public static readonly InputItem Start = new(InputKind.ActivityStart, null);
    public static readonly InputItem End = new(InputKind.ActivityEnd, null);
    public static readonly InputItem StreamEnd = new(InputKind.AudioStreamEnd, null);
}

/// <summary>
/// Bounded microphone → network queue. When full, the oldest *audio* chunk is dropped; activity markers are
/// never dropped so turn boundaries stay consistent. <see cref="Clear"/> bumps a generation counter so a chunk
/// racing with a clear (for example during mic mute) can never be read afterwards.
/// </summary>
public sealed class InputQueue
{
    private readonly object _gate = new();
    private readonly LinkedList<(long Generation, InputItem Item)> _items = new();
    private readonly SemaphoreSlim _signal = new(0);
    private int _audioCount;
    private long _generation;

    public InputQueue(int maxAudioChunks) => MaxAudioChunks = maxAudioChunks;

    public int MaxAudioChunks { get; }
    public long DroppedChunks { get; private set; }
    public long Generation => Interlocked.Read(ref _generation);

    public int Count { get { lock (_gate) return _items.Count; } }
    public int AudioCount { get { lock (_gate) return _audioCount; } }

    /// <summary>Enqueue tagged with the generation observed by the producer; stale items are rejected.</summary>
    public bool Enqueue(InputItem item, long? expectedGeneration = null)
    {
        lock (_gate)
        {
            if (expectedGeneration is { } g && g != _generation) return false;
            if (item.Kind == InputKind.Video)
            {
                for (var node = _items.First; node is not null; node = node.Next)
                    if (node.Value.Item.Kind == InputKind.Video) { _items.Remove(node); break; }
            }
            if (item.Kind == InputKind.Audio)
            {
                if (_audioCount >= MaxAudioChunks)
                {
                    for (var node = _items.First; node is not null; node = node.Next)
                    {
                        if (node.Value.Item.Kind != InputKind.Audio) continue;
                        _items.Remove(node);
                        _audioCount--;
                        DroppedChunks++;
                        break;
                    }
                }
                _audioCount++;
            }
            _items.AddLast((_generation, item));
        }
        _signal.Release();
        return true;
    }

    public void Clear()
    {
        lock (_gate)
        {
            _generation++;
            _items.Clear();
            _audioCount = 0;
        }
    }

    public bool TryDequeue(out InputItem item)
    {
        lock (_gate)
        {
            while (_items.First is { } node)
            {
                _items.RemoveFirst();
                if (node.Value.Item.Kind == InputKind.Audio) _audioCount--;
                if (node.Value.Generation != _generation) continue;
                item = node.Value.Item;
                return true;
            }
        }
        item = default;
        return false;
    }

    public async ValueTask<InputItem> DequeueAsync(CancellationToken ct)
    {
        while (true)
        {
            if (TryDequeue(out var item)) return item;
            await _signal.WaitAsync(ct).ConfigureAwait(false);
        }
    }
}
