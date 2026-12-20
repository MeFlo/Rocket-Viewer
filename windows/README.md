# Rocket Viewer für Windows

Rocket Viewer ist eine C#-Desktop-App mit WPF und .NET 10. Das Fenster lässt sich über den Windows-Infobereich wieder öffnen. Der Client verwendet das vorhandene Rocket-Viewer-Protokoll des Raspberry Pi.

## Start

1. `artifacts/RocketViewer.exe` ausführen. Die Einzeldatei enthält die Windows-x64-Laufzeit.
2. Unter **Einstellungen** die bisherige `client.json` importieren oder Spielerslot, HTTPS-Adresse und persönlichen Token eingeben. Auf diesem PC verwendet Spieler 1 typischerweise `https://rocket.flogoe.de`. Spieler 2 kann den eingerichteten Zugang `https://flogoe.de:8443` verwenden.
3. Die bisherige Kommandozeilen-Enfassung beenden, bevor die native App im selben Spiel verwendet wird.
4. Falls die Stats API noch nicht eingerichtet wurde, Rocket League schließen und **Stats API einrichten** verwenden. Bei Bedarf den Ordner mit `TAGame` auswählen. Die vorhandene Konfigurationsdatei wird vor einer Änderung gesichert.
5. Für **Eigenes Konto auslesen** Rocket League öffnen, in ein Match gehen und den eigenen Anzeigenamen eingeben. Ein erfolgreich erkanntes Konto steht anschließend im Eingabefeld für die PrimaryId. Die Konfiguration mit **Speichern und starten** übernehmen.

Für einen ersten Verbindungscheck **Diagnose → Simulation starten** wählen. Über **Serverausfall simulieren** lässt sich der lokale Upload-Puffer prüfen. Simulationsdaten werden auf dem Server getrennt gespeichert. Fenster schließen blendet die App in den Infobereich aus. **Beenden** im Infobereich beendet auch die Erfassung.

Die Windows-Einstellungen und ausstehenden Windows-Uploads liegen unter `%LOCALAPPDATA%\RocketViewer\Windows`. Wenn der bisherige Client noch ausstehende Uploads hat, diesen Puffer zuerst beim bisherigen Client übertragen lassen.

## Build und Prüfungen

```powershell
dotnet build .\RocketViewer.Desktop\RocketViewer.Desktop.csproj -c Release
dotnet run --project .\RocketViewer.Checks\Checks.csproj -c Release
dotnet publish .\RocketViewer.Desktop\RocketViewer.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o .\artifacts
```

Der native Integrationstest verwendet einen lokalen HTTP-Testserver und einen separaten temporären Upload-Puffer. Er prüft Datenbereinigung, öffentliche und private Playlist-Regeln, Zuschauersignale, Replay-Sperre, Gzip-Übertragung und die Wiederholung dauerhaft gepufferter Pakete.

Bei aufeinanderfolgenden öffentlichen Standardmatches zeigt die Live-Ansicht ab Spiel zwei die Serie gegen dieselbe vollständige Gegnergruppe. Die Konto-IDs für diesen Vergleich bleiben im Arbeitsspeicher der laufenden Erfassung.

## Stand der Funktionen

- Native Übersicht, Live-Ansicht beider Spieler, Matchhistorie mit Kategorie- und Abschlussfilter, interaktive Statistik mit Zeit- und Kategoriefiltern, Spielervergleich, Tagesverlauf, Zoom, Verschieben und Tooltips, Einstellungen, Einrichtung der Stats API, Kontoprüfung und Diagnose.
- Spielprozessüberwachung, persistente getrennte Puffer für reale und simulierte Daten, HTTPS-Upload mit Speicherbestätigung und automatische Wiederholung.
- Infobereich, optionaler Autostart, Hell-/Dunkelmodus, Vollbild, automatische Navigation während des Spiels und animierter Torhinweis für das eigene laufende Match. Der Hinweis zeigt verfügbare Tordaten für fünf Sekunden.
- Bei derselben Match-ID zeigt die Live-Ansicht Blau, Orange und die Spieluhr einmal zentral. Darunter stehen die individuellen Werte beider Spieler. Bei unterschiedlichen Matches bleiben die Spielstände getrennt.
- Im unteren Live-Bereich stehen Tore, Schüsse, Paraden, Vorlagen und Demolierungen. Wenn dich ein Gegner demoliert und die Stats API seinen Anzeigenamen liefert, erscheint dieser nur lokal in der Live-Leiste. Fremde Namen werden weder gespeichert noch an den Pi übertragen. Neue Serverstände liefern die anonymisierten Ereignisse aus dem separaten Match des anderen Spielers. Eigene Schuss- und Paraden-Zähler ergänzen fehlende Einzelereignisse.

## Analyse und Layouts

Zuerst den Server mit den bisherigen Compose-Dateien und der neuen Version des Ordners src neu bauen. Beide Windows-Clients danach aktualisieren. Die bisherige Konfiguration und ausstehende Uploads bleiben erhalten.

- Unter **Analyse** erscheinen zunächst 50 Matches. **Ältere laden** ergänzt eine Seite. **Gesamte Historie** lädt alle Seiten in den Arbeitsspeicher. Filter, Rekorde und Diagramme beziehen sich auf die geladene Auswahl. Bei langen Sessions auch ältere Seiten laden.
- Ein Doppelklick zeigt den Ereignisverlauf. Mit Strg mehrere Zeilen auswählen. **Zeitraum merken** hält die aktuelle Zusammenfassung für den Vergleich mit einer zweiten Auswahl fest. Im Diagramm mit dem Regler zoomen und per Maus verschieben.
- Eigene und gemeinsame Sessions lassen sich getrennt auswählen. Gemeinsame Zeit ist die Überschneidung beobachteter Zeitintervalle bei gleicher Teamzugehörigkeit. Ein Duell zählt separat. Die Zeit basiert auf den Uhren der PCs. Zeitabstände über zwei Sekunden zählen als mögliche Lücken. Die aktive Zeit beginnt mit erkannten Rundenstarts oder Fortsetzungen. Ein Strich bedeutet fehlende Messwerte.
- **Sperren** abwählen, um Widgets per Maus umzusortieren. Die Pfeile ändern Breite und Höhe. Das Raster füllt freie Plätze automatisch. Profile werden pro Ansicht lokal gespeichert. Die letzte Wahl gilt automatisch für die jeweilige Spielsituation. **Standard** ist zunächst für mehrere Situationen gemeinsam aktiv. Für abweichende Einstellungen zuerst eine Kopie anlegen.
- Training und freies Spiel nur nach bestätigter Playlist-ID mit der Kategorie training oder freeplay freigeben. Unbekannte Playlists bleiben gesperrt. Bot-Erkennung setzt ein ausdrückliches bBot-Signal voraus. Für die Heatmap der Kontaktpositionen wird pro Match eine Quelle verwendet. Die Torkarte ist schematisch.
- Die Windows-Benachrichtigungen basieren auf dem letzten geladenen Serverstand. Bei ausstehenden Uploads können Rekorde und Serien veraltet sein.

## Noch praktisch prüfen

Mit beiden Rechnern ein Teamspiel, ein Duell und parallele Matches aufzeichnen. Danach eine Verbindung unterbrechen und wiederherstellen, einen Client neu starten und das Spiel schließen. Matchanzahl, verfügbare Zeitbereiche, unbekannte Ergebnisse, Teamzeit, Puffer und Datenbanklast auf dem Pi prüfen. Die bisherige Feldfreigabe bleibt aktiv. Unbekannte API-Felder werden aus Datenschutzgründen weiterhin verworfen.
