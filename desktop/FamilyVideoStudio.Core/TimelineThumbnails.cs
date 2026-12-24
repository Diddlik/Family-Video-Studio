using System.Security.Cryptography;
using System.Text;

namespace FamilyVideoStudio.Core;

/// <summary>One preview image: a video stream of a camera file at a source time in milliseconds.</summary>
public readonly record struct ThumbnailKey(string Path, int StreamIndex, int SourceMillis);

/// <summary>Where the camera tracks show preview images for the visible part of the timeline.</summary>
public static class ThumbnailPlanner
{
    /// <summary>Zoomed out further than one image per this many seconds, the tracks show no images.</summary>
    public const int MaxStepSeconds = 60;

    /// <summary>
    /// Distance between preview images in frames, from a fixed ladder so the images stay the same while zooming a
    /// little. Null when the view is zoomed out too far.
    /// </summary>
    public static int? StepFrames(TimelineViewport viewport, int fps, double thumbWidthPx, int maxStepSeconds = MaxStepSeconds)
    {
        fps = Math.Max(1, fps);
        int[] frameSteps = [1, 2, 5, 10];
        int[] secondSteps = [1, 2, 5, 10, 15, 30, 60, 120, 300];
        foreach (var step in frameSteps.Where(s => s < fps).Concat(secondSteps.Select(s => s * fps)))
        {
            if (step > maxStepSeconds * fps) return null;
            if (step * viewport.PixelsPerFrame >= thumbWidthPx) return step;
        }
        return null;
    }

    /// <summary>Multiples of the step that cover the visible range, including the image cut off at the left edge.</summary>
    public static IReadOnlyList<int> SlotFrames(TimelineViewport viewport, int stepFrames)
    {
        var slots = new List<int>();
        if (viewport.Map is { } map)
        {
            // Film view: images follow the film time, so removed ranges get none.
            for (var film = (int)Math.Floor(viewport.OffsetFrame / stepFrames) * stepFrames;
                 film < viewport.OffsetFrame + viewport.VisibleFrames && film < map.Length; film += stepFrames)
                slots.Add((int)map.ToConcert(film));
            return slots;
        }
        var first = (int)Math.Floor(viewport.VisibleStartFrame / stepFrames) * stepFrames;
        for (var frame = first; frame < viewport.VisibleEndFrame && frame < viewport.EndFrame; frame += stepFrames)
            slots.Add(frame);
        return slots;
    }

    /// <summary>The camera file and its source time for a concert frame, or null where the camera has no picture.</summary>
    public static ThumbnailKey? KeyAt(SyncReport sync, string recordingId, int frame)
    {
        if (!sync.Recordings.TryGetValue(recordingId, out var sources)) return null;
        foreach (var source in sources)
        {
            if (source.Video is not { } video || frame < video.StartFrame || frame >= video.EndFrame) continue;
            var rate = source.Rate > 0 ? source.Rate : 1.0;
            var seconds = (frame / (double)Math.Max(1, sync.Fps) - source.OffsetSeconds) / rate;
            return new ThumbnailKey(source.Path, video.StreamIndex, (int)Math.Round(Math.Max(0, seconds) * 1000));
        }
        return null;
    }
}

/// <summary>
/// In-memory cache of decoded preview images with a size limit (least recently used images go first) and a small
/// number of parallel loads. Requests are served newest first, and requests that left the view can be dropped
/// before they start, so scrolling never waits for images that are no longer needed.
/// </summary>
public sealed class ThumbnailCache<T> where T : class
{
    private readonly Func<ThumbnailKey, CancellationToken, Task<T?>> _load;
    private readonly int _capacity;
    private readonly int _maxConcurrent;
    private readonly Action<T>? _evicted;
    private readonly object _gate = new();
    private readonly Dictionary<ThumbnailKey, LinkedListNode<(ThumbnailKey Key, T Image)>> _items = new();
    private readonly LinkedList<(ThumbnailKey Key, T Image)> _recent = new();
    private readonly List<ThumbnailKey> _queue = [];
    private readonly HashSet<ThumbnailKey> _queued = [];
    private readonly HashSet<ThumbnailKey> _running = [];
    private readonly HashSet<ThumbnailKey> _failed = [];
    private readonly CancellationTokenSource _cts = new();

    public ThumbnailCache(
        Func<ThumbnailKey, CancellationToken, Task<T?>> load,
        int capacity = 400,
        int maxConcurrent = 2,
        Action<T>? evicted = null)
    {
        _load = load;
        _capacity = Math.Max(1, capacity);
        _maxConcurrent = Math.Max(1, maxConcurrent);
        _evicted = evicted;
    }

