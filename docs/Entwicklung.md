# Architektur und Entwicklung

[Zur Projektübersicht](../README.md) · [Serverbetrieb](Server.md) · [Windows-App](../windows/README.md)

## Wo ändere ich was?

| Aufgabe | Einstieg im Quellcode |
| --- | --- |
| Lokale Stats API einrichten und Ereignisse erfassen | [GameSetup.cs](../windows/RocketViewer.Desktop/GameSetup.cs), [GameCapture.cs](../windows/RocketViewer.Desktop/GameCapture.cs) |
| Windows-Client mit dem Server verbinden | [ViewerClient.cs](../windows/RocketViewer.Desktop/ViewerClient.cs), [Settings.cs](../windows/RocketViewer.Desktop/Settings.cs) |
| Replay-Dateien einlesen, Spieler zuordnen und synchronisieren | [Replay.cs](../windows/RocketViewer.Desktop/Replay.cs), [ReplayStatistics.cs](../windows/RocketViewer.Desktop/ReplayStatistics.cs), [ReplaySync.cs](../windows/RocketViewer.Desktop/ReplaySync.cs) |
| 2D-Bewegungen auswerten und Rückblick anzeigen | [ReplayFrames.cs](../windows/RocketViewer.Desktop/ReplayFrames.cs), [ReplayReview.cs](../windows/RocketViewer.Desktop/ReplayReview.cs), [ReplayLab.Review.cs](../windows/RocketViewer.Desktop/ReplayLab.Review.cs) |
| Coaching, Chancen und Zusammenspiel berechnen | [Coaching.cs](../windows/RocketViewer.Desktop/Coaching.cs), [ChanceModel.cs](../windows/RocketViewer.Desktop/ChanceModel.cs), [DuoAnalysis.cs](../windows/RocketViewer.Desktop/DuoAnalysis.cs) |
| HTTP-Routen oder Datenbank ändern | [server.mjs](../src/server.mjs), [http-api.mjs](../src/http-api.mjs), [store.mjs](../src/store.mjs) |
| Uploads prüfen und verarbeiten | [protocol.mjs](../src/protocol.mjs), [replays.mjs](../src/replays.mjs) |
| Serverstatistiken und Analyseindex ändern | [statistics.mjs](../src/statistics.mjs), [analysis.mjs](../src/analysis.mjs), [results.mjs](../src/results.mjs) |
| Browseransicht der Verwaltung ändern | [admin.html](../src/admin.html), [admin-ui.mjs](../src/admin-ui.mjs) |
| Alternativen Node.js-Client ändern | [client.mjs](../src/client.mjs), [capture.mjs](../src/capture.mjs), [spool.mjs](../src/spool.mjs) |

## Von der Aufnahme zur Statistik

1. **Erfassung.** Der jeweilige Client liest den lokalen WebSocket von Rocket League. Für reguläre Spiele prüft er unter anderem Playlist, Match-GUID und eigene Teilnahme. Die Windows-App kann für bestätigtes Training und Freeplay eine lokale GUID vergeben.
2. **Auswahl der Felder.** Der Client übernimmt bekannte Felder und ersetzt Kontokennungen durch Spielerslots und matchlokale Teilnehmernummern. Anzeigenamen können in Live-Ereignissen erhalten bleiben. Prüfe bei neuen Feldern auch die serverseitige Validierung.
3. **Übertragung.** Live-Pakete bleiben bis zur Speicherbestätigung lokal gepuffert. Eine Wiederholung derselben Paket-ID mit identischem Inhalt erzeugt keinen weiteren Datensatz. Bei abweichendem Inhalt antwortet der Server mit HTTP 422.
4. **Replay-Abgleich.** Die App vergleicht die lokalen Revisionen mit denen des angemeldeten Uploaders. Die Tabelle `replay_sources` enthält die übertragenen Replay-Daten. Beide Spieler können eigene Aufnahmen desselben Matches besitzen.
5. **Auswertung.** Bei gleicher Match-ID ergänzen Replay-Zähler die Live-Aufnahme. Ereignisse und Sitzungen bleiben erhalten. Die Statistik zählt pro Spieler einmal. Positionsabhängige Auswertungen berechnet die Windows-App lokal aus der Originaldatei.

## HTTP-API

Die folgenden Pfade beziehen sich auf den Rocket-Viewer-Server. Der lokale WebSocket des Spiels ist eine separate Schnittstelle. Für `/api/` erwartet der Server den Header `Authorization: Bearer <Spielertoken>`. Für die Verwaltung liefert `POST /admin/login` mit dem JSON-Feld `password` einen Sitzungstoken im Feld `token`. Verwende ihn als Bearer-Token für die Admin-Anfragen und beende die Sitzung mit `POST /admin/logout`.

