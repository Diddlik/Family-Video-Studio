using System.Text.Json;
using System.Text.Json.Serialization;

namespace FamilyVideoStudio.Core;

public sealed class ProjectSummary
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public bool HasDraft { get; init; }
    public int RecordingCount { get; init; }
}

public sealed class ProjectDocument
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("profile")]
    public string Profile { get; set; } = "konzert";

    [JsonPropertyName("recordings")]
    public List<RecordingEntry> Recordings { get; set; } = [];

    [JsonPropertyName("master")]
    public string? Master { get; set; }

    [JsonPropertyName("revision")]
    public int Revision { get; set; }

    [JsonPropertyName("sync_settings")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<SyncSetting>? SyncSettings { get; set; }

    [JsonPropertyName("synchronization")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SyncReport? Synchronization { get; set; }

    [JsonPropertyName("draft")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DraftDocument? Draft { get; set; }

    [JsonPropertyName("export_approval")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ExportApproval? ExportApproval { get; set; }

    [JsonPropertyName("final_export")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FinalExportInfo? FinalExport { get; set; }

    /// <summary>Scene track of the current synchronisation (ticket 11), or null before the first analysis.</summary>
    [JsonPropertyName("scenes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SceneTrack? Scenes { get; set; }

    /// <summary>Earlier AI direction runs of this project, newest first (ticket 14); null in older projects.</summary>
    [JsonPropertyName("director_history")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<DirectorRun>? DirectorHistory { get; set; }

    /// <summary>Per-segment evaluations from the latest AI direction run (kept and removed segments).</summary>
    [JsonPropertyName("director_evaluations")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<DirectorSegmentEvaluation>? DirectorEvaluations { get; set; }

    /// <summary>The last export settings chosen in the export dialog.</summary>
    [JsonPropertyName("export_settings")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ExportSettings? ExportSettings { get; set; }

    /// <summary>Per-project editor UI settings (selected preset, target duration, prompt, cut kind, view mode).</summary>
    [JsonPropertyName("edit_settings")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProjectEditSettings? EditSettings { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class ProjectEditSettings
{
    [JsonPropertyName("preset_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PresetId { get; set; }

    [JsonPropertyName("target_minutes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetMinutes { get; set; }

    [JsonPropertyName("prompt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Prompt { get; set; }

    [JsonPropertyName("cut_kind")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CutKind { get; set; }

    [JsonPropertyName("skip_cuts")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SkipCuts { get; set; }

    [JsonPropertyName("follow_playhead")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? FollowPlayhead { get; set; }
}

public sealed class DirectorSegmentEvaluation
{
    [JsonPropertyName("start_frame")]
    public int StartFrame { get; set; }

    [JsonPropertyName("end_frame")]
    public int EndFrame { get; set; }

    [JsonPropertyName("kept")]
    public bool Kept { get; set; }

    /// <summary>One of: kept, ai_rejected, budget_cut, fallback.</summary>
    [JsonPropertyName("outcome")]
    public string Outcome { get; set; } = "kept";

    [JsonPropertyName("ai_keep")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? AiKeep { get; set; }

    [JsonPropertyName("ai_score")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? AiScore { get; set; }

    [JsonPropertyName("combined_score")]
    public double CombinedScore { get; set; }

    [JsonPropertyName("highlight")]
    public double Highlight { get; set; }

    [JsonPropertyName("visual_score")]
    public double VisualScore { get; set; }

    [JsonPropertyName("face_score")]
    public double FaceScore { get; set; }

    [JsonPropertyName("audio_type")]
    public string AudioType { get; set; } = "";

    [JsonPropertyName("activity")]
    public string Activity { get; set; } = "";

    [JsonPropertyName("reason")]
    public string Reason { get; set; } = "";

    [JsonPropertyName("camera_name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CameraName { get; set; }
}

public sealed class RecordingEntry
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("sources")]
    public List<string> Sources { get; set; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class SyncReport
{
    [JsonPropertyName("fps")]
    public int Fps { get; set; } = 25;

    [JsonPropertyName("start_frame")]
    public int StartFrame { get; set; }

    [JsonPropertyName("end_frame")]
    public int EndFrame { get; set; }

    [JsonPropertyName("duration_frames")]
    public int DurationFrames { get; set; }

    [JsonPropertyName("master")]
    public string? Master { get; set; }

    [JsonPropertyName("suggested_master")]
    public string? SuggestedMaster { get; set; }

    [JsonPropertyName("master_timeline_complete")]
    public bool MasterTimelineComplete { get; set; }

    [JsonPropertyName("recordings")]
    public Dictionary<string, List<SyncSourceReport>> Recordings { get; set; } = new();

    [JsonPropertyName("master_audio")]
    public MasterAudioReport MasterAudio { get; set; } = new();

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }

    /// <summary>The report of one source file of a recording, or null if it is not part of this synchronization.</summary>
    public SyncSourceReport? FindSource(string recordingId, string path) =>
        Recordings.GetValueOrDefault(recordingId)?.FirstOrDefault(s => s.Path == path);
}

public sealed class SyncSourceReport
{
    [JsonPropertyName("source_index")]
    public int SourceIndex { get; set; }

    [JsonPropertyName("path")]
    public string Path { get; set; } = "";

    [JsonPropertyName("status")]
    public string Status { get; set; } = "";

    [JsonPropertyName("duration")]
    public double Duration { get; set; }

    [JsonPropertyName("offset_seconds")]
    public double OffsetSeconds { get; set; }

    [JsonPropertyName("rate")]
    public double Rate { get; set; } = 1.0;

    [JsonPropertyName("video")]
    public TrackCoverage? Video { get; set; }

    [JsonPropertyName("audio")]
    public TrackCoverage? Audio { get; set; }

    [JsonPropertyName("reason")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason { get; set; }

    [JsonPropertyName("audio_error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AudioError { get; set; }

    [JsonPropertyName("audio_streams")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<int>? AudioStreams { get; set; }

    [JsonPropertyName("anchors")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<SyncAnchor>? Anchors { get; set; }

    /// <summary>File identity at synchronization time. Optional: older projects have none.</summary>
    [JsonPropertyName("identity")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SourceIdentity? Identity { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed record SourceIdentity
{
    [JsonPropertyName("size")]
    public long Size { get; init; }

    [JsonPropertyName("modified_utc_ticks")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long ModifiedUtcTicks { get; init; }

    /// <summary>Fields of other writers, e.g. the Python predecessor (device, inode, modified_ns, changed_ns). Kept on save.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }

    /// <summary>True for an identity written by the Python predecessor, which the desktop app cannot check.</summary>
    [JsonIgnore]
    public bool IsLegacy => ModifiedUtcTicks == 0 && Extra?.ContainsKey("modified_ns") == true;

    /// <summary>Current identity of a regular file, or null if it is not available.</summary>
    public static SourceIdentity? TryRead(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
                return null;
            return new SourceIdentity { Size = info.Length, ModifiedUtcTicks = info.LastWriteTimeUtc.Ticks };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}

public sealed class TrackCoverage
{
    [JsonPropertyName("stream_index")]
    public int StreamIndex { get; set; }

    [JsonPropertyName("start_frame")]
    public int StartFrame { get; set; }

    [JsonPropertyName("end_frame")]
    public int EndFrame { get; set; }
}

public sealed class MasterAudioReport
{
    [JsonPropertyName("segments")]
    public List<MasterAudioSegment> Segments { get; set; } = [];

    [JsonPropertyName("gaps")]
    public List<MasterAudioGap> Gaps { get; set; } = [];
}

/// <summary>Per-source sync settings, compatible with the Python field <c>sync_settings</c>.</summary>
public sealed class SyncSetting
{
    [JsonPropertyName("recording")]
    public string Recording { get; set; } = "";

    [JsonPropertyName("path")]
    public string Path { get; set; } = "";

    [JsonPropertyName("anchors")]
    public List<SyncAnchor> Anchors { get; set; } = [];

    [JsonPropertyName("audio_stream")]
    public int? AudioStream { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class SyncAnchor
{
    [JsonPropertyName("source_seconds")]
    public double SourceSeconds { get; set; }

    [JsonPropertyName("project_seconds")]
    public double ProjectSeconds { get; set; }

    [JsonPropertyName("correlation")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Correlation { get; set; }

    public SyncAnchor Clone() => new() { SourceSeconds = SourceSeconds, ProjectSeconds = ProjectSeconds, Correlation = Correlation };
}

/// <summary>A part of the timeline the preferred audio source does not cover.</summary>
public sealed class MasterAudioGap
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("start_frame")]
    public int StartFrame { get; set; }

    [JsonPropertyName("end_frame")]
    public int EndFrame { get; set; }

    [JsonPropertyName("candidates")]
    public List<MasterAudioSegment> Candidates { get; set; } = [];

    [JsonPropertyName("approved_candidate")]
    public string? ApprovedCandidate { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class MasterAudioSegment
{
    [JsonPropertyName("start_frame")]
    public int StartFrame { get; set; }

    [JsonPropertyName("end_frame")]
    public int EndFrame { get; set; }

    [JsonPropertyName("recording")]
    public string? Recording { get; set; }

    [JsonPropertyName("source_index")]
    public int? SourceIndex { get; set; }

    [JsonPropertyName("stream_index")]
    public int? StreamIndex { get; set; }

    [JsonPropertyName("kind")]
    public string? Kind { get; set; }

    [JsonPropertyName("id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Id { get; set; }

    [JsonPropertyName("gap")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Gap { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }

    public MasterAudioSegment Clone() => new()
    {
        StartFrame = StartFrame,
        EndFrame = EndFrame,
        Recording = Recording,
        SourceIndex = SourceIndex,
        StreamIndex = StreamIndex,
        Kind = Kind,
        Id = Id,
        Gap = Gap,
        Extra = Extra is null ? null : new Dictionary<string, JsonElement>(Extra),
    };
}

public sealed class DraftDocument
{
    [JsonPropertyName("sync_digest")]
    public string SyncDigest { get; set; } = "";

    [JsonPropertyName("digest")]
    public string Digest { get; set; } = "";

    [JsonPropertyName("preview")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Preview { get; set; }

    [JsonPropertyName("direction")]
    public DirectionSpec Direction { get; set; } = new();

    [JsonPropertyName("sections")]
    public List<SectionSpan> Sections { get; set; } = [];

    [JsonPropertyName("cuts")]
    public List<FrameSpan> Cuts { get; set; } = [];

    [JsonPropertyName("brightness")]
    public Dictionary<string, int> Brightness { get; set; } = new();

    [JsonPropertyName("video")]
    public List<MediaSpan> Video { get; set; } = [];

    [JsonPropertyName("audio")]
    public List<MediaSpan> Audio { get; set; } = [];

    [JsonPropertyName("warnings")]
    public List<WarningSpan> Warnings { get; set; } = [];

    /// <summary>Titles over the picture (ticket 23). Null when there are none, so older drafts stay unchanged.</summary>
    [JsonPropertyName("titles")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<TitleSpan>? Titles { get; set; }

    /// <summary>Title card at the start of the film (ticket 25), or null.</summary>
    [JsonPropertyName("intro")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TitleCard? Intro { get; set; }

    /// <summary>Closing card at the end of the film (ticket 25), or null.</summary>
    [JsonPropertyName("outro")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TitleCard? Outro { get; set; }

    /// <summary>Transitions at camera changes and removed parts (ticket 26), or null for hard cuts everywhere.</summary>
    [JsonPropertyName("transitions")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TransitionSettings? Transitions { get; set; }

    /// <summary>Free sound tracks over the master sound (ticket 32), or null when there are none.</summary>
    [JsonPropertyName("audio_tracks")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<AudioTrack>? AudioTracks { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class DirectionSpec
{
    [JsonPropertyName("prompt")]
    public string Prompt { get; set; } = "";

    [JsonPropertyName("preferred")]
    public List<string> Preferred { get; set; } = [];

    [JsonPropertyName("restricted")]
    public bool Restricted { get; set; }

    [JsonPropertyName("shot_frames")]
    public int ShotFrames { get; set; } = 200;
}

public sealed class FrameSpan
{
    [JsonPropertyName("start_frame")]
    public int StartFrame { get; set; }

    [JsonPropertyName("end_frame")]
    public int EndFrame { get; set; }

    public FrameSpan Clone() => new() { StartFrame = StartFrame, EndFrame = EndFrame };
}

public sealed class SectionSpan
{
    [JsonPropertyName("start_frame")]
    public int StartFrame { get; set; }

    [JsonPropertyName("end_frame")]
    public int EndFrame { get; set; }

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "protected";

    public SectionSpan Clone() => new() { StartFrame = StartFrame, EndFrame = EndFrame, Kind = Kind };
}

public sealed class MediaSpan
{
    [JsonPropertyName("start_frame")]
    public int StartFrame { get; set; }

    [JsonPropertyName("end_frame")]
    public int EndFrame { get; set; }

    [JsonPropertyName("recording")]
    public string? Recording { get; set; }

    [JsonPropertyName("source_index")]
    public int? SourceIndex { get; set; }

    [JsonPropertyName("stream_index")]
    public int? StreamIndex { get; set; }

    public MediaSpan Clone() => new()
    {
        StartFrame = StartFrame,
        EndFrame = EndFrame,
        Recording = Recording,
        SourceIndex = SourceIndex,
        StreamIndex = StreamIndex,
    };
}

public sealed class WarningSpan
{
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "";

    [JsonPropertyName("start_frame")]
    public int StartFrame { get; set; }

    [JsonPropertyName("end_frame")]
    public int EndFrame { get; set; }
}

public sealed class ExportApproval
{
    [JsonPropertyName("digest")]
    public string Digest { get; set; } = "";

    [JsonPropertyName("mode")]
    public string Mode { get; set; } = ApprovalMode.Complete;
}

public sealed class FinalExportInfo
{
    [JsonPropertyName("digest")]
    public string Digest { get; set; } = "";

    [JsonPropertyName("mode")]
    public string Mode { get; set; } = ApprovalMode.Complete;

    [JsonPropertyName("path")]
    public string Path { get; set; } = "";

    [JsonPropertyName("width")]
    public int Width { get; set; }

    [JsonPropertyName("height")]
    public int Height { get; set; }

    [JsonPropertyName("fps")]
    public int Fps { get; set; }

    /// <summary>The ffmpeg video encoder, e.g. libx264 or hevc_nvenc. Missing in exports before ticket 21.</summary>
    [JsonPropertyName("encoder")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Encoder { get; set; }

    [JsonPropertyName("gaps")]
    public List<ExportGapInfo> Gaps { get; set; } = [];
}

public sealed class ExportGapInfo
{
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "";

    [JsonPropertyName("start_frame")]
    public int StartFrame { get; set; }

    [JsonPropertyName("end_frame")]
    public int EndFrame { get; set; }

    [JsonPropertyName("export_start_frame")]
    public int ExportStartFrame { get; set; }

    [JsonPropertyName("export_end_frame")]
    public int ExportEndFrame { get; set; }
}
