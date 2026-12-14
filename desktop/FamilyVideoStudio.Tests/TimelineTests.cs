using System.Diagnostics;
using System.Security.Cryptography;
using FamilyVideoStudio.Core;
using Xunit;
using Xunit.Abstractions;

namespace FamilyVideoStudio.Tests;

/// <summary>Ticket 13: timeline viewport, culling, snapping, redo, waveform and thumbnail caches.</summary>
public sealed class TimelineTests(ITestOutputHelper output)
{
    private const int Fps = 25;
    private const int Hour = 60 * 60 * Fps; // 90 000 frames

    [Fact]
    public void Viewport_starts_with_the_whole_project_visible()
    {
        var view = new TimelineViewport(0, Hour, 1000);

        Assert.Equal(1.0, view.Zoom, 6);
        Assert.Equal(0, view.XToFrame(0));
        Assert.Equal(Hour, view.XToFrame(1000));
        Assert.Equal(500, view.FrameToX(Hour / 2), 6);
        Assert.Equal(0, view.VisibleStartFrame, 6);
        Assert.Equal(Hour, view.VisibleEndFrame, 6);
    }

    [Fact]
    public void Zoom_reaches_single_frames_for_a_one_hour_concert()
    {
        var view = new TimelineViewport(0, Hour, 1000);

        view.SetZoom(double.MaxValue, 0);

        Assert.True(view.IsFrameLevel);
        Assert.Equal(TimelineViewport.MaxPixelsPerFrame, view.PixelsPerFrame, 6);
        // Neighbouring frames are a full frame width apart, so each pixel column maps to exactly one frame.
        Assert.Equal(24, view.FrameToX(1) - view.FrameToX(0), 6);
        Assert.Equal(0, view.XToFrame(11));
        Assert.Equal(1, view.XToFrame(13));
    }

    [Fact]
    public void Zooming_keeps_the_frame_under_the_pointer_in_place()
    {
        var view = new TimelineViewport(0, Hour, 1000);
        var anchorFrame = view.XToFrame(300);

        view.ZoomAt(40, 300);

        Assert.Equal(40, view.Zoom, 6);
        Assert.Equal(anchorFrame, view.XToFrame(300));
    }

    [Fact]
    public void Zoom_to_selection_shows_the_range_with_a_margin_and_fit_shows_everything()
    {
        var view = new TimelineViewport(0, Hour, 1000);

        view.ZoomToRange(45_000, 45_500);

        Assert.InRange(view.VisibleStartFrame, 44_900, 45_000);
        Assert.InRange(view.VisibleEndFrame, 45_500, 45_600);

        view.FitAll();
        Assert.Equal(0, view.VisibleStartFrame, 6);
        Assert.Equal(Hour, view.VisibleEndFrame, 6);
    }

    [Fact]
    public void Zoom_to_a_tiny_range_stops_at_frame_level_and_never_scrolls_past_the_project()
    {
        var view = new TimelineViewport(0, Hour, 1000);

        view.ZoomToRange(Hour - 2, Hour);

        Assert.Equal(TimelineViewport.MaxPixelsPerFrame, view.PixelsPerFrame, 6);
        Assert.Equal(Hour, view.VisibleEndFrame, 6);
    }

    [Fact]
    public void Follow_pages_only_when_the_playhead_leaves_the_right_edge()
    {
        var view = new TimelineViewport(0, Hour, 1000);
        view.SetZoom(view.MaxZoom / 10, 0); // 2.4 px per frame, about 417 frames visible

        Assert.False(view.Follow(100));
        Assert.Equal(0, view.VisibleStartFrame, 6);

        Assert.True(view.Follow(400));
        var x = view.FrameToX(400);
        Assert.InRange(x, 0, 1000 * 0.1);

        // Jumping back (seek) also brings the playhead into view.
        Assert.True(view.Follow(10));
        Assert.InRange(view.FrameToX(10), 0, 1000);
    }

