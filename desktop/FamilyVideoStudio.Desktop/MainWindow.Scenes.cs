using Avalonia.Controls;
using FamilyVideoStudio.Core;
using FamilyVideoStudio.Desktop.Controls;

namespace FamilyVideoStudio.Desktop;

/// <summary>
/// Ticket 11: the scene track under the timeline. Scenes come from sound and picture alone (no Ollama), are stored
/// in the project and can be corrected by hand; adopted as sections, detected music is protected from trimming.
/// </summary>
public partial class MainWindow
{
    private void InitializeScenes()
    {
        Timeline.SceneContextRequested += OnSceneContextRequested;
        Timeline.SceneBoundaryMoved += (index, frame) => EditScenes(
            track => SceneTrackEngine.MoveBoundary(track, index, frame, _project!.Synchronization!.Fps),
            $"Szenengrenze auf {TimelineControl.FormatTime(frame, _project!.Synchronization!.Fps)} verschoben.");
    }

    /// <summary>Builds the scene track from the signal analysis unless the user already has one for this synchronisation.</summary>
    private void EnsureSceneTrack(bool rebuild = false)
    {
        if (_project?.Draft is null || _cachedAnalysis is null || _cachedAnalysis.SyncDigest != _project.Draft.SyncDigest) return;
        if (!rebuild && SceneTrackEngine.Current(_project) is not null) return;
        _project.Scenes = SceneTrackEngine.Build(_project, _cachedAnalysis, _cachedCatalog);
        _store.SaveAtomic(_project);
        UpdateTimelineScenes();
    }

    /// <summary>On opening a project: show its scenes, or build them from a stored analysis.</summary>
    private void LoadScenesForOpenProject()
    {
        if (_project?.Draft is null) return;
        if (SceneTrackEngine.Current(_project) is null)
        {
            _cachedAnalysis ??= MediaSignalAnalyzer.TryLoadCached(_store.DirectoryPath, _project.Id, _project.Draft.SyncDigest);
            EnsureSceneTrack();
        }
        UpdateTimelineScenes();
    }

    private void EditScenes(Action<SceneTrack> edit, string message)
    {
        if (_project is null || SceneTrackEngine.Current(_project) is not { } track) return;
        var backup = track.Clone();
        try
        {
            edit(track);
            _store.SaveAtomic(_project);
            Announce(message);
        }
        catch (Exception ex)
        {
            _project.Scenes = backup;
            Announce(ex.Message, isError: true);
        }
        UpdateTimelineScenes();
    }

    private void AdoptScenesAsSections()
    {
        if (_project is null || SceneTrackEngine.Current(_project) is not { } track) return;
        var music = 0;
        ExecuteDraftEdit(
            () => music = ConcertDraftEngine.AdoptSceneSections(_project!, track.Scenes),
            "Szenen als Abschnitte übernommen. Musik ist jetzt geschützt, eigene Markierungen bleiben.");
        if (music > 0)
            Announce($"Szenen als Abschnitte übernommen: {TimeFormat.Seconds(music, _project.Synchronization!.Fps)} s Musik sind jetzt geschützt, eigene Markierungen bleiben.");
    }

