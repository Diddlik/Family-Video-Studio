using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using FamilyVideoStudio.Core;

namespace FamilyVideoStudio.Desktop;

/// <summary>
/// Ticket 14: direction prompts as templates for all projects (next to the projects, local only) and the
/// history of AI direction runs per project.
/// </summary>
public partial class MainWindow
{
    private PromptTemplateStore PromptTemplates => new(_store.DirectoryPath);
    private bool _fillingTemplates;

    private string? SelectedTemplateName => (PromptTemplateBox.SelectedItem as ComboBoxItem)?.Tag as string;

    private void FillPromptTemplates(string? select = null)
    {
        _fillingTemplates = true;
        try
        {
            PromptTemplateBox.Items.Clear();
            foreach (var t in PromptTemplates.All())
            {
                var item = new ComboBoxItem { Content = t.Name, Tag = t.Name };
                ToolTip.SetTip(item, t.Prompt);
                PromptTemplateBox.Items.Add(item);
            }
            PromptTemplateBox.SelectedItem = PromptTemplateBox.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(i => string.Equals(i.Tag as string, select, StringComparison.CurrentCultureIgnoreCase));
            PromptTemplateBox.PlaceholderText = PromptTemplateBox.Items.Count == 0 ? "Noch keine Vorlagen" : "Vorlage einfügen …";
        }
        finally
        {
            _fillingTemplates = false;
        }
    }