    [Fact]
    public void Ruler_counts_frames_when_zoomed_in_and_minutes_when_zoomed_out()
    {
        var view = new TimelineViewport(0, Hour, 1000);
        Assert.Equal(600 * Fps, view.RulerStepFrames(Fps, 90)); // 1000 px for one hour: one label per 10 min

        view.SetZoom(double.MaxValue, 0);
        Assert.Equal(5, view.RulerStepFrames(Fps, 90)); // 24 px per frame: one label every 5 frames
    }

    private static List<FrameSpan> Shots(int count, int length) =>
        Enumerable.Range(0, count).Select(i => new FrameSpan { StartFrame = i * length, EndFrame = (i + 1) * length }).ToList();

    [Fact]
    public void Culling_returns_only_the_spans_that_touch_the_visible_range()
    {
        var shots = Shots(500, 200); // 0–100 000

        var (first, end) = TimelineCulling.VisibleRange(shots, s => s.StartFrame, s => s.EndFrame, 1_050, 1_650);

        Assert.Equal(5, first);  // 1 000–1 200
        Assert.Equal(9, end);    // last visible is 1 600–1 800 (index 8)
    }

    [Fact]
    public void Culling_handles_views_outside_the_spans_and_empty_lists()
    {
        var shots = Shots(10, 100);

        Assert.Equal((0, 10), TimelineCulling.VisibleRange(shots, s => s.StartFrame, s => s.EndFrame, -50, 5_000));
        var (first, end) = TimelineCulling.VisibleRange(shots, s => s.StartFrame, s => s.EndFrame, 2_000, 3_000);
        Assert.Equal(first, end);
        Assert.Equal((0, 0), TimelineCulling.VisibleRange(new List<FrameSpan>(), s => s.StartFrame, s => s.EndFrame, 0, 10));
    }

    [Fact]
    public void Culling_detects_lists_that_are_not_sorted_so_the_caller_can_draw_everything()
    {
        var shots = Shots(10, 100);
        Assert.True(TimelineCulling.IsSortedAndDisjoint(shots, s => s.StartFrame, s => s.EndFrame));

        (shots[0], shots[9]) = (shots[9], shots[0]);
        Assert.False(TimelineCulling.IsSortedAndDisjoint(shots, s => s.StartFrame, s => s.EndFrame));

        var overlapping = Shots(3, 100);
        overlapping[0].EndFrame = 150;
        Assert.False(TimelineCulling.IsSortedAndDisjoint(overlapping, s => s.StartFrame, s => s.EndFrame));
    }

    private static DraftDocument SnapDraft() => new()
    {
        Video =
        [
            new MediaSpan { StartFrame = 0, EndFrame = 1_000, Recording = "a" },
            new MediaSpan { StartFrame = 1_000, EndFrame = 2_500, Recording = "b" },
            new MediaSpan { StartFrame = 2_500, EndFrame = 4_000, Recording = "a" },
        ],
        Cuts = [new FrameSpan { StartFrame = 3_000, EndFrame = 3_200 }],
    };

    [Fact]
    public void Snap_targets_cover_playhead_clip_edges_removed_ranges_selection_and_scenes()
    {
        var targets = TimelineSnapping.CollectTargets(
            SnapDraft(), playheadFrame: 1_777, selection: (500, 700), sceneBoundaries: [3_600]);

        Assert.Contains(targets, t => t.Frame == 1_777 && t.Kind == SnapKind.Playhead);
        Assert.Contains(targets, t => t.Frame == 1_000 && t.Kind == SnapKind.ClipEdge);
        Assert.Contains(targets, t => t.Frame == 2_500 && t.Kind == SnapKind.ClipEdge);
        Assert.Contains(targets, t => t.Frame == 3_000 && t.Kind == SnapKind.CutEdge);
        Assert.Contains(targets, t => t.Frame == 3_200 && t.Kind == SnapKind.CutEdge);
        Assert.Contains(targets, t => t.Frame == 500 && t.Kind == SnapKind.Selection);
        Assert.Contains(targets, t => t.Frame == 700 && t.Kind == SnapKind.Selection);
        Assert.Contains(targets, t => t.Frame == 3_600 && t.Kind == SnapKind.Scene);
        Assert.Equal(targets.OrderBy(t => t.Frame).Select(t => t.Frame), targets.Select(t => t.Frame));
    }

