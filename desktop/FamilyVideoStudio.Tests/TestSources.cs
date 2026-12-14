using FamilyVideoStudio.Core;

namespace FamilyVideoStudio.Tests;

/// <summary>
/// Placeholder source files for tests that build a sync report by hand. The validator checks the file identity
/// of every source, so the files must exist. They are never changed, so their identity stays stable.
/// </summary>
internal static class TestSources
{
    private static readonly string Directory = Path.Combine(Path.GetTempPath(), "fvs-test-placeholders");
    private static readonly object Gate = new();

    public static string Placeholder(string name)
    {
        var path = Path.Combine(Directory, name);
        lock (Gate)
        {
            System.IO.Directory.CreateDirectory(Directory);
            if (!File.Exists(path))
                File.WriteAllBytes(path, new byte[100]);
        }
        return path;
    }

    /// <summary>Records the current identity of every source, as a synchronization would.</summary>
    public static void StampIdentities(SyncReport report)
    {
        foreach (var source in report.Recordings.Values.SelectMany(list => list))
            source.Identity = SourceIdentity.TryRead(source.Path);
    }
}
