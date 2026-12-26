# Claude Workbench für Visual Studio

![Claude Workbench](ClaudeVsix/Resources/MarketplaceIcon.png)

Eigenständiges Add-in für Visual Studio 2022 und 2026 unter Windows x64. Claude Workbench verwendet die Chat-Oberfläche von [Codex Workbench](https://github.com/ElDuderinoBerlin/CodexWorkbench) mit der lokal installierten Claude-Code-CLI. Beide Erweiterungen haben eigene VSIX- und Paket-IDs.

## Installation

1. [Claude Code installieren](https://code.claude.com/docs/en/setup) und mit `claude auth login` anmelden. Die Integration wurde mit Version 2.1.357 getestet.
2. `Claude-Workbench-for-Visual-Studio-<VERSION>.vsix` installieren und Visual Studio starten.
3. Eine Lösung, ein Projekt oder eine Datei öffnen. Unter **Ansicht → Claude Workbench** den Chat aufrufen.
4. Über das Zahnrad unter **Allgemein → Claude Code** die Vorgaben einstellen.

Claude Workbench prüft die Anmeldung über `claude auth status --json`. Bei fehlender oder abgelaufener Anmeldung startet **Anmelden** den CLI-Dialog. **Prüfen** liest den Status erneut ein. Die Kontingentanzeige zeigt den gemeldeten Tarif.

## Kontextmenüs

Im Editor öffnet **Edit with Claude Inline…** (Alt+7) eine Eingabe für die markierte Passage oder die aktuelle Zeile. Claude liefert eine Vorschau. Erst **Übernehmen** ersetzt den Text. Bei zwischenzeitlichen Änderungen muss der Vorschlag neu erstellt werden. **Add Selection to Claude** (Alt+K) fügt die Auswahl mit Dateipfad in den Chatentwurf ein.

Im Editor und im Projektmappen-Explorer bietet das Untermenü **Claude Workbench** folgende Aktionen.

- **Add to Claude** ergänzt den Entwurf um die Auswahl oder die Datei- und Projektpfade.
- **Explain**, **Write Unit Tests** und **Review** verwenden den gewählten Code oder die ausgewählten Elemente.
- **Review Changes** prüft vorgemerkte und weitere Änderungen an versionierten Dateien.
- **Suggest Commit Message** berücksichtigt zuerst die vorgemerkten Änderungen. Ist der Index leer, verwendet Claude die Änderungen im Arbeitsverzeichnis.
- **Write Pull Request Description** vergleicht den aktuellen Branch mit dem ermittelten Basisbranch. Fehlt ein Branch-Diff, dienen lokale Änderungen als Grundlage.

Die Analysebefehle starten bei leerer Eingabe eine Chat-Anfrage. Bei einem vorhandenen Entwurf ergänzen sie den Text zur Prüfung. Commit-Nachricht und Pull-Request-Beschreibung erscheinen als Vorschläge im Chat.

## Architektur

```mermaid
flowchart LR
    Host["Visual Studio · VSSDK · .NET Framework 4.7.2"]
    Browser["WebView2 · Chat und Einstellungen"]
    Engine["ClaudeWorker.exe · .NET 11 · app-server"]
    Claude["Claude Code · print · stream-json"]
    Snapshot["ClaudeWorker.exe · Git-Snapshots"]
    FollowUp["ClaudeWorker.exe · follow-up-suggestion"]
    Host <-->|WebView2| Browser
    Host <-->|JSON-RPC über stdin und stdout| Engine
    Engine <-->|Standardstreams| Claude
    Host --> Snapshot
    Host --> FollowUp
    FollowUp --> Claude
```

Der VSIX-Host verwaltet WebView2, den IDE-Kontext und die native Inline-Diff-Ansicht. Er startet den gebündelten, eigenständig ausführbaren .NET-11-Worker. Dieser übersetzt die Chat-Anfragen in Claude-Code-Aufrufe, liefert Textabschnitte als Ereignisse zurück und verwendet für Folgefragen die Claude-Sitzungs-ID. Beim Schließen des Eingangs bricht der Worker aktive Anfragen ab und beendet den CLI-Prozessbaum.

Für Schreibzugriffe startet der Host einen separaten Worker, der den Git-Arbeitsbaum vor und nach der Anfrage mit einem temporären Index und Objektspeicher vergleicht. Der native Vergleich unterstützt Keep, Keep All, Undo und Redo. Optionale KI-Folgevorschläge verwenden einen weiteren isolierten Worker.

## Kontingent

Der äußere orange Ring zeigt das Fünf-Stunden-Limit, der innere blaue Ring das Wochenlimit. Beim Darüberfahren oder mit Tastaturfokus erscheinen beide Prozentwerte. Ein Klick öffnet die Details mit Rücksetzzeiten und dem Zeitpunkt der letzten Aktualisierung. Bei einer Warnung von Claude Code oder ab 90 Prozent erscheint ein ausblendbarer Hinweis über dem Eingabefeld.

Claude Workbench aktualisiert die Werte mit den `rate_limit_event`-Ereignissen der laufenden Chat-Anfragen. Die zuletzt gemeldeten Werte bleiben bis zum Ablauf des jeweiligen Zeitfensters sichtbar. Fehlende Angaben erscheinen als Strich. Die Anzeige selbst löst keine Modellanfrage aus. [Claude Agent SDK](https://code.claude.com/docs/en/agent-sdk/python)

## Einstellungen

| Einstellung | Verhalten |
| --- | --- |
| Standardmodell | Sonnet, Opus, Haiku und Fable, wenn Claude Code das Modell anbietet und der Tarif oder bestätigtes Nutzungsguthaben den Zugriff erlaubt. Das Modell lässt sich auch im Eingabefeld wählen. |
| Denkaufwand | Niedrig, mittel oder hoch. |
| Dateizugriff | Nur lesen, planen oder bearbeiten. Standardmäßig ist nur Lesen aktiv. |
| IDE-Kontext | Aktive Datei, Textauswahl und offene Tabs für den Chat bereitstellen. |
| Maximale Schritte | CLI-Standard oder 5, 10, 25 beziehungsweise 50 Schritte je Anfrage. |
| Arbeitsordner | Aktuelle Lösung oder explizit gewähltes Verzeichnis. |
| Claude Code CLI | Automatische Erkennung oder vollständiger Pfad zu `claude.exe`. |
| Sprache | Automatisch, Deutsch, Englisch, Spanisch, Französisch oder Portugiesisch. |
| Visual Studio | Tooltips, Folgevorschläge, optionale KI-Vorschläge und Diagnoseprotokolle. |

Die CLI läuft im eingeschränkten Modus. `Read`, `Glob` und `Grep` stehen für die Analyse bereit. Bei aktivierter Bearbeitung kommen `Edit` und `Write` hinzu. Shell-Befehle und MCP sind deaktiviert. KI-Folgevorschläge sind standardmäßig aus und erzeugen bei Aktivierung zusätzliche Modellanfragen. [Claude Code CLI-Referenz](https://code.claude.com/docs/en/cli-reference)

Claude Workbench speichert Einstellungen und Chatverläufe lokal unter `%LOCALAPPDATA%\ClaudeVsix`. Claude Code verwaltet seine eigenen Sitzungstranskripte. **Ansicht → Claude Runtime Diagnostics** zeigt Worker-Version, PID, CLI-Pfad und den letzten Startfehler.

## Build und Prüfung

Erforderlich sind Visual Studio mit der Workload **Visual Studio-Erweiterungsentwicklung**, das .NET Framework 4.7.2 Targeting Pack, Git, PowerShell 7 und das .NET SDK aus [global.json](global.json).

In der Developer PowerShell für Visual Studio ausführen

```powershell
msbuild ClaudeWorkbench.sln /restore /p:Configuration=Release /p:RestoreLockedMode=true
./scripts/Test-VsixPackage.ps1
./scripts/Test-Worker.ps1
dotnet run --file scripts/Test-Account.cs -c Release
dotnet run --file scripts/Test-Quota.cs -c Release
```

Die VSIX liegt unter `ClaudeVsix\bin\Release\Claude-Workbench-for-Visual-Studio-<VERSION>.vsix`. Der Dateiname enthält die vollständige Build-Version. Mit F5 startet das Debug-Projekt in der experimentellen Visual-Studio-Instanz.

[GitHub Actions](.github/workflows/build.yml) prüft den Build und stellt die VSIX als Artefakt bereit. Ein Tag mit der vollständigen Build-Version löst eine GitHub-Veröffentlichung aus.

## Versionierung

Die Version besteht aus Hauptversion, Nebenversion, Patch und Revision. Der Ausgangspunkt ist `1.1.0.8` mit acht erfolgreichen Builds bis einschließlich Commit `5b8c650`. Der erste Commit danach erhält `1.1.0.9`.

Jeder weitere Commit auf `main` erhöht die Revision um eins. Ein Merge zählt als ein Commit auf der Hauptlinie. Wiederholte Builds desselben Commits behalten dieselbe Version. Der Build benötigt die Git-Historie bis zum Ausgangspunkt. GitHub Actions lädt dafür die vollständige Historie.

`Directory.Build.targets` liest die Basisversion aus `ClaudeVsix\source.extension.vsixmanifest` und addiert die Anzahl der Commits auf der ersten Elternlinie seit dem Ausgangspunkt. Die berechnete Version steht im Paketmanifest, im Dateinamen, in den Assemblies und in der Diagnoseanzeige. Für eine Veröffentlichung muss der Tag genau dieser Version mit vorangestelltem `v` entsprechen.

## Herkunft

Die Visual-Studio-Integration basiert auf Codex Workbench von Martin Martinsson und dem [Codex Community Connector](https://github.com/rodrigojager/codex-visual-studio-extension) von Rodrigo Jager. Die [MIT-Lizenz](LICENSE), [Hinweise zum WebView-Bundle](ClaudeVsix/UI/Webview/SOURCE.md) und [Drittanbieterhinweise](THIRD-PARTY-NOTICES.md) dokumentieren die jeweiligen Bestandteile.
