using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace FamilyVideoStudio.Desktop.Playback;

public sealed class LibMpvPlayer : IDisposable
{
    private const int MpvFormatString = 1;
    private const int MpvFormatFlag = 3;
    private const int MpvFormatDouble = 5;
    private const int MpvEventShutdown = 1;
    private const int MpvEventLogMessage = 2;
    private const int MpvEventEndFile = 7;
    private const int MpvEventFileLoaded = 8;
    private const int MpvEventPropertyChange = 22;

    private static nint _libraryHandle;
    private nint _handle;
    private Thread? _eventThread;
    private volatile bool _disposed;
    private readonly object _sync = new();
    private string? _shaderFile;
    private int _activeShaderBrightness;
    private string? _loadedSinglePath;
    private double _pendingScrubSec = double.NaN;
    private int _scrubWorkerActive;

    public bool IsInitialized => _handle != 0;
    public bool IsPaused { get; private set; } = true;
    public double TimePos { get; private set; }
    public double Duration { get; private set; }

    public event Action<double>? PositionChanged;
    public event Action<bool>? PauseChanged;
    public event Action? FileLoaded;
    public event Action<string>? PlaybackError;

    public static bool TryProbeLibrary(out string? resolvedPath)
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "libmpv-2.dll"),
            Path.Combine(AppContext.BaseDirectory, "native", "libmpv-2.dll"),
            "libmpv-2.dll",
            "mpv-2.dll",
        };
        foreach (var candidate in candidates)
        {
            if (NativeLibrary.TryLoad(candidate, out var lib))
            {
                _libraryHandle = lib;
                resolvedPath = candidate;
                return true;
            }
        }
        resolvedPath = null;
        return false;
    }

    public bool Initialize(nint hwnd, out string? error, bool muteAudio = false)
    {
        error = null;
        if (!TryProbeLibrary(out _))
        {
            error = "libmpv-2.dll wurde nicht gefunden. Lege libmpv-2.dll neben die App oder in desktop/FamilyVideoStudio.Desktop/native/.";
            return false;
        }

        _handle = mpv_create();
        if (_handle == 0)
        {
            error = "libmpv-Kontext konnte nicht erstellt werden.";
            return false;
        }

        SetOption("wid", hwnd.ToInt64().ToString(CultureInfo.InvariantCulture));
        SetOption("vo", "gpu");
        SetOption("gpu-api", "d3d11");
        SetOption("gpu-context", "d3d11");
        SetOption("hwdec", "auto-safe");
        SetOption("load-scripts", "no");
        SetOption("ytdl", "no");
        SetOption("keep-open", "yes");
        SetOption("pause", "yes");
        SetOption("hr-seek", "yes");
        SetOption("hr-seek-framedrop", "yes");
        SetOption("audio-file-auto", "no");
        if (muteAudio)
        {
            SetOption("aid", "no");
            SetOption("ao", "null");
        }
        SetOption("osc", "no");
        SetOption("osd-level", "0");
        SetOption("idle", "yes");
        SetOption("input-default-bindings", "no");
        SetOption("input-vo-keyboard", "no");
        SetOption("demuxer-max-bytes", muteAudio ? "48MiB" : "150MiB");

        mpv_request_log_messages(_handle, "warn");

        var code = mpv_initialize(_handle);
        if (code < 0)
        {
            error = $"libmpv-Initialisierung fehlgeschlagen (Code {code}).";
            mpv_terminate_destroy(_handle);
            _handle = 0;
            return false;
        }

        mpv_observe_property(_handle, 1, "time-pos", MpvFormatDouble);
        mpv_observe_property(_handle, 2, "pause", MpvFormatFlag);
        mpv_observe_property(_handle, 3, "duration", MpvFormatDouble);

        _eventThread = new Thread(EventLoop) { IsBackground = true, Name = "libmpv-events" };
        _eventThread.Start();
        return true;
    }

    /// <param name="trackEdlPaths">Free sound tracks (ticket 32), mixed with the main sound at their own volume.</param>
    public void LoadEdl(string videoEdlPath, string? audioEdlPath, double? seekSeconds = null, bool autoPlay = false, string? subtitlePath = null,
        IReadOnlyList<string>? trackEdlPaths = null)
    {
        if (_handle == 0) return;
        lock (_sync)
        {
            _loadedSinglePath = null;
            SetPropertyFlag("pause", true);
            // Titles (Ticket 23) come as ASS subtitles, rendered by libass like in the export.
            SetPropertyString("sub-files", subtitlePath ?? "");
            SetPropertyString("sid", string.IsNullOrEmpty(subtitlePath) ? "no" : "auto");
            var tracks = string.IsNullOrEmpty(audioEdlPath) ? [] : trackEdlPaths ?? [];
            if (tracks.Count > 0)
            {
                // The video EDL has no sound, so the main sound is aid1 and the tracks follow; amix without normalising keeps every volume.
                SetPropertyString("audio-files", string.Join(Path.PathSeparator, tracks.Prepend(audioEdlPath!)));
                SetPropertyString("aid", "no");
                var inputs = string.Concat(Enumerable.Range(1, tracks.Count + 1).Select(i => $"[aid{i}]"));
                SetPropertyString("lavfi-complex", $"{inputs}amix=inputs={tracks.Count + 1}:duration=first:normalize=0[ao]");
            }
            else
            {
                SetPropertyString("lavfi-complex", "");
                SetPropertyString("audio-files", audioEdlPath ?? "");
                SetPropertyString("aid", string.IsNullOrEmpty(audioEdlPath) ? "no" : "auto");
            }
            _pendingSeek = seekSeconds.HasValue && seekSeconds.Value > 0 ? seekSeconds.Value : null;
            _pendingAutoPlay = autoPlay;
            _awaitingFileLoaded = true;
            Command("loadfile", videoEdlPath, "replace");
        }
    }

    /// <summary>Reads the subtitle file again after the titles changed, without reloading the video.</summary>
    public void ReloadSubtitles()
    {
        if (_handle == 0) return;
        lock (_sync)
            Command("sub-reload");
    }

    public void PreviewSourceAt(string filePath, double seekSeconds)
    {
        if (_handle == 0 || string.IsNullOrWhiteSpace(filePath)) return;
        var clamped = Math.Max(0.0, seekSeconds);
        if (!string.Equals(_loadedSinglePath, filePath, StringComparison.OrdinalIgnoreCase))
        {
            lock (_sync)
            {
                _loadedSinglePath = filePath;
                SetPropertyFlag("pause", true);
                SetPropertyString("lavfi-complex", "");
                SetPropertyString("audio-files", "");
                SetPropertyString("aid", "no");
                SetPropertyString("sub-files", "");
                SetPropertyString("sid", "no");
                _pendingSeek = clamped;
                _pendingAutoPlay = false;
                _awaitingFileLoaded = true;
                Command("loadfile", filePath, "replace");
            }
            return;
        }

        // Coalescing scrub seek: never blocks UI, never cancels in-flight decode, always jumps to latest position.
        Volatile.Write(ref _pendingScrubSec, clamped);
        if (Interlocked.CompareExchange(ref _scrubWorkerActive, 1, 0) == 0)
        {
            ThreadPool.QueueUserWorkItem(_ => DrainScrubQueue());
        }
    }

    private void DrainScrubQueue()
    {
        try
        {
            while (!_disposed && _handle != 0)
            {
                var target = Interlocked.Exchange(ref _pendingScrubSec, double.NaN);
                if (double.IsNaN(target))
                    break;
                Command("seek", target.ToString("0.000", CultureInfo.InvariantCulture), "absolute+exact");
            }
        }
        finally
        {
            Interlocked.Exchange(ref _scrubWorkerActive, 0);
            if (!double.IsNaN(Volatile.Read(ref _pendingScrubSec))
                && Interlocked.CompareExchange(ref _scrubWorkerActive, 1, 0) == 0)
            {
                ThreadPool.QueueUserWorkItem(_ => DrainScrubQueue());
            }
        }
    }

    private double? _pendingSeek;
    private bool _pendingAutoPlay;
    private volatile bool _awaitingFileLoaded;

    public void Play() => SetPropertyFlag("pause", false);
    public void Pause() => SetPropertyFlag("pause", true);
    public void TogglePause() => SetPropertyFlag("pause", !IsPaused);

    public void SeekAbsolute(double seconds)
    {
        if (_handle == 0) return;
        var clamped = Math.Max(0.0, seconds);
        Command("seek", clamped.ToString("0.000", CultureInfo.InvariantCulture), "absolute+exact");
        TimePos = clamped;
    }

    public void FrameStep(int direction)
    {
        if (_handle == 0) return;
        Pause();
        Command(direction >= 0 ? "frame-step" : "frame-back-step");
    }

    public void SetBrightnessPercent(int brightnessPercent, Func<int, string> shaderFactory)
    {
        if (_handle == 0 || brightnessPercent == _activeShaderBrightness)
            return;
        _activeShaderBrightness = brightnessPercent;

        if (brightnessPercent == 0)
        {
            SetPropertyString("glsl-shaders", "");
            return;
        }

        var tempDir = Path.Combine(Path.GetTempPath(), "FamilyVideoStudio", "shaders");
        Directory.CreateDirectory(tempDir);
        _shaderFile = Path.Combine(tempDir, $"brightness_{brightnessPercent}.glsl");
        File.WriteAllText(_shaderFile, shaderFactory(brightnessPercent), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        SetPropertyString("glsl-shaders", _shaderFile);
    }

    private void SetOption(string name, string value)
    {
        if (_handle == 0) return;
        mpv_set_option_string(_handle, name, value);
    }

    private void SetPropertyString(string name, string value)
    {
        if (_handle == 0) return;
        mpv_set_property_string(_handle, name, value);
    }

    private void SetPropertyFlag(string name, bool value)
    {
        if (_handle == 0) return;
        int flag = value ? 1 : 0;
        mpv_set_property(_handle, name, MpvFormatFlag, ref flag);
    }

    private void Command(params string[] args)
    {
        if (_handle == 0) return;
        var ptrs = new nint[args.Length + 1];
        try
        {
            for (var i = 0; i < args.Length; i++)
                ptrs[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            ptrs[args.Length] = 0;
            mpv_command(_handle, ptrs);
        }
        finally
        {
            for (var i = 0; i < args.Length; i++)
                if (ptrs[i] != 0) Marshal.FreeCoTaskMem(ptrs[i]);
        }
    }

    private void EventLoop()
    {
        while (!_disposed && _handle != 0)
        {
            var evPtr = mpv_wait_event(_handle, 0.25);
            if (evPtr == 0) continue;
            var ev = Marshal.PtrToStructure<MpvEvent>(evPtr);
            if (ev.EventId == 0) continue;
            if (ev.EventId == MpvEventShutdown) break;

            if (ev.EventId == MpvEventLogMessage && ev.Data != 0)
            {
                var log = Marshal.PtrToStructure<MpvEventLogMessageData>(ev.Data);
                var level = Marshal.PtrToStringUTF8(log.Level) ?? "";
                if (level is "error" or "fatal")
                {
                    var prefix = Marshal.PtrToStringUTF8(log.Prefix) ?? "mpv";
                    var text = (Marshal.PtrToStringUTF8(log.Text) ?? "").Trim();
                    if (!string.IsNullOrEmpty(text))
                        PlaybackError?.Invoke($"[{prefix}] {text}");
                }
            }
            else if (ev.EventId == MpvEventFileLoaded)
            {
                double? seekTo;
                bool autoPlay;
                lock (_sync)
                {
                    seekTo = _pendingSeek;
                    autoPlay = _pendingAutoPlay;
                    _pendingSeek = null;
                    _pendingAutoPlay = false;
                }
                if (seekTo.HasValue)
                    SeekAbsolute(seekTo.Value);
                _awaitingFileLoaded = false;
                if (autoPlay)
                    Play();
                FileLoaded?.Invoke();
            }
            else if (ev.EventId == MpvEventEndFile)
            {
                if (!_awaitingFileLoaded || ev.Error < 0)
                {
                    _awaitingFileLoaded = false;
                    IsPaused = true;
                    PauseChanged?.Invoke(true);
                }
            }
            else if (ev.EventId == MpvEventPropertyChange && ev.Data != 0)
            {
                var prop = Marshal.PtrToStructure<MpvEventProperty>(ev.Data);
                if (prop.Data == 0) continue;
                if (ev.ReplyUserData == 1 && prop.Format == MpvFormatDouble)
                {
                    if (_awaitingFileLoaded) continue;
                    var val = Marshal.PtrToStructure<double>(prop.Data);
                    if (double.IsFinite(val))
                    {
                        TimePos = val;
                        PositionChanged?.Invoke(val);
                    }
                }
                else if (ev.ReplyUserData == 2 && prop.Format == MpvFormatFlag)
                {
                    var paused = Marshal.ReadInt32(prop.Data) != 0;
                    IsPaused = paused;
                    PauseChanged?.Invoke(paused);
                }
                else if (ev.ReplyUserData == 3 && prop.Format == MpvFormatDouble)
                {
                    var dur = Marshal.PtrToStructure<double>(prop.Data);
                    if (double.IsFinite(dur)) Duration = dur;
                }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var h = _handle;
        _handle = 0;
        if (h != 0)
        {
            try { mpv_wakeup(h); } catch { }
            try { _eventThread?.Join(500); } catch { }
            try { mpv_terminate_destroy(h); } catch { }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEvent
    {
        public int EventId;
        public int Error;
        public ulong ReplyUserData;
        public nint Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEventProperty
    {
        public nint Name;
        public int Format;
        public nint Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEventLogMessageData
    {
        public nint Prefix;
        public nint Level;
        public nint Text;
        public int LogLevel;
    }

    [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_request_log_messages(
        nint ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string minLevel);

    [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint mpv_create();

    [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_initialize(nint ctx);

    [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void mpv_terminate_destroy(nint ctx);

    [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void mpv_wakeup(nint ctx);

    [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_set_option_string(
        nint ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

    [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_set_property_string(
        nint ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

    [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_set_property(
        nint ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        int format,
        ref int data);

    [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_observe_property(
        nint ctx,
        ulong replyUserData,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        int format);

    [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_command(nint ctx, nint[] args);

    [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint mpv_wait_event(nint ctx, double timeout);
}
