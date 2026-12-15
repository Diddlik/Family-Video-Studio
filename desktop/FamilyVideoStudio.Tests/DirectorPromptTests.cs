using System.Text.Json;
using FamilyVideoStudio.Core;
using Xunit;

namespace FamilyVideoStudio.Tests;

public sealed class DirectorPromptTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fvs-prompts-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Templates_SaveRenameOverwriteDelete_AndSurviveARestart()
    {
        var store = new PromptTemplateStore(_dir);
        Assert.Empty(store.All()); // no file yet

        store.Save(new PromptTemplate { Name = "Gedichte frontal", Prompt = "Bei Gedichten von vorne.", Preset = "concert-dynamic" }, overwrite: false);
        store.Save(new PromptTemplate { Name = "Kurzfassung", Prompt = "Nur Höhepunkte.", Preset = "vacation-highlights", TargetMinutes = 10 }, overwrite: false);
        Assert.Throws<InvalidOperationException>(() =>
            store.Save(new PromptTemplate { Name = "kurzfassung", Prompt = "anders" }, overwrite: false)); // names ignore case
        store.Save(new PromptTemplate { Name = "Kurzfassung", Prompt = "Nur die besten Stellen.", TargetMinutes = 8 }, overwrite: true);

        var reopened = new PromptTemplateStore(_dir); // a new app start
        var shortCut = reopened.Find("KURZFASSUNG")!;
        Assert.Equal(("Nur die besten Stellen.", 8.0), (shortCut.Prompt, shortCut.TargetMinutes!.Value));
        Assert.Null(shortCut.Preset);

        reopened.Rename("Gedichte frontal", "Gedichte");
        Assert.Throws<InvalidOperationException>(() => reopened.Rename("Gedichte", "Kurzfassung"));
        Assert.Equal(["Gedichte", "Kurzfassung"], reopened.All().Select(t => t.Name));
        Assert.Equal("concert-dynamic", reopened.Find("Gedichte")!.Preset);

        Assert.True(reopened.Delete("gedichte"));
        Assert.False(reopened.Delete("gibt es nicht"));
        Assert.Equal(["Kurzfassung"], new PromptTemplateStore(_dir).All().Select(t => t.Name));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void Templates_RejectEmptyNamesAndPrompts_AndIgnoreABrokenFile()
    {
        var store = new PromptTemplateStore(_dir);
        Assert.Throws<ArgumentException>(() => store.Save(new PromptTemplate { Name = " ", Prompt = "x" }, false));
        Assert.Throws<ArgumentException>(() => store.Save(new PromptTemplate { Name = "Leer", Prompt = "  " }, false));
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, PromptTemplateStore.FileName), "{ kaputt");
        Assert.Empty(store.All());
    }

    private static ProjectDocument Project(string digest) => new()
    {
        Id = "abcdefabcdefabcdefabcdefabcdefab",
        Synchronization = new SyncReport { Fps = 25 },
        Draft = new DraftDocument { Digest = digest },
    };

    private static AiDirectorResult Result(int shots) =>
        new("gemma3:12b", shots, 250 * shots, 30000, new Dictionary<int, string>(), $"{shots} Einstellungen");

    [Fact]
    public void History_IsNewestFirst_KeepsFifty_AndKnowsItsDraft()
    {
        var project = Project("digest-1");
        for (var i = 1; i <= 60; i++)
        {
            project.Draft!.Digest = $"digest-{i}";
            DirectorHistory.Record(project, $"Prompt {i}", EditPreset.ById("concert-dynamic"), i % 2 == 0 ? 600 : null, Result(i));
        }

        var history = project.DirectorHistory!;
        Assert.Equal(DirectorHistory.MaxEntries, history.Count);
        Assert.Equal("Prompt 60", history[0].Prompt);
        Assert.Equal("Prompt 11", history[^1].Prompt);
        Assert.Equal((10.0, 60, 600.0, "gemma3:12b"), (history[0].TargetMinutes!.Value, history[0].Shots, history[0].KeptSeconds, history[0].Model));
        Assert.Null(history[1].TargetMinutes);

        Assert.True(DirectorHistory.MatchesCurrentDraft(project, history[0]));
        Assert.False(DirectorHistory.MatchesCurrentDraft(project, history[1]));
        project.Draft!.Digest = "von Hand geändert";
        Assert.False(DirectorHistory.MatchesCurrentDraft(project, history[0]));
    }

    [Fact]
    public void History_IsStoredInTheProject_AndOlderProjectsOpen()
    {
        var store = new ProjectStore(_dir);
        var project = Project("d");
        project.Name = "Alt";
        store.SaveAtomic(project);
        var raw = File.ReadAllText(Path.Combine(_dir, project.Id + ".json"));
        Assert.DoesNotContain("director_history", raw); // nothing written until there is a run

        var loaded = store.Read(project.Id);
        Assert.Null(loaded.DirectorHistory);
        DirectorHistory.Record(loaded, "Mehr Klavier", EditPreset.ById("concert-dynamic"), null, Result(3));
        store.SaveAtomic(loaded);

        var again = store.Read(project.Id);
        Assert.Equal("Mehr Klavier", Assert.Single(again.DirectorHistory!).Prompt);
        Assert.True(DirectorHistory.MatchesCurrentDraft(again, again.DirectorHistory![0]));
        Assert.Contains(store.ListProjects(), p => p.Id == project.Id); // the template file does not disturb the list
    }
}
