# 31 · Kleinigkeiten: Grafikkarten-Hinweis und Testwarnung

Status: resolved
Blocked by: Keine

- [Spezifikation](../spec.md)

## Ergebnis

- Der Hinweis in `ExportDialog.axaml.cs` erklärt bei aktiviertem Grafikkarten-Encoder in einfachen Worten den Unterschied zwischen Geschwindigkeit, Dateigröße und Qualität sowie wann „Prozessor“ sinnvoller ist.
- `Assert.NotNull(t.Keyframes);` vor dem Zugriff in `TitleTests.cs` beseitigt `CS8602`.

## Abnahme

- [x] Der Hinweis zur Qualität mit Grafikkarten-Encoder im Export-Dialog ist in einfachen Worten formuliert: was er bedeutet und wann man besser die CPU wählt.
- [x] Die Warnung CS8602 in `TitleTests.cs` Zeile 98 ist behoben; `dotnet test` baut ohne Warnungen.