    /// <summary>Raised on a worker thread after an image arrived.</summary>
    public event Action? Loaded;

    public int Count { get { lock (_gate) return _items.Count; } }
    public int PendingCount { get { lock (_gate) return _queue.Count + _running.Count; } }

    /// <summary>The cached image, or null while it is loading (the load is started if needed).</summary>
    public T? Get(ThumbnailKey key)
    {
        lock (_gate)
        {
            if (_items.TryGetValue(key, out var node))
            {
                _recent.Remove(node);
                _recent.AddFirst(node);
                return node.Value.Image;
            }
            if (!_failed.Contains(key) && !_running.Contains(key) && _queued.Add(key))
                _queue.Add(key);
        }
        Pump();
        return null;
    }

    /// <summary>Drops queued requests that are not in <paramref name="wanted"/>. Running loads finish normally.</summary>
    public void KeepOnly(IReadOnlySet<ThumbnailKey> wanted)
    {
        lock (_gate)
        {
            _queue.RemoveAll(key => !wanted.Contains(key));
            _queued.IntersectWith(_queue);
        }
    }

    /// <summary>Stops all loads; images in memory are released through the eviction callback.</summary>
    public void Clear()
    {
        List<T> released;
        lock (_gate)
        {
            _queue.Clear();
            _queued.Clear();
            _failed.Clear();
            released = _recent.Select(item => item.Image).ToList();
            _recent.Clear();
            _items.Clear();
        }
        if (_evicted is not null)
        {
            foreach (var image in released) _evicted(image);
        }
    }

    private void Pump()
    {
        while (true)
        {
            ThumbnailKey key;
            lock (_gate)
            {
                if (_running.Count >= _maxConcurrent || _queue.Count == 0) return;
                key = _queue[^1]; // newest request first
                _queue.RemoveAt(_queue.Count - 1);
                _queued.Remove(key);
                _running.Add(key);
            }
            _ = RunAsync(key);
        }
    }

    private async Task RunAsync(ThumbnailKey key)
    {
        T? image = null;
        try
        {
            image = await _load(key, _cts.Token).ConfigureAwait(false);
        }
        catch (Exception) when (!_cts.IsCancellationRequested)
        {
            // A broken file must not stop the other images; the key counts as failed below.
        }
        catch (OperationCanceledException)
        {
        }

        T? evicted = null;
        lock (_gate)
        {
            _running.Remove(key);
            if (image is null)
            {
                _failed.Add(key);
            }
            else if (!_items.ContainsKey(key))
            {
                _items[key] = _recent.AddFirst((key, image));
                if (_items.Count > _capacity && _recent.Last is { } last)
                {
                    _recent.RemoveLast();
                    _items.Remove(last.Value.Key);
                    evicted = last.Value.Image;
                }
            }
        }
        if (evicted is not null) _evicted?.Invoke(evicted);
        if (image is not null) Loaded?.Invoke();
        Pump();
    }
}

/// <summary>
/// Local copies of preview images as JPEG files. The key contains path, size and modification time of the camera
/// file. The camera file is only read by ffmpeg, never written.
/// </summary>
public static class ThumbnailDiskStore
{
    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FamilyVideoStudio", "cache", "thumbnails");

    public static string CacheFilePath(string cacheDirectory, ThumbnailKey key, int width)
    {
        var info = new FileInfo(key.Path);
        var identity = info.Exists ? $"{info.Length}|{info.LastWriteTimeUtc.Ticks}" : "missing";
        var text = $"{Path.GetFullPath(key.Path)}|{identity}|{key.StreamIndex}|{key.SourceMillis}|{width}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32].ToLowerInvariant();
        return Path.Combine(cacheDirectory, hash[..2], $"{hash}.jpg");
    }

    public static async Task<byte[]?> GetOrCreateAsync(
        string cacheDirectory,
        ThumbnailKey key,
        int width,
        Func<CancellationToken, Task<byte[]?>> grab,
        CancellationToken cancellationToken = default)
    {
        var path = CacheFilePath(cacheDirectory, key, width);
        if (File.Exists(path))
        {
            try
            {
                return await File.ReadAllBytesAsync(path, cancellationToken);
            }
            catch (IOException)
            {
                // Fall through and grab again.
            }
        }
        var bytes = await grab(cancellationToken);
        if (bytes is null || bytes.Length == 0) return null;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + $".{Guid.NewGuid():N}.tmp";
        await File.WriteAllBytesAsync(temp, bytes, cancellationToken);
        File.Move(temp, path, overwrite: true);
        return bytes;
    }
}