    [Fact]
    public void Dragging_an_edge_does_not_snap_to_its_own_starting_position()
    {
        var targets = TimelineSnapping.CollectTargets(SnapDraft(), playheadFrame: 0, selection: null, sceneBoundaries: null, excludeFrame: 1_000);

        Assert.DoesNotContain(targets, t => t.Frame == 1_000);
    }

    [Fact]
    public void Snap_moves_to_the_nearest_target_within_the_tolerance()
    {
        var targets = TimelineSnapping.CollectTargets(SnapDraft(), playheadFrame: 1_777, selection: null, sceneBoundaries: null);

        var near = TimelineSnapping.Snap(1_770, targets, toleranceFrames: 10);
        Assert.Equal(1_777, near.Frame);
        Assert.Equal(SnapKind.Playhead, near.Target!.Kind);

        var far = TimelineSnapping.Snap(1_700, targets, toleranceFrames: 10);
        Assert.Equal(1_700, far.Frame);
        Assert.Null(far.Target);

        // Between two targets the nearer one wins.
        var between = TimelineSnapping.Snap(2_496, targets, toleranceFrames: 10);
        Assert.Equal(2_500, between.Frame);
    }

    [Fact]
    public void Snap_tolerance_comes_from_pixels_so_it_shrinks_in_frames_when_zoomed_in()
    {
        var view = new TimelineViewport(0, Hour, 1000);
        Assert.Equal(8 * Hour / 1000.0, TimelineSnapping.ToleranceFrames(view, 8), 6);

        view.SetZoom(double.MaxValue, 0);
        Assert.Equal(8 / 24.0, TimelineSnapping.ToleranceFrames(view, 8), 6);
    }

    [Fact]
    public void Undo_then_redo_returns_to_the_edited_state()
    {
        var history = new EditHistory<string>();
        history.Record("A");          // state before the edit; the edit produced "B"

        Assert.True(history.TryUndo("B", out var undone));
        Assert.Equal("A", undone);
        Assert.Equal(1, history.RedoCount);

        Assert.True(history.TryRedo("A", out var redone));
        Assert.Equal("B", redone);
        Assert.Equal(1, history.UndoCount);
        Assert.Equal(0, history.RedoCount);
    }

    [Fact]
    public void A_new_edit_after_undo_discards_the_redo_steps()
    {
        var history = new EditHistory<string>();
        history.Record("A");
        history.TryUndo("B", out _);

        history.Record("A");          // new edit A -> C

        Assert.Equal(0, history.RedoCount);
        Assert.False(history.TryRedo("C", out _));
    }

    [Fact]
    public void Several_undos_and_redos_walk_the_history_in_order()
    {
        var history = new EditHistory<int>();
        history.Record(0); // 0 -> 1
        history.Record(1); // 1 -> 2
        history.Record(2); // 2 -> 3

        history.TryUndo(3, out var a);
        history.TryUndo(a, out var b);
        Assert.Equal((2, 1), (a, b));

        history.TryRedo(b, out var c);
        history.TryRedo(c, out var d);
        Assert.Equal((2, 3), (c, d));
        Assert.False(history.TryRedo(d, out _));

        history.Clear();
        Assert.Equal((0, 0), (history.UndoCount, history.RedoCount));
    }

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fvs-timeline-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    // One second of silence followed by one second at full scale, 8 kHz.
    private static short[] SilenceThenLoud()
    {
        var samples = new short[16_000];
        for (var i = 8_000; i < samples.Length; i++)
            samples[i] = (short)(i % 2 == 0 ? 32_000 : -32_000);
        return samples;
    }

