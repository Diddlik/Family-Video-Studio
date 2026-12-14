namespace FamilyVideoStudio.Core;

/// <summary>Placement status of a source file in the synchronization report (JSON field <c>status</c>).</summary>
public static class SyncStatus
{
    public const string Reference = "reference";
    public const string Aligned = "aligned";
    public const string Manual = "manual";
    public const string Uncertain = "uncertain";

    /// <summary>States whose placement may be used for picture and sound.</summary>
    public static readonly IReadOnlySet<string> Safe = new HashSet<string>([Reference, Aligned, Manual], StringComparer.Ordinal);

    public static bool IsSafe(string? status) => status is not null && Safe.Contains(status);
}

/// <summary>Mode of an export approval (JSON field <c>mode</c>).</summary>
public static class ApprovalMode
{
    public const string Complete = "complete";
    public const string Incomplete = "incomplete";

    public static string For(bool hasGaps) => hasGaps ? Incomplete : Complete;
}