| Methode und Pfad | Zweck |
| --- | --- |
| `GET /health` | Bereitschaft ohne Anmeldung prüfen |
| `GET /api/version` | Protokollversion abfragen |
| `POST /api/batches` | Komprimierte Live-Pakete hochladen |
| `GET /api/replays` | Replay-IDs und Revisionen des angemeldeten Uploaders abrufen |
| `POST /api/replays` | Komprimierte Replay-Daten synchronisieren |
| `GET /api/live` | Aktuellen Stand abrufen |
| `GET /api/now-playing` | Geteilten Titel des anderen Spielers oder `track: null` abrufen |
| `POST /api/now-playing` | Gzip-komprimiertes JSON mit `version: 1` und `track` (Objekt mit `title` und `artist` oder `null` zum Löschen). Die Freigabe läuft nach 15 Sekunden ab. |
| `GET /api/matches` | Letzte Matches abrufen |
| `GET /api/analysis` | Historie in Seiten zu 50 Matches abrufen, mit `offset` weiterblättern |
| `GET /api/statistics` | Statistik mit `days=7`, `30`, `90` oder `all` und optional `category=casual`, `ranked` oder `turnier` abrufen |
| `GET /api/performance` | Zusammengefasste Leistungswerte abrufen |
| `GET /admin/status` | Datenbank, Uploads und Fortschritt der Neuberechnung prüfen |
| `POST /admin/rebuild` | Analyseindex neu berechnen lassen |

Für `live`, `matches`, `analysis`, `statistics` und `performance` ist der Abfrageparameter `source=real` oder `source=simulation` erforderlich. Er trennt echte Spiele und Testdaten. Das Feld `origin` der Matchdaten unterscheidet dagegen `live`, `replay` und `live+replay`.

Beispiel für die erste Seite der simulierten Historie in PowerShell, wenn der Spielertoken bereits als Umgebungsvariable gesetzt ist. PowerShell lädt die Compose-Datei `.env` nicht automatisch.

```powershell
$headers = @{ Authorization = "Bearer $env:RV_TOKEN_PLAYER1" }
Invoke-RestMethod -Uri "http://127.0.0.1:8080/api/analysis?source=simulation&offset=0" -Headers $headers
```

## Änderungen prüfen

Mit Node.js 24 und dem .NET 10 SDK führt `npm run test:all` unter Windows die Server- und Windows-Prüfungen sowie den Desktop-Build aus. Nach `npm ci` ist dafür keine produktive Datenbank erforderlich. Der lokale Testlauf meldet vorab Dateien mit uncommitteten Änderungen an Tests und Testkonfiguration.

### Feste Erwartungen

- [Serverfälle](../test/regression.test.mjs) prüfen unter anderem Paketgrenzen, ungültige Daten, Replay-Import, frühzeitiges Verlassen und doppelt aufgenommene Tore.
- [Statistik](../test/statistics.test.mjs) spielt eine feste Woche in einer leeren PGlite-Datenbank durch. Vier reguläre Matches ergeben zwei Siege, zwei Niederlagen, acht Tore, einen Median von zwei und eine laufende Serie von zwei Siegen. Erneute Uploads, Simulation und Training dürfen diese Werte nicht verändern.
- [Windows-Fälle](../windows/RocketViewer.Checks/RegressionChecks.cs) prüfen feste Zahlen und Zustandswechsel. Bei 60 Sekunden Restzeit und einem Tor Vorsprung ohne historische Daten muss das Modell beispielsweise 80 Prozent ausgeben. Die Zeitwerte werden vorgegeben.

Wenn eine Prüfung fehlschlägt, zuerst die Abweichung im Produktcode untersuchen. Bei einer beabsichtigten fachlichen Änderung die bisherigen und die neuen Werte sowie die Begründung im Pull Request dokumentieren. Geänderte, entfernte oder übersprungene Tests ausdrücklich nennen.

### GitHub und Benachrichtigungen

Der Workflow [Regressionstests](../.github/workflows/regression.yml) läuft bei Pushes und Pull Requests. Wenn sich die Testordner geändert haben, prüft er zusätzlich den aktuellen Produktcode mit den bisherigen Tests aus dem vorherigen Stand des Branches bzw. dem Zielbranch. Ein Unterschied bleibt als fehlgeschlagene Prüfung sichtbar. Bei einem neuen Branch ohne vorherigen Stand oder einem manuellen Lauf entfällt der Vergleich.

[CODEOWNERS](../.github/CODEOWNERS) ordnet Änderungen an Tests und Prüfkonfiguration dem Repository-Inhaber zu. Bei einem Push auf `master` mit solchen Änderungen legt der [Meldeworkflow](../.github/workflows/test-notification.yml) ein GitHub-Issue an und weist es dem Inhaber zu. Dafür müssen GitHub Actions und Issues aktiviert sein und der Workflow Schreibzugriff auf Issues haben. Die Zustellung per E-Mail hängt von den persönlichen GitHub-Einstellungen ab. Die Workflows allein verhindern keinen direkten Push auf den Branch.

Führe die Befehle im Stammverzeichnis aus. Für den Server und den Kommandozeilen-Client brauchst du Node.js ab Version 24. Die [Tests](../test) verwenden PGlite für den HTTP-Integrationstest und laufen ohne Docker.

```sh
npm ci
npm test
```

Unter Windows mit .NET 10 SDK kannst du die Desktop-App kompilieren und die [Prüfungen](../windows/RocketViewer.Checks) starten.

```powershell
dotnet build .\windows\RocketViewer.Desktop -c Release
dotnet run --project .\windows\RocketViewer.Checks -c Release
```

Prüfe Änderungen an der Übertragung zusätzlich im [lokalen Testlauf](../README.md#lokaler-testlauf). Unterbrich die Verbindung, stelle sie wieder her und kontrolliere, ob der Puffer abnimmt und jedes Match pro Spieler nur einmal erscheint. Für Änderungen an der Zuordnung teste ein gemeinsames Teamspiel, ein Duell und zwei unabhängige Matches. Verwende für Fehlerberichte anonymisierte Beispieldaten ohne Tokens, Kontokennungen und private Pfade.