    private void OnPromptTemplateSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (_fillingTemplates || SelectedTemplateName is not { } name || PromptTemplates.Find(name) is not { } template) return;
        ApplyPrompt(template.Prompt, template.Preset, template.TargetMinutes);
        Announce($"Vorlage „{template.Name}“ eingefügt.");
    }

    /// <summary>Puts a prompt into the field, with its preset and target time if it has them.</summary>
    private void ApplyPrompt(string prompt, string? presetId, double? targetMinutes)
    {
        DirectorPromptBox.Text = prompt;
        if (presetId is not null
            && PresetBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag as string == presetId) is { } presetItem)
        {
            _applyingPromptTemplate = true;
            try { PresetBox.SelectedItem = presetItem; }
            finally { _applyingPromptTemplate = false; }
        }
        if (targetMinutes is { } minutes)
            TargetMinutesBox.Text = minutes.ToString("0.##", CultureInfo.CurrentCulture);
        else if (presetId is not null)
            TargetMinutesBox.Text = "";
    }

    /// <summary>The target time in the field, if the preset uses one and it is a valid number.</summary>
    private double? CurrentTargetMinutes()
    {
        if (!TargetDurationRow.IsVisible || string.IsNullOrWhiteSpace(TargetMinutesBox.Text)) return null;
        var raw = TargetMinutesBox.Text.Trim().Replace(',', '.');
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var m) && m > 0 ? m : null;
    }

    private async Task SaveTemplateAsync(string prompt, string? presetId, double? targetMinutes, string suggestedName)
    {
        if (string.IsNullOrWhiteSpace(prompt))
        {
            Announce("Der Prompt ist leer, es gibt nichts zu speichern.", isError: true);
            return;
        }
        var name = await PromptAsync("Als Vorlage speichern",
            "Die Vorlage gilt für alle Projekte und bleibt auf diesem Rechner. Preset und Zielzeit werden mitgespeichert.",
            suggestedName, "Speichern");
        if (name is null) return;
        var template = new PromptTemplate { Name = name, Prompt = prompt, Preset = presetId, TargetMinutes = targetMinutes };
        try
        {
            if (PromptTemplates.Find(name) is { } existing)
            {
                if (!await ConfirmAsync("Vorlage überschreiben", $"Es gibt schon eine Vorlage „{existing.Name}“. Überschreiben?", [], "Überschreiben"))
                    return;
                PromptTemplates.Save(template, overwrite: true);
            }
            else
                PromptTemplates.Save(template, overwrite: false);
            FillPromptTemplates(select: name.Trim());
            Announce($"Vorlage „{name.Trim()}“ gespeichert.");
        }
        catch (Exception ex)
        {
            Announce(ex.Message, isError: true);
        }
    }

    private void OnPromptTemplateMenuClick(object? sender, RoutedEventArgs e)
    {
        var selected = SelectedTemplateName;
        var prompt = DirectorPromptBox.Text?.Trim() ?? "";
        var items = new List<Control>();

        var saveNew = new MenuItem { Header = "Aktuellen Prompt als Vorlage speichern …", IsEnabled = prompt.Length > 0 };
        saveNew.Click += async (_, _) => await SaveTemplateAsync(prompt, SelectedPreset.Id, CurrentTargetMinutes(), selected ?? "");
        items.Add(saveNew);

        if (selected is not null)
        {
            var overwrite = new MenuItem { Header = $"„{selected}“ mit aktuellem Prompt überschreiben", IsEnabled = prompt.Length > 0 };
            overwrite.Click += (_, _) =>
            {
                try
                {
                    PromptTemplates.Save(new PromptTemplate { Name = selected, Prompt = prompt, Preset = SelectedPreset.Id, TargetMinutes = CurrentTargetMinutes() }, overwrite: true);
                    FillPromptTemplates(select: selected);
                    Announce($"Vorlage „{selected}“ überschrieben.");
                }
                catch (Exception ex) { Announce(ex.Message, isError: true); }
            };
            items.Add(overwrite);

            var rename = new MenuItem { Header = $"„{selected}“ umbenennen …" };
            rename.Click += async (_, _) =>
            {
                var name = await PromptAsync("Vorlage umbenennen", $"Neuer Name für „{selected}“:", selected, "Umbenennen");
                if (name is null) return;
                try
                {
                    PromptTemplates.Rename(selected, name);
                    FillPromptTemplates(select: name.Trim());
                    Announce($"Vorlage heißt jetzt „{name.Trim()}“.");
                }
                catch (Exception ex) { Announce(ex.Message, isError: true); }
            };
            items.Add(rename);

            var delete = new MenuItem { Header = $"„{selected}“ löschen" };
            delete.Click += async (_, _) =>
            {
                if (!await ConfirmAsync("Vorlage löschen", $"Die Vorlage „{selected}“ wird gelöscht. Der Text im Prompt-Feld bleibt.", [], "Löschen")) return;
                PromptTemplates.Delete(selected);
                FillPromptTemplates();
                Announce($"Vorlage „{selected}“ gelöscht.");
            };
            items.Add(delete);
        }

        var resetToPreset = new MenuItem { Header = "Preset-Standardprompt wiederherstellen" };
        resetToPreset.Click += (_, _) =>
        {
            DirectorPromptBox.Text = SelectedPreset.DefaultPrompt;
            Announce($"Standardprompt für „{SelectedPreset.Name}“ geladen.");
        };
        items.Add(resetToPreset);

        var clearPrompt = new MenuItem { Header = "Prompt-Feld leeren", IsEnabled = prompt.Length > 0 };
        clearPrompt.Click += (_, _) => DirectorPromptBox.Text = "";
        items.Add(clearPrompt);

        var menu = new ContextMenu { ItemsSource = items };
        PromptTemplateMenuBtn.ContextMenu = menu;
        menu.Open(PromptTemplateMenuBtn);
    }

    private async void OnPromptHistoryClick(object? sender, RoutedEventArgs e)
    {
        if (_project is null) return;
        var runs = _project.DirectorHistory ?? [];
        var dialog = new Window
        {
            Title = $"KI-Regie-Verlauf · {_project.Name}",
            Width = 640,
            Height = 520,
            MinWidth = 480,
            MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var gray = new SolidColorBrush(Color.Parse("#8B949E"));
        var list = new ListBox { SelectionMode = SelectionMode.Single };
        list.ItemsSource = runs.Select((run, i) =>
        {
            var current = DirectorHistory.MatchesCurrentDraft(_project, run);
            var target = run.TargetMinutes is { } m ? $" · Ziel {m:0.##} min" : "";
            return new ListBoxItem
            {
                Tag = i,
                Content = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = $"{run.At.ToLocalTime():dd.MM.yyyy HH:mm} · {EditPreset.ById(run.Preset).Name}{target}"
                                + (current ? "   ● aktueller Schnitt" : ""),
                            FontWeight = FontWeight.SemiBold,
                            Foreground = current ? new SolidColorBrush(Color.Parse("#7EE2B8")) : Brushes.White,
                        },
                        new TextBlock
                        {
                            Text = string.IsNullOrWhiteSpace(run.Prompt) ? "(ohne Prompt)" : run.Prompt,
                            TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis,
                        },
                        new TextBlock
                        {
                            Text = $"{run.Model} · {run.Shots} Einstellungen · Film {TimeSpan.FromSeconds(run.KeptSeconds):h\\:mm\\:ss} · {run.Summary}",
                            FontSize = 11, Foreground = gray, TextWrapping = TextWrapping.Wrap,
                        },
                    },
                },
            };
        }).ToList();

        var loadBtn = new Button { Content = "In Prompt laden", Classes = { "accent" }, IsEnabled = false };
        var saveBtn = new Button { Content = "Als Vorlage speichern …", IsEnabled = false };
        var closeBtn = new Button { Content = "Schließen" };
        DirectorRun? Selected() => (list.SelectedItem as ListBoxItem)?.Tag is int i && i < runs.Count ? runs[i] : null;
        list.SelectionChanged += (_, _) => loadBtn.IsEnabled = saveBtn.IsEnabled = Selected() is not null;
        loadBtn.Click += (_, _) =>
        {
            if (Selected() is not { } run) return;
            ApplyPrompt(run.Prompt, run.Preset, run.TargetMinutes);
            dialog.Close();
            Announce("Prompt aus dem Verlauf geladen. „Smart- / KI-Schnitt anwenden“ führt ihn erneut aus.");
        };
        saveBtn.Click += async (_, _) =>
        {
            if (Selected() is { } run)
                await SaveTemplateAsync(run.Prompt, run.Preset, run.TargetMinutes, "");
        };
        closeBtn.Click += (_, _) => dialog.Close();

        var top = new TextBlock
        {
            Text = runs.Count == 0
                ? "Noch keine KI-Regie in diesem Projekt. Jeder Lauf wird hier mit Prompt und Ergebnis festgehalten (höchstens 50)."
                : "Neueste zuerst, höchstens 50. Grün markiert: der aktuelle Schnitt ist genau das Ergebnis dieses Laufs.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.Parse("#9AA6B2")),
            Margin = new Thickness(0, 0, 0, 10),
        };
        var bottom = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 12, 0, 0),
            Children = { saveBtn, loadBtn, closeBtn },
        };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        dialog.Content = new DockPanel { Margin = new Thickness(18), Children = { top, bottom, list } };
        await dialog.ShowDialog(this);
    }
}
