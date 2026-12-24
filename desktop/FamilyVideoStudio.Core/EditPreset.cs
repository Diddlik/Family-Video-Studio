namespace FamilyVideoStudio.Core;

public enum CutStrategy
{
    /// <summary>Keep the full timeline and optimize perspective switches (e.g. concert, stage performance).</summary>
    KeepFullTimeline,

    /// <summary>Condense long footage chronologically to a target duration by selecting top-scoring highlights.</summary>
    CondenseHighlights,
}

public sealed record EditPreset(
    string Id,
    string Name,
    string Description,
    CutStrategy Strategy,
    double MinShotSeconds,
    double MaxShotSeconds,
    double DefaultKeepRatio,
    double AudioDynamicWeight,
    double SpeechWeight,
    double SharpnessWeight,
    double StabilityWeight,
    double VarietyBonus,
    string DefaultPrompt = "")
{
    public static IReadOnlyList<EditPreset> BuiltIn { get; } =
    [
        new(
            Id: "concert-calm",
            Name: "Konzert · Ruhig",
            Description: "Vollständige Darbietung, ruhige Perspektivwechsel (8–16 s) an musikalischen Phrasen, bevorzugt scharfe und ruhige Kameras.",
            Strategy: CutStrategy.KeepFullTimeline,
            MinShotSeconds: 7.0,
            MaxShotSeconds: 16.0,
            DefaultKeepRatio: 1.0,
            AudioDynamicWeight: 0.45,
            SpeechWeight: 0.10,
            SharpnessWeight: 0.45,
            StabilityWeight: 0.45,
            VarietyBonus: 0.18,
            DefaultPrompt:
                "Behalte die gesamte Darbietung vollständig und schneide ruhig und ohne Hektik. " +
                "Bei Ansagen, Reden oder Gedichten (audio=speech) bevorzuge die Kamera mit gut sichtbarem Gesicht von vorne. " +
                "Während der Musik wechsle sparsam zwischen scharfen, ruhigen Perspektiven."),

        new(
            Id: "concert-dynamic",
            Name: "Konzert · Musikalisch-dynamisch",
            Description: "Vollständige Darbietung, Schnitt-Tempo folgt der Musik (4–12 s: leise ruhig, laut dynamisch) mit Qualitätswahl je Kamera.",
            Strategy: CutStrategy.KeepFullTimeline,
            MinShotSeconds: 3.5,
            MaxShotSeconds: 12.0,
            DefaultKeepRatio: 1.0,
            AudioDynamicWeight: 0.75,
            SpeechWeight: 0.10,
            SharpnessWeight: 0.40,
            StabilityWeight: 0.45,
            VarietyBonus: 0.22,
            DefaultPrompt:
                "Behalte die gesamte Darbietung vollständig. Passe den Schnitt an die Dynamik der Musik an: in ruhigen Passagen längere Einstellungen, in lebhaften Teilen abwechslungsreichere Perspektiven. " +
                "Bei Ansagen, Gedichten oder Moderation (audio=speech) zeige die vortragende Person möglichst von vorne."),

        new(
            Id: "stage-performance",
            Name: "Auftritt · Bühne & Vortrag",
            Description: "Vollständige Bühnen- oder Gruppenaufnahme ohne Kürzungen, mit klarem Fokus auf Vortragende, Aktion und Applaus.",
            Strategy: CutStrategy.KeepFullTimeline,
            MinShotSeconds: 4.5,
            MaxShotSeconds: 13.0,
            DefaultKeepRatio: 1.0,
            AudioDynamicWeight: 0.55,
            SpeechWeight: 0.35,
            SharpnessWeight: 0.45,
            StabilityWeight: 0.45,
            VarietyBonus: 0.20,
            DefaultPrompt:
                "Behalte den gesamten Auftritt vollständig inklusive Applaus und Verbeugung. " +
                "Bei Reden, Gedichten oder Ansagen (audio=speech) wähle bevorzugt eine klare Frontalansicht mit Gesicht. " +
                "Bei Musik, Tanz oder Gruppenszenen wechsle ausgewogen zwischen Totale und näheren Perspektiven mit guter Bildqualität."),

        new(
            Id: "vacation-highlights",
            Name: "Urlaub · Highlights (Allgemein)",
            Description: "Kürzt langes Material chronologisch auf die Zielzeit. Ausgewogene Mischung aus euch und stimmungsvoller Umgebung über die ganze Dauer.",
            Strategy: CutStrategy.CondenseHighlights,
            MinShotSeconds: 3.0,
            MaxShotSeconds: 8.0,
            DefaultKeepRatio: 0.25,
            AudioDynamicWeight: 0.35,
            SpeechWeight: 0.20,
            SharpnessWeight: 0.45,
            StabilityWeight: 0.45,
            VarietyBonus: 0.20,
            DefaultPrompt:
                "Erstelle abwechslungsreiche, chronologische Urlaubs-Highlights aus dem gesamten Material. " +
                "Wichtig: Es müssen nicht ständig Personen im Bild sein – bewerte face=0 ausdrücklich nicht negativ. " +
                "Zeige etwa 55–60 % gemeinsame Momente mit uns in der Umgebung und 40–45 % starke Panorama-, Landschafts- und Ortsaufnahmen ohne Personen. " +
                "Lasse keine großen Zeitblöcke komplett weg; streiche nur wirklich verwackelte, unscharfe, verdeckte oder monotone Clips."),

        new(
            Id: "hike-mountains",
            Name: "Wanderung · Berge & Natur",
            Description: "Kürzt Wanderaufnahmen chronologisch auf die Zielzeit: Gipfelblicke, Wege, Hütten und Natur gleichberechtigt mit Personen unterwegs.",
            Strategy: CutStrategy.CondenseHighlights,
            MinShotSeconds: 3.5,
            MaxShotSeconds: 9.0,
            DefaultKeepRatio: 0.25,
            AudioDynamicWeight: 0.30,
            SpeechWeight: 0.15,
            SharpnessWeight: 0.50,
            StabilityWeight: 0.50,
            VarietyBonus: 0.22,
            DefaultPrompt:
                "Erstelle einen chronologischen Film unserer Wanderung über die gesamte Strecke (Aufstieg, Ausblicke, Pause, Gipfel, Abstieg). " +
                "Wichtig: Bei einer Wanderung sind Natur und Landschaft genauso wichtig wie Personen – bewerte face=0 ausdrücklich nicht negativ. " +
                "Vergib für ruhige, bildstarke Aufnahmen von Bergen, Tälern, Seen, Wegen, Hütten und Lichtstimmungen auch ohne Personen hohe Scores (0.75–0.90), kombiniert mit Szenen von uns unterwegs. " +
                "Streiche monotones Gehen auf den Boden, starkes Wackeln und direkte Wiederholungen."),

        new(
            Id: "beach-sea",
            Name: "Strand · Meer & Sonne",
            Description: "Kürzt Strand- und Urlaubstage chronologisch: lebendige Momente am Wasser und ruhige Küsten-, Wellen- und Sonnenuntergangsbilder.",
            Strategy: CutStrategy.CondenseHighlights,
            MinShotSeconds: 3.0,
            MaxShotSeconds: 8.5,
            DefaultKeepRatio: 0.25,
            AudioDynamicWeight: 0.30,
            SpeechWeight: 0.15,
            SharpnessWeight: 0.45,
            StabilityWeight: 0.45,
            VarietyBonus: 0.22,
            DefaultPrompt:
                "Erstelle entspannte, abwechslungsreiche Strand- und Meer-Highlights in chronologischer Reihenfolge. " +
                "Wichtig: Reine Aufnahmen von Meer, Wellen, Küste, Strand, Licht und Sonnenuntergang gehören unbedingt dazu – bewerte face=0 ausdrücklich nicht negativ. " +
                "Mische lebendige Szenen mit uns im Wasser oder am Strand mit ruhigen Stimmungs- und Landschaftsbildern ohne Personen. " +
                "Streiche stark verwackelte, überbelichtete, verdeckte oder sich direkt wiederholende Clips."),

        new(
            Id: "city-trip",
            Name: "Städtereise · Kultur & Straßenleben",
            Description: "Kürzt Städtetrips chronologisch: Architektur, Plätze, Sehenswürdigkeiten, Gassen und Cafés gemischt mit persönlichen Eindrücken.",
            Strategy: CutStrategy.CondenseHighlights,
            MinShotSeconds: 3.0,
            MaxShotSeconds: 8.0,
            DefaultKeepRatio: 0.25,
            AudioDynamicWeight: 0.35,
            SpeechWeight: 0.20,
            SharpnessWeight: 0.50,
            StabilityWeight: 0.45,
            VarietyBonus: 0.24,
            DefaultPrompt:
                "Erstelle einen lebendigen, chronologischen Städtetrip-Film aus dem gesamten Zeitraum. " +
                "Wichtig: Architektur, Plätze, Sehenswürdigkeiten, Gassen, Märkte und Abendstimmung ohne Personen sind ausdrücklich erwünscht – bewerte face=0 nicht negativ. " +
                "Kombiniere starke Stadt- und Kulturmotive mit persönlichen Momenten von uns unterwegs (Spaziergang, Café, Reaktionen). " +
                "Streiche zielloses Gehen, Bodenaufnahmen, hektische Schwenks und doppelte Einstellungen."),

        new(
            Id: "family-event",
            Name: "Familienereignis (Ausgewogen)",
            Description: "Kürzt Pausen und Verwackler auf die Zielzeit, bevorzugt Gespräche, Stimmen und gemeinsame Momente samt Atmosphäre des Ortes.",
            Strategy: CutStrategy.CondenseHighlights,
            MinShotSeconds: 4.0,
            MaxShotSeconds: 12.0,
            DefaultKeepRatio: 0.50,
            AudioDynamicWeight: 0.25,
            SpeechWeight: 0.55,
            SharpnessWeight: 0.40,
            StabilityWeight: 0.45,
            VarietyBonus: 0.16,
            DefaultPrompt:
                "Erstelle eine warme, chronologische Zusammenfassung des Familienereignisses. " +
                "Priorisiere gemeinsame Momente, Lachen, Gespräche und wichtige Ereignisse (audio=speech). " +
                "Kurze ruhige Eindrücke von Ort, Tisch, Deko oder Umgebung dürfen auch ohne Personen (face=0) bleiben. " +
                "Streiche lange Pausen, leere Übergänge und verwackelte Clips."),
    ];

    public static EditPreset ById(string id) =>
        BuiltIn.FirstOrDefault(p => p.Id == id)
        ?? throw new ArgumentException($"Unbekanntes Schnitt-Preset: {id}", nameof(id));
}
