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
    double VarietyBonus)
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
            VarietyBonus: 0.18),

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
            VarietyBonus: 0.22),

        new(
            Id: "vacation-highlights",
            Name: "Urlaub · Highlights (Kürzen)",
            Description: "Kürzt langes Material chronologisch auf die gewählte Zielzeit. Behält die schärfsten, ruhigsten und lebendigsten Momente über die gesamte Dauer.",
            Strategy: CutStrategy.CondenseHighlights,
            MinShotSeconds: 3.0,
            MaxShotSeconds: 8.0,
            DefaultKeepRatio: 0.25,
            AudioDynamicWeight: 0.35,
            SpeechWeight: 0.20,
            SharpnessWeight: 0.45,
            StabilityWeight: 0.45,
            VarietyBonus: 0.20),

        new(
            Id: "family-event",
            Name: "Familienereignis (Ausgewogen)",
            Description: "Kürzt Pausen und Verwackler auf die Zielzeit, bevorzugt Gespräche, Stimmen und ruhige, gut belichtete Szenen.",
            Strategy: CutStrategy.CondenseHighlights,
            MinShotSeconds: 4.0,
            MaxShotSeconds: 12.0,
            DefaultKeepRatio: 0.50,
            AudioDynamicWeight: 0.25,
            SpeechWeight: 0.55,
            SharpnessWeight: 0.40,
            StabilityWeight: 0.45,
            VarietyBonus: 0.16),
    ];

    public static EditPreset ById(string id) =>
        BuiltIn.FirstOrDefault(p => p.Id == id)
        ?? throw new ArgumentException($"Unbekanntes Schnitt-Preset: {id}", nameof(id));
}
