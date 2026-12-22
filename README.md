# Rocket Viewer

Rocket Viewer ist eine deutschsprachige Windows-App für Rocket League. Sie zeigt laufende Matches, wertet gespeicherte Replays aus und vergleicht die Leistung von **zwei Spielerkonten**. Beide Spieler können auf eigenen PCs spielen und ihre Ergebnisse über einen selbst betriebenen Server zusammenführen.

![Rocket Viewer im Tab Spielstil & Duo mit Radardiagramm und Teamstatistik aus 64 simulierten Partien](docs/rocket-viewer.png)

| Ich möchte … | Einstieg |
| --- | --- |
| die App bauen, einrichten und ein Spiel aufzeichnen | [Windows-App](windows/README.md) |
| die Übertragung ohne Rocket League ausprobieren | [Lokaler Testlauf](#lokaler-testlauf) |
| einen gemeinsamen Server betreiben oder aktualisieren | [Docker, PostgreSQL und Traefik](docs/Server.md) |
| die Stats API prüfen oder ohne Desktop-App aufzeichnen | [Kommandozeilen-Client](docs/Kommandozeile.md) |
| verstehen, wie Daten verarbeitet werden, oder mitentwickeln | [Architektur, HTTP-API und Tests](docs/Entwicklung.md) |

## Was zeigt die App?

- **Übersicht und Live** zeigen im Aktivitätskalender, wann du gespielt hast, und während eines Matches den Spielstand, die Spieluhr und die letzten Ereignisse. Spielen beide Konten im selben Match, teilen sie sich eine Anzeige.
- **Statistik und Analyse** zeigen unter anderem Fahrzeugwerte, persönliche Rekorde, Leistungsverläufe und Schusskarten. Wähle mehrere Partien mit Strg aus oder vergleiche zwei Zeiträume.
- **Coaching und Duo-Analyse** vergleichen deine Tagesform mit früheren Spielen und zeigen, wie ihr zusammenspielt. Der Tilt-Check sucht nach Leistungseinbrüchen nach Niederlagenserien. Er kann deinen Gemütszustand nicht messen.
- **Replays und 2D-Analyse** zeigen die Bewegungen auf dem Spielfeld. Der Rückblick erklärt, was für dich und dein Team schlechter lief als üblich. Bei einer verspielten Führung kannst du direkt zur entscheidenden Szene springen.

## Lokaler Testlauf

Auf einem Windows-x64-PC brauchst du Docker mit Compose und für den Start aus dem Quellcode das .NET 10 SDK. Öffne PowerShell im Stammverzeichnis des Repositories. Für diesen Test brauchst du weder ein laufendes Spiel noch einen zweiten PC.

1. [Server lokal einrichten](docs/Server.md#lokal-starten) und prüfen, ob [der Server antwortet](http://127.0.0.1:8080/health).
2. Die App aus dem Quellcode starten.

   ```powershell
   dotnet run --project .\windows\RocketViewer.Desktop -c Release
   ```

3. Unter **Einstellungen** die Serveradresse auf `http://127.0.0.1:8080` setzen, `spieler1` auswählen und den Wert von `RV_TOKEN_PLAYER1` aus deiner `.env` eintragen. **Speichern und starten** wählen. Falls die App nach der PrimaryId fragt, kannst du direkt zur Simulation wechseln. Erst für die echte Aufzeichnung brauchst du diese Konto-ID.
4. Unter **Diagnose** die Simulation starten. Prüfe unter [Verwaltung](http://127.0.0.1:8080/admin) mit deinem `RV_ADMIN_TOKEN`, ob simulierte Aufzeichnungen ankommen. Mit **Serverausfall simulieren** kannst du beobachten, wie der Upload-Puffer wächst und nach dem Wiederverbinden geleert wird.
5. Die Simulation beenden. Für echte Spiele die [Stats API und das eigene Konto einrichten](windows/README.md#start). Für einen zweiten PC brauchst du eine [erreichbare HTTPS-Adresse](docs/Server.md#zugriff-von-einem-zweiten-pc) und den zweiten Spielertoken.

## Woher kommen die Daten?

```mermaid
flowchart LR
    RL["Rocket League"] -->|lokaler WebSocket| App["Windows-App"]
    Datei["Lokale .replay-Dateien"] --> App
    App --> Karte["2D-Analyse auf dem PC"]
    App -->|Live-Pakete und Replay-Statistiken| API["Node.js-Server"]
    API <--> DB[("PostgreSQL")]
    API -->|gemeinsame Auswertungen| App
```

**Live-Aufzeichnung** liefert Ereignisse wie Ballkontakte und Paraden. Bei Verbindungsabbrüchen bleiben ausstehende Uploads lokal gepuffert. Live-Ereignisse können Anzeigenamen enthalten.

**Replay-Import** liest bereits gespeicherte Dateien automatisch oder auf Auswahl ein. Die App überträgt Spielwerte und Torfolgen. Originaldateien, ihre Pfade, Namen aus den Replay-Dateien und die Bewegungsdaten der 2D-Analyse bleiben lokal. Für die persönliche Statistik muss ein Spielername eindeutig zugeordnet sein.

**Gemeinsame Historie** kennzeichnet Partien als `live`, `replay` oder `live+replay`. Mit derselben Match-ID zählt die Partie pro Spieler einmal. Ohne gemeinsame ID können Überschneidungen unerkannt bleiben. Simulationen werden getrennt von echten Spielen gespeichert.

## Häufige Fragen

| Problem | Erster Prüfschritt |
| --- | --- |
| Ein importiertes Replay fehlt in meiner Statistik. | Unter **Replays** den Synchronisierungsstand prüfen und frühere Spielernamen ergänzen. Unter **Analyse & Historie → Gesamte Historie → Mit Replay** sind auch Partien ohne Zuordnung sichtbar. |
| Ältere Spiele fehlen in der Analyse. | Die erste Seite enthält 50 Matches. **Ältere laden** oder **Gesamte Historie** wählen und die Filter prüfen. |
| Die 2D-Ansicht lässt sich auf dem zweiten PC nicht öffnen. | Für die Bewegungen braucht die App die lokale Originaldatei. Importiere sie auf diesem PC. |
| Die Live-Ansicht bleibt leer. | Stats API, Spielerkonto und Playlist prüfen. Unbekannte Playlists werden nicht automatisch aufgezeichnet. |
| Der Upload bleibt im Puffer. | Serveradresse, Spielerslot und zugehörigen Token prüfen. Bei einem Versionskonflikt [Server und Clients aktualisieren](docs/Server.md#aktualisieren). |

Die [Projektspezifikation](https://github.com/MeFlo/Doku/blob/main/Projekte/Rocket-League-Statistik/README.md) beschreibt den Hintergrund des Projekts.
