using Avalonia.Interactivity;
using Avalonia.Threading;
using FamilyVideoStudio.Core;
using FamilyVideoStudio.Desktop.Controls;

namespace FamilyVideoStudio.Desktop;

/// <summary>Title card and closing card (ticket 25): editing and the preview in the live monitor.</summary>
public partial class MainWindow
{
    private readonly HashSet<string> _cardRenders = [];

    private async void OnIntroCardClick(object? sender, RoutedEventArgs e) => await EditCardAsync(intro: true);
    private async void OnOutroCardClick(object? sender, RoutedEventArgs e) => await EditCardAsync(intro: false);

    private async Task EditCardAsync(bool intro)
    {
        if (_project?.Draft is not { } draft || _project.Synchronization is null || _busy) return;
        CommitPendingTitleEdit();
        _mpv.Pause();
        var window = new TitleCardWindow(_project, intro, intro ? draft.Intro : draft.Outro, StillAtPlayhead);
        await window.ShowDialog(this);
        if (!window.Accepted) return;
        var card = window.Result;
        var message = card is null
            ? (intro ? "Titelkarte entfernt." : "Abspann entfernt.")
            : (intro ? "Titelkarte übernommen." : "Abspann übernommen.") + " Die Vorschau im Monitor wird gerechnet.";
        ExecuteDraftEdit(() => ConcertDraftEngine.SetCards(_project!, intro ? card : draft.Intro, intro ? draft.Outro : card), message);
    }

    /// <summary>The camera picture the film shows at the playhead (inside a removed part: the camera planned there).</summary>
    private TitleCardWindow.StillSource? StillAtPlayhead()
    {
        if (_project?.Draft is not { } draft || _project.Synchronization is not { } sync) return null;
        var frame = Math.Clamp(Timeline.PlayheadFrame, sync.StartFrame, sync.EndFrame - 1);
        var clips = draft.Video.Any(c => c.StartFrame <= frame && frame < c.EndFrame) ? draft.Video : ConcertDraftEngine.UncutVideo(_project);
        var clip = clips.FirstOrDefault(c => c.StartFrame <= frame && frame < c.EndFrame);
        return new TitleCardWindow.StillSource(frame, clip?.Recording, clip?.SourceIndex, clip?.StreamIndex, TimelineControl.FormatTime(frame, sync.Fps));
    }

    /// <summary>
    /// The card previews for the monitor: only in the cut film, and only when they are rendered. A missing one is rendered
    /// in the background; the monitor reloads when it is ready.
    /// </summary>
    private (CardPreviewPart? Intro, CardPreviewPart? Outro) CardPreviews()
    {
        if (!_skipCuts || _project?.Draft is not { } draft || _project.Synchronization is not { } sync || _edlDir is null)
            return (null, null);
        CardPreviewPart? Part(TitleCard? card, bool intro)
        {
            if (card is null) return null;
            var path = CardPreviewRenderer.FileFor(_project, card, intro, _edlDir);
            if (!File.Exists(path))
            {
                RenderCardPreview(card, intro, path);
                return null;
            }
            return new CardPreviewPart(path, CardTiming.CardFrames(card, sync.Fps) / (double)sync.Fps, card.Audio == TitleCard.AudioSilence);
        }
        return (Part(draft.Intro, true), Part(draft.Outro, false));
    }

    private void RenderCardPreview(TitleCard card, bool intro, string path)
    {
        if (_project is not { } project || _edlDir is not { } dir || !_cardRenders.Add(path)) return;
        var snapshot = card.Clone();
        _ = Task.Run(async () =>
        {
            string? error = null;
            try
            {
                await CardPreviewRenderer.RenderAsync(project, snapshot, intro, dir, CancellationToken.None);
                // Older previews of this card are no longer needed.
                foreach (var old in Directory.EnumerateFiles(dir, $"{project.Id}_card_{(intro ? "intro" : "outro")}_*.mp4"))
                    if (!string.Equals(old, path, StringComparison.OrdinalIgnoreCase))
                        try { File.Delete(old); } catch { }
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _cardRenders.Remove(path);
                if (error is not null)
                {
                    Announce($"Vorschau der {(intro ? "Titelkarte" : "Abspann-Karte")} nicht möglich: {error}", isError: true);
                    return;
                }
                // Reload only if this is still the card of the open project.
                var current = intro ? _project?.Draft?.Intro : _project?.Draft?.Outro;
                if (ReferenceEquals(_project, project) && current is not null && _edlDir is not null
                    && CardPreviewRenderer.FileFor(project, current, intro, _edlDir) == path && _activeEdl is not null)
                    ReloadPlayback(keepFrame: Timeline.PlayheadFrame, autoPlay: !_mpv.IsPaused);
            });
        });
    }
}
