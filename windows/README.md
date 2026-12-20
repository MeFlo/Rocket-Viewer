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
- Für den vollständigen Statistikzeitraum und fremde Live-Ereignisse den Pi-Server mit dem aktuellen `src` neu bauen. Bis dahin zeigt die App Statistikdaten aus den zuletzt verfügbaren 30 Matches an. Ereignisse aus älteren Uploads werden nicht automatisch nachträglich indiziert.
- Offene Punkte aus der [Projektspezifikation](https://github.com/MeFlo/Doku/blob/main/Projekte/Rocket-League-Statistik/README.md) sind insbesondere frei platzierbare Widgets und Layoutprofile, vollständige Session- und Langzeitauswertungen, erweiterte Diagramme und Heatmaps, Admin-Oberfläche und Replay-Import. Ein zusätzlicher Praxistest der nativen Windows-Erfassung mit beiden Rechnern steht aus.