    [Fact]
    public void Waveform_peaks_follow_the_loudness_of_the_audio()
    {
        var peaks = WaveformPeaks.FromSamples(SilenceThenLoud(), sampleRate: 8_000);

        Assert.Equal(WaveformPeaks.DefaultBucketsPerSecond * 2, peaks.Peaks.Length);
        Assert.Equal(0, peaks.MaxBetween(0.0, 0.99), 3);
        Assert.InRange(peaks.MaxBetween(1.0, 2.0), 0.95, 1.0);
        Assert.InRange(peaks.MaxBetween(0.5, 1.5), 0.95, 1.0);
        Assert.Equal(0, peaks.MaxBetween(5.0, 6.0), 3); // beyond the end
    }

    [Fact]
    public void Waveform_builder_gives_the_same_peaks_for_any_chunking_of_the_pcm_stream()
    {
        var samples = SilenceThenLoud();
        var bytes = new byte[samples.Length * 2];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);

        var builder = new WaveformBuilder(sampleRate: 8_000);
        for (var offset = 0; offset < bytes.Length; offset += 777) // odd chunk size splits samples
            builder.Add(bytes.AsSpan(offset, Math.Min(777, bytes.Length - offset)));

        Assert.Equal(WaveformPeaks.FromSamples(samples, 8_000).Peaks, builder.Build().Peaks);
    }

    [Fact]
    public async Task Waveform_cache_decodes_once_keeps_the_original_and_redecodes_after_a_change()
    {
        var dir = TempDir();
        var media = Path.Combine(dir, "master.wav");
        File.WriteAllBytes(media, [1, 2, 3, 4]);
        var originalHash = SHA256.HashData(File.ReadAllBytes(media));
        var cacheDir = Path.Combine(dir, "cache");
        var decodes = 0;
        Task<WaveformPeaks?> Decode(string path, int stream, CancellationToken ct)
        {
            decodes++;
            return Task.FromResult<WaveformPeaks?>(WaveformPeaks.FromSamples(SilenceThenLoud(), 8_000));
        }

        var first = await WaveformCache.GetOrCreateAsync(cacheDir, media, 1, Decode);
        var second = await WaveformCache.GetOrCreateAsync(cacheDir, media, 1, Decode);

        Assert.Equal(1, decodes);
        Assert.Equal(first!.Peaks, second!.Peaks);
        Assert.Equal(originalHash, SHA256.HashData(File.ReadAllBytes(media)));
        Assert.Single(Directory.GetFiles(cacheDir));

        File.SetLastWriteTimeUtc(media, DateTime.UtcNow.AddMinutes(5));
        await WaveformCache.GetOrCreateAsync(cacheDir, media, 1, Decode);
        Assert.Equal(2, decodes);
    }

    [Fact]
    public void Waveform_columns_place_the_master_audio_by_its_sync_offset()
    {
        // The master file starts 10 s into the concert (frame 250); its first second is silent, then loud.
        var sync = new SyncReport
        {
            Fps = Fps, StartFrame = 0, EndFrame = 1_000,
            Recordings = { ["m"] = [new SyncSourceReport { SourceIndex = 0, Path = "m.wav", OffsetSeconds = 10, Rate = 1.0, Duration = 2 }] },
        };
        var audio = new List<MediaSpan> { new() { StartFrame = 250, EndFrame = 300, Recording = "m", SourceIndex = 0, StreamIndex = 0 } };
        var peaks = WaveformPeaks.FromSamples(SilenceThenLoud(), 8_000);
        var view = new TimelineViewport(0, 1_000, 1_000); // 1 px per frame

        var columns = new float[1_000];
        TimelineWaveform.FillColumns(columns, view, 1.0, audio, sync, _ => peaks);

        Assert.Equal(0, columns[100]);                     // before the master audio
        Assert.Equal(0, columns[260]);                     // silent first second (frames 250–275)
        Assert.InRange(columns[285], 0.95f, 1.0f);         // loud second (frames 275–300)
        Assert.Equal(0, columns[400]);                     // after the segment
    }

    [Fact]
    public async Task Waveform_is_decoded_from_a_real_media_file_with_ffmpeg()
    {
        var dir = TempDir();
        var media = Path.Combine(dir, "tone.wav");
        RunFfmpeg(["-f", "lavfi", "-i", "aevalsrc='if(lt(t,1),0.8*sin(2*PI*440*t),0)':d=2:s=48000", "-y", media]);

        var peaks = await WaveformCache.DecodeWithFfmpegAsync(media, 0, CancellationToken.None);

        Assert.NotNull(peaks);
        Assert.InRange(peaks!.DurationSeconds, 1.95, 2.05);
        Assert.InRange(peaks.MaxBetween(0.1, 0.9), 0.7, 0.9);
        Assert.InRange(peaks.MaxBetween(1.1, 1.9), 0.0, 0.01);
    }

    private static ThumbnailKey Key(int ms) => new("kamera.mp4", 0, ms);

    [Fact]
    public void Thumbnail_cache_loads_each_frame_once_and_reports_when_it_arrives()
    {
        var gates = new Dictionary<ThumbnailKey, TaskCompletionSource<string?>>();
        var loads = 0;
        var cache = new ThumbnailCache<string>((key, _) =>
        {
            loads++;
            var gate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            gates[key] = gate;
            return gate.Task;
        });
        var loaded = 0;
        cache.Loaded += () => Interlocked.Increment(ref loaded);

        Assert.Null(cache.Get(Key(1_000)));
        Assert.Null(cache.Get(Key(1_000))); // still loading: no second ffmpeg call
        Assert.Equal(1, loads);

        gates[Key(1_000)].SetResult("bild");
        SpinWait.SpinUntil(() => Volatile.Read(ref loaded) == 1, 2_000);

        Assert.Equal("bild", cache.Get(Key(1_000)));
        Assert.Equal(1, loads);
    }

    [Fact]
    public void Thumbnail_cache_evicts_the_least_recently_used_frames()
    {
        var evicted = new List<string>();
        var cache = new ThumbnailCache<string>((key, _) => Task.FromResult<string?>($"b{key.SourceMillis}"),
            capacity: 2, evicted: evicted.Add);

        cache.Get(Key(1));
        cache.Get(Key(2));
        SpinWait.SpinUntil(() => cache.Count == 2, 2_000);
        Assert.Equal("b1", cache.Get(Key(1)));  // 1 is now the most recent
        cache.Get(Key(3));
        SpinWait.SpinUntil(() => evicted.Count == 1, 2_000);

        Assert.Equal(["b2"], evicted);
        Assert.Equal("b1", cache.Get(Key(1)));
        Assert.Equal(2, cache.Count);
    }

    [Fact]
    public void Thumbnail_requests_that_scrolled_out_of_view_are_dropped_before_they_start()
    {
        var started = new List<int>();
        var gate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cache = new ThumbnailCache<string>((key, _) =>
        {
            lock (started) started.Add(key.SourceMillis);
            return key.SourceMillis == 1 ? gate.Task : Task.FromResult<string?>("x");
        }, maxConcurrent: 1);

        cache.Get(Key(1)); // runs and blocks the only slot
        cache.Get(Key(2)); // queued
        cache.Get(Key(3)); // queued
        cache.KeepOnly(new HashSet<ThumbnailKey> { Key(3) });
        gate.SetResult("a");
        SpinWait.SpinUntil(() => cache.Count == 2, 2_000);

        lock (started) Assert.Equal([1, 3], started);
    }

    [Fact]
    public void Thumbnail_that_failed_to_load_is_not_requested_again()
    {
        var loads = 0;
        var cache = new ThumbnailCache<string>((_, _) => { Interlocked.Increment(ref loads); return Task.FromResult<string?>(null); });

        cache.Get(Key(5));
        SpinWait.SpinUntil(() => cache.PendingCount == 0, 2_000);
        cache.Get(Key(5));

        Assert.Equal(1, Volatile.Read(ref loads));
    }

    [Fact]
    public async Task Thumbnail_disk_store_grabs_once_and_then_reads_the_local_copy()
    {
        var dir = TempDir();
        var grabs = 0;
        Task<byte[]?> Grab(CancellationToken _) { grabs++; return Task.FromResult<byte[]?>([0xFF, 0xD8, 1, 2]); }

        var first = await ThumbnailDiskStore.GetOrCreateAsync(dir, Key(4_000), 96, Grab);
        var second = await ThumbnailDiskStore.GetOrCreateAsync(dir, Key(4_000), 96, Grab);

        Assert.Equal(1, grabs);
        Assert.Equal(first, second);
        Assert.Single(Directory.GetFiles(dir, "*.jpg", SearchOption.AllDirectories));
    }

    [Fact]
    public void Thumbnails_appear_only_when_zoomed_in_and_sit_on_a_stable_grid()
    {
        var view = new TimelineViewport(0, Hour, 1000);
        Assert.Null(ThumbnailPlanner.StepFrames(view, Fps, thumbWidthPx: 50)); // one hour in 1000 px: too dense

        view.SetZoom(200, 0); // 18 s visible
        var step = ThumbnailPlanner.StepFrames(view, Fps, thumbWidthPx: 50);
        Assert.NotNull(step);
        Assert.True(step!.Value * view.PixelsPerFrame >= 50);

        var slots = ThumbnailPlanner.SlotFrames(view, step.Value);
        Assert.All(slots, f => Assert.Equal(0, f % step.Value));
        Assert.True(slots[0] <= view.VisibleStartFrame);
        Assert.True(slots[^1] + step.Value >= view.VisibleEndFrame);
    }

    [Fact]
    public void Thumbnail_source_time_follows_the_sync_offset_of_the_camera_file()
    {
        var sync = new SyncReport
        {
            Fps = Fps, StartFrame = 0, EndFrame = 1_000,
            Recordings =
            {
                ["k"] =
                [
                    new SyncSourceReport { SourceIndex = 0, Path = "k1.mp4", OffsetSeconds = 0, Rate = 1.0, Video = new TrackCoverage { StreamIndex = 0, StartFrame = 0, EndFrame = 400 } },
                    new SyncSourceReport { SourceIndex = 1, Path = "k2.mp4", OffsetSeconds = 20, Rate = 1.0, Video = new TrackCoverage { StreamIndex = 2, StartFrame = 500, EndFrame = 1_000 } },
                ],
            },
        };

        var hit = ThumbnailPlanner.KeyAt(sync, "k", 750);
        Assert.Equal(new ThumbnailKey("k2.mp4", 2, 10_000), hit); // frame 750 = 30 s, file starts at 20 s
        Assert.Null(ThumbnailPlanner.KeyAt(sync, "k", 450));  // gap between the files
        Assert.Null(ThumbnailPlanner.KeyAt(sync, "x", 10));   // unknown camera
    }

    [Fact]
    public async Task Preview_image_is_grabbed_from_the_camera_file_without_changing_it()
    {
        var dir = TempDir();
        var media = Path.Combine(dir, "kamera.mp4");
        RunFfmpeg(["-f", "lavfi", "-i", "testsrc=size=320x180:rate=25:duration=2", "-pix_fmt", "yuv420p", "-y", media]);
        var hash = SHA256.HashData(File.ReadAllBytes(media));

        var jpeg = await FrameGrabber.GrabSourceFrameJpegAsync(media, 0, 1.0, 96);

        Assert.NotNull(jpeg);
        Assert.Equal(new byte[] { 0xFF, 0xD8 }, jpeg![..2]);
        Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(media)));
    }

    [Theory]
    [InlineData(0, "0:00:00")]
    [InlineData(37, "0:01:12")]
    [InlineData(90_000 + 1_524, "1:01:00:24")]
    public void Frame_timecode_shows_minutes_seconds_and_frames(int frame, string expected)
    {
        Assert.Equal(expected, TimeFormat.Timecode(frame, Fps));
    }

    [Fact]
    public void Visible_part_of_a_one_hour_project_with_over_450_clips_is_found_in_microseconds()
    {
        // 1 h at 25 fps, 7-s shots: 515 clips, plus 120 sections, 30 removed ranges and one master audio segment.
        var clips = Enumerable.Range(0, 515).Select(i => new MediaSpan
            { StartFrame = i * 175, EndFrame = Math.Min(Hour, (i + 1) * 175), Recording = "m", SourceIndex = 0, StreamIndex = 0 }).ToList();
        var sections = Enumerable.Range(0, 120).Select(i => new SectionSpan { StartFrame = i * 750, EndFrame = (i + 1) * 750 }).ToList();
        var cuts = Enumerable.Range(0, 30).Select(i => new FrameSpan { StartFrame = 2_250 + i * 3_000, EndFrame = 2_500 + i * 3_000 }).ToList();
        var draft = new DraftDocument { Video = clips, Sections = sections, Cuts = cuts };
        var sync = new SyncReport
        {
            Fps = Fps, StartFrame = 0, EndFrame = Hour,
            Recordings = { ["m"] = [new SyncSourceReport { SourceIndex = 0, Path = "m.wav", Rate = 1.0, Duration = 3_600 }] },
        };
        var audio = new List<MediaSpan> { new() { StartFrame = 0, EndFrame = Hour, Recording = "m", SourceIndex = 0, StreamIndex = 0 } };
        var peaks = new WaveformPeaks(WaveformPeaks.DefaultBucketsPerSecond, Enumerable.Repeat((byte)128, 360_000).ToArray());
        var columns = new float[626];
        var view = new TimelineViewport(0, Hour, 1252);

        foreach (var zoom in new[] { 1.0, 8.0, 64.0, view.MaxZoom })
        {
            view.SetZoom(zoom, 0);
            view.CenterOn(Hour / 2);
            int visibleClips = 0;
            var stopwatch = Stopwatch.StartNew();
            const int Passes = 2_000;
            for (var pass = 0; pass < Passes; pass++)
            {
                var (first, end) = TimelineCulling.VisibleRange(clips, c => c.StartFrame, c => c.EndFrame, view.VisibleStartFrame, view.VisibleEndFrame);
                TimelineCulling.VisibleRange(sections, c => c.StartFrame, c => c.EndFrame, view.VisibleStartFrame, view.VisibleEndFrame);
                TimelineCulling.VisibleRange(cuts, c => c.StartFrame, c => c.EndFrame, view.VisibleStartFrame, view.VisibleEndFrame);
                TimelineWaveform.FillColumns(columns, view, 2, audio, sync, _ => peaks);
                visibleClips = end - first;
            }
            var perPassUs = stopwatch.Elapsed.TotalMilliseconds * 1000 / Passes;
            output.WriteLine($"Zoom {view.Zoom:0.#}x: {visibleClips}/515 Clips sichtbar, Culling + Wellenform {perPassUs:0.0} µs je Bild");

            Assert.True(perPassUs < 2_000, $"{perPassUs:0} µs per frame is too slow for 60 fps");
            if (zoom > 1) Assert.True(visibleClips < 100);
        }

        // Snapping against all edges of the hour stays cheap as well.
        var targets = TimelineSnapping.CollectTargets(draft, 45_000, null, null);
        var snapWatch = Stopwatch.StartNew();
        for (var i = 0; i < 10_000; i++) TimelineSnapping.Snap(i * 9, targets, 4);
        output.WriteLine($"Einrasten: {targets.Count} Ziele, {snapWatch.Elapsed.TotalMilliseconds * 1000 / 10_000:0.00} µs je Abfrage");
    }

    private static void RunFfmpeg(string[] args)
    {
        var psi = new ProcessStartInfo("ffmpeg") { RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-v", "error" }.Concat(args)) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        var err = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        Assert.True(proc.ExitCode == 0, err);
    }
}
