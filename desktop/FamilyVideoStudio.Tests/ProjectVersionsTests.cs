using FamilyVideoStudio.Core;
using Xunit;

namespace FamilyVideoStudio.Tests;

public sealed class ProjectVersionsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"fvs-versions-{Guid.NewGuid():N}");
    private readonly ProjectStore _store;

    public ProjectVersionsTests() => _store = new ProjectStore(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private ProjectDocument Saved(string name = "Konzert")
    {
        var project = new ProjectDocument { Id = Guid.NewGuid().ToString("N"), Name = name, Master = "a" };
        return _store.SaveAtomic(project);
    }

    [Fact]
    public void Versions_AreNumberedAndLabelledByNameOrDate()
    {
        var project = Saved();
        var versions = new ProjectVersions(_store);

        var v1 = versions.Create(project, null);
        var v2 = versions.Create(project, "  Fassung für Oma ");

        Assert.Equal(1, v1.Number);
        Assert.Matches(@"^v1 – \d\d\.\d\d\.\d{4} \d\d:\d\d$", v1.Label);
        Assert.Equal("v2 – Fassung für Oma", v2.Label);
        Assert.Equal([1, 2], versions.List(project.Id).Select(v => v.Number));
    }

    [Fact]
    public void Restore_BringsBackTheOldStateAndKeepsTheCurrentOneAsVersion()
    {
        var project = Saved();
        var versions = new ProjectVersions(_store);
        versions.Create(project, "Anfang");
        project.Master = "b";
        project.Name = "Konzert umbenannt";
        _store.SaveAtomic(project);

        var restored = versions.Restore(project, 1);
        _store.SaveAtomic(restored);

        var reopened = _store.Read(project.Id);
        Assert.Equal("a", reopened.Master);
        Assert.Equal("Konzert umbenannt", reopened.Name); // the name belongs to the project, not to a version
        Assert.True(reopened.Revision > project.Revision);
        var list = versions.List(project.Id);
        Assert.Equal("v2 – Stand vor Wiederherstellung von v1", list[^1].Label);
        Assert.Equal("b", versions.Restore(reopened, 2).Master);
    }

    [Fact]
    public void Delete_RemovesOnlyThatVersion_AndNumbersKeepGrowing()
    {
        var project = Saved();
        var versions = new ProjectVersions(_store);
        versions.Create(project, null);
        versions.Create(project, null);

        versions.Delete(project.Id, 2);
        var v = versions.Create(project, null);

        Assert.Equal([1, 2], versions.List(project.Id).Select(x => x.Number));
        Assert.Equal(2, v.Number);
        Assert.Throws<FileNotFoundException>(() => versions.Restore(project, 7));
    }

    [Fact]
    public void SaveAs_CreatesAnIndependentCopyWithItsCaches()
    {
        var project = Saved();
        project.FinalExport = new FinalExportInfo { Path = "alt.mp4" };
        _store.SaveAtomic(project);
        File.WriteAllText(Path.Combine(_dir, project.Id + ".signal-analysis.json"), "{}");
        new ProjectVersions(_store).Create(project, null);

        var copy = _store.SaveAs(project, " Konzert – Kurzfassung ");
        copy.Master = "z";
        _store.SaveAtomic(copy);

        Assert.NotEqual(project.Id, copy.Id);
        Assert.Equal("Konzert – Kurzfassung", _store.Read(copy.Id).Name);
        Assert.Null(copy.FinalExport);
        Assert.Equal("a", _store.Read(project.Id).Master);
        Assert.True(File.Exists(Path.Combine(_dir, copy.Id + ".signal-analysis.json")));
        Assert.Empty(new ProjectVersions(_store).List(copy.Id));
        Assert.Equal(2, _store.ListProjects().Count);
        Assert.Throws<ArgumentException>(() => _store.SaveAs(project, " "));
    }
}
