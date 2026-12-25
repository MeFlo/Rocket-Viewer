# Windows-Updates über den eigenen Server

## Installation

1. Das Serverpaket im bisherigen Compose-Verzeichnis entpacken. Die bestehenden Compose-Dateien, die .env und die Datenbank bleiben erhalten.
2. Im selben Verzeichnis den bisherigen Startbefehl mit **allen verwendeten Compose-Dateien** und `up -d --build --no-deps server` wiederholen. Bei Traefik ohne weitere Router lautet er `docker compose -f compose.yaml -f compose.traefik.yaml up -d --build --no-deps server`. Für den Adminzugang und den zweiten Spielerzugang die bisher verwendeten [Zusatzdateien](Server.md) vor `up` ergänzen. Fehlen diese Dateien beim Neuerstellen des Containers, können die betroffenen Routen HTTP 404 liefern.
3. Auf beiden PCs Rocket Viewer über das Tray beenden und die bisherige EXE einmalig durch `updates/RocketViewer.exe` ersetzen. Einen beschreibbaren Ordner verwenden.

Die App fragt beim Start mit dem gespeicherten Spielertoken die Versionsdaten ab. Unter **Einstellungen → Nach Updates suchen** ist die Prüfung auch manuell möglich. Bei einer neueren Version erscheint ein Hinweis. Der Download beginnt per Klick. Die App prüft die Signatur der Versionsdaten und den SHA-256-Wert der EXE. Nach Bestätigung außerhalb eines Matches beendet sie sich und startet die aktualisierte EXE. Dafür benötigt sie Windows PowerShell. Die vorige Version liegt anschließend neben der EXE mit der Endung .bak. Zur manuellen Wiederherstellung die App vollständig beenden und die Sicherung unter dem ursprünglichen Dateinamen zurückkopieren.

Wenn die vor dem Update laufende App mindestens Version 1.1.2 hat, übergibt sie Fensterposition, Größe und Fensterzustand an den Neustart. Ein im Infobereich verborgenes Fenster bleibt verborgen und erhält seine Position beim nächsten Öffnen. Ein normaler Start ohne Update behält das bisherige Verhalten.

### Einmalige Umstellung bestehender Server

Die aktuelle Compose-Datei bindet den Ordner `./updates` unter `/app/updates` schreibgeschützt ein. Für ältere Installationen mit der bisherigen Standardkonfiguration im Projektverzeichnis einmal `sh scripts/mount-updates.sh` ausführen. Das Skript sichert geänderte Konfigurationsdateien. Bei eigenen Volumes den Eintrag `- ./updates:/app/updates:ro` unter `services.server.volumes` ergänzen. Stelle vorher sicher, dass die beiden Update-Dateien auf dem Host vorhanden sind, denn der Ordner verdeckt die bisher im Image enthaltenen Dateien.

Den Server einmal mit allen bisher verwendeten Routern neu erstellen. Beispiel für beide Spielerzugänge über Traefik

```sh
docker compose -f compose.yaml -f compose.traefik.yaml -f compose.traefik.port.yaml up -d --no-build --no-deps server
```

Prüfe anschließend an beiden Serveradressen jeweils `/health`. Der separate Admin-Router ist für die Spielerzugänge nicht erforderlich.

## Pflichtupdates

Für ein einzelnes Update wähle unter **Windows-App** den Knopf **Nur Version … installieren**. Er ersetzt auch eine bestehende dauerhafte Pflicht. Beide PCs installieren die angezeigte Version beim nächsten Abruf, sofern sie älter sind. Wer bereits aktuell ist, installiert sie kein zweites Mal. Sobald eine andere Version veröffentlicht wird, ist sie freiwillig. Ein PC, der erst dann wieder online kommt, erhält keine Pflicht für diese neue Version.

Im Adminbereich unter **Windows-App → Pflichtupdates aktivieren** lässt sich die automatische Installation für beide Spieler einschalten. Die Einstellung ist standardmäßig aus und bleibt in der Datenbank gespeichert. Sie gilt für die aktuelle und alle künftigen neueren Versionen, bis sie deaktiviert wird. Die Version 1.1.0 muss noch einmal über den bisherigen Updateknopf aktualisiert werden.

Ab 1.1.1 prüft die App beim Start und jede Minute den Server. Bei aktiviertem Pflichtupdate lädt sie eine neuere signierte Version ohne Rückfrage und startet sich nach dem Match neu. Vor der Installation prüft sie erneut die Servervorgabe. Bei Downloadfehlern versucht sie es nach fünf Minuten wieder. Offline bleibt die Aufnahme verfügbar. Die Einstellung sperrt ältere Clients nicht von der API aus.

## Neue Version veröffentlichen

Auf dem Entwicklungsrechner die dreiteilige Version im Projekt windows/RocketViewer.Desktop/RocketViewer.Desktop.csproj erhöhen. Mit Node.js und dem .NET 10 SDK im Projektverzeichnis ausführen

```sh
node scripts/release.mjs
```

Im bestehenden Ordner `updates/` zuerst `RocketViewer.exe` und zuletzt `manifest.json` ersetzen. Am besten beide Dateien zunächst unter temporären Namen hochladen und danach einzeln umbenennen. Den eingebundenen Ordner selbst beibehalten. Die Dateien müssen für den Containerbenutzer lesbar sein. Der Server liest sie bei jeder Anfrage neu. Für reine App-Updates entfallen Build und Neustart. Im Adminbereich die angezeigte Version prüfen und bei Bedarf die einmalige Installation auswählen.

**Schlüssel sichern.** Die Datei `.release-keys/windows.pem` privat und getrennt vom Server sichern. Sie gehört weder ins Repository noch ins Updatepaket. Nur bei der Ersteinrichtung einer eigenen Verteilung einmal `node scripts/release.mjs --init` verwenden. Bei Schlüsselverlust oder Schlüsselwechsel müssen beide PCs erneut manuell mit dem neuen Build ausgestattet werden. Ein normaler Build ohne eingebetteten öffentlichen Schlüssel kann keine Updates installieren.