    private async Task DetectScenesAsync()
    {
        if (_project?.Draft is null || _busy) return;
        if (_cachedAnalysis is null || _cachedAnalysis.SyncDigest != _project.Draft.SyncDigest)
            _cachedAnalysis = MediaSignalAnalyzer.TryLoadCached(_store.DirectoryPath, _project.Id, _project.Draft.SyncDigest);
        if (_cachedAnalysis is null)
        {
            _busy = true;
            _mpv.Pause();
            UpdateCutButtons();
            _analysisCts?.Dispose();
            _analysisCts = new CancellationTokenSource();
            try
            {
                AnalysisProgressPanel.IsVisible = true;
                AnalysisProgressBar.Value = 0;
                AnalysisProgressText.Text = "Starte Signal-Analyse (nur beim ersten Mal, danach gespeichert) …";
                var progress = new Progress<AnalysisProgress>(p =>
                {
                    AnalysisProgressBar.Value = Math.Clamp(p.Percent, 0, 100);
                    AnalysisProgressText.Text = p.FormatText();
                });
                _cachedAnalysis = await MediaSignalAnalyzer.AnalyzeAsync(_project, progress, _analysisCts.Token);
                MediaSignalAnalyzer.SaveCached(_store.DirectoryPath, _project.Id, _cachedAnalysis);
            }
            catch (OperationCanceledException)
            {
                Announce("Szenenerkennung abgebrochen.");
                return;
            }
            catch (Exception ex)
            {
                Announce($"Szenenerkennung fehlgeschlagen: {ex.Message}", isError: true);
                return;
            }
            finally
            {
                AnalysisProgressPanel.IsVisible = false;
                _analysisCts?.Dispose();
                _analysisCts = null;
                _busy = false;
                UpdateCutButtons();
            }
        }
        EnsureSceneTrack(rebuild: true);
        Announce($"{_project.Scenes?.Scenes.Count ?? 0} Szenen erkannt. Grenzen lassen sich ziehen, Rechtsklick zum Ändern.");
    }

    private void OnSceneContextRequested(int frame)
    {
        if (_project?.Synchronization is null || _project.Draft is null) return;
        var fps = _project.Synchronization.Fps;
        var items = new List<Control>();
        var track = SceneTrackEngine.Current(_project);
        var index = track?.Scenes.FindIndex(s => s.StartFrame <= frame && frame < s.EndFrame) ?? -1;
        if (track is not null && index >= 0)
        {
            var scene = track.Scenes[index];
            var kindMenu = new MenuItem { Header = $"Szene ist: {SceneSpan.KindLabel(scene.Kind)}" };
            var kinds = new List<MenuItem>();
            foreach (var kind in SceneSpan.Kinds)
            {
                var item = new MenuItem { Header = SceneSpan.KindLabel(kind), IsEnabled = kind != scene.Kind };
                item.Click += (_, _) => EditScenes(t => SceneTrackEngine.Relabel(t, index, kind), $"Szene ist jetzt „{SceneSpan.KindLabel(kind)}“.");
                kinds.Add(item);
            }
            kindMenu.ItemsSource = kinds;
            items.Add(kindMenu);

            var split = new MenuItem { Header = $"Neue Szenengrenze bei {TimelineControl.FormatTime(frame, fps)}" };
            split.Click += (_, _) => EditScenes(t => SceneTrackEngine.SplitAt(t, frame, fps), "Szenengrenze eingefügt.");
            items.Add(split);

            // The nearer boundary of this scene; the first scene has none at its start.
            var boundary = index > 0 && (index + 1 >= track.Scenes.Count || frame - scene.StartFrame <= scene.EndFrame - frame) ? index : index + 1;
            if (boundary > 0 && boundary < track.Scenes.Count)
            {
                var at = track.Scenes[boundary].StartFrame;
                var remove = new MenuItem { Header = $"Szenengrenze bei {TimelineControl.FormatTime(at, fps)} verwerfen" };
                remove.Click += (_, _) => EditScenes(t => SceneTrackEngine.RemoveBoundary(t, boundary), "Szenengrenze verworfen.");
                items.Add(remove);
            }
            items.Add(new Separator());
            var adopt = new MenuItem { Header = "Szenen als Abschnitte übernehmen (Musik schützen)" };
            adopt.Click += (_, _) => AdoptScenesAsSections();
            items.Add(adopt);
        }
        var detect = new MenuItem
        {
            Header = track is null ? "Szenen erkennen" : "Szenen neu erkennen (eigene Änderungen gehen verloren)",
            IsEnabled = !_busy,
        };
        detect.Click += async (_, _) => await DetectScenesAsync();
        items.Add(detect);

        var menu = new ContextMenu { ItemsSource = items };
        Timeline.ContextMenu = menu;
        menu.Open(Timeline);
    }
}
