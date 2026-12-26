# Rocket Viewer für Windows
Anleitung für [Windows-Updates über den eigenen Server](../docs/Windows-Updates.md).

Im selben Team zählt für die Live-Siegchance jedes gemeinsame Spiel einmal. Bei direkten Duellen zählen frühere Begegnungen gegeneinander. Die beiden Chancen ergeben dann zusammen 100 %. Ohne passende Historie gilt allein das Modell aus Spielstand und Restzeit. Die Vergleiche für Punkte, Schüsse und Paraden bleiben persönlich.


Rocket Viewer ist eine C#-Desktop-App mit WPF und .NET 10. Das Fenster lässt sich über den Windows-Infobereich wieder öffnen. Für gemeinsame Statistiken brauchst du einen [Rocket-Viewer-Server](../docs/Server.md) und einen Spielertoken.

## Start

1. Bei einem frischen Git-Checkout zuerst die App [bauen und veröffentlichen](#build-und-prüfungen). Anschließend `artifacts/RocketViewer.exe` aus dem Ordner `windows` ausführen. Die Einzeldatei enthält die Windows-x64-Laufzeit.
2. Unter **Einstellungen** die bisherige `client.json` importieren oder Spielerslot, HTTPS-Adresse und persönlichen Token eingeben. Für einen entfernten Server die eigene HTTPS-Adresse eintragen. Auf demselben PC gilt die Voreinstellung `http://127.0.0.1:8080`.
3. Die bisherige Kommandozeilen-Erfassung beenden, bevor die native App im selben Spiel verwendet wird.
4. Falls die Stats API noch nicht eingerichtet wurde, Rocket League schließen und **Stats API einrichten** verwenden. Bei Bedarf den Ordner mit `TAGame` auswählen. Die vorhandene Konfigurationsdatei wird vor einer Änderung gesichert.
5. Für **Eigenes Konto auslesen** Rocket League öffnen, in ein Match gehen und den eigenen Anzeigenamen eingeben. Ein erfolgreich erkanntes Konto steht anschließend im Eingabefeld für die PrimaryId. Die Konfiguration mit **Speichern** übernehmen.

Für einen ersten Verbindungscheck **Diagnose → Simulation starten** wählen. Über **Serverausfall simulieren** lässt sich der lokale Upload-Puffer prüfen. Simulationsdaten werden auf dem Server getrennt gespeichert. Fenster schließen blendet die App in den Infobereich aus. **Beenden** im Infobereich beendet auch die Erfassung.

Die Windows-Einstellungen und ausstehenden Windows-Uploads liegen unter `%LOCALAPPDATA%\RocketViewer\Windows`. Der Upload-Puffer ist nach Spielerslot, Simulation oder Echtbetrieb, Serveradresse und eigener PrimaryId getrennt. Beim Wechsel des Servers oder Kontos bleiben offene Pakete lokal, bis wieder dieselbe Kombination aktiv ist. Du kannst den Spielertoken für dasselbe Konto erneuern.

**Vor einem Update** solltest du ausstehende Uploads mit dem bisherigen Client und den ursprünglichen Einstellungen abschließen. Ältere `.batch`-Dateien direkt unter `spieler1\real`, `spieler2\real` oder dem jeweiligen `simulation`-Ordner enthalten keine eindeutige Server- und Kontozuordnung. Die App lässt sie deshalb unverändert liegen und weist unter **Diagnose** für den jeweiligen Spielerslot und Modus darauf hin. Sie zählen nicht zu den ausstehenden Uploads des aktuellen Kontos.

Bei HTTP 400, 413 oder 422 behält der Client das abgelehnte Paket als `.batch.<HTTP-Code>.rejected` im selben Ordner und überträgt die weiteren Pakete. **Diagnose** zeigt Anzahl und Speicherort. Bei vorübergehenden Verbindungsfehlern versucht der Client den Upload automatisch erneut.

## Spotify

Über die drei Tasten rechts neben dem Titel kannst du zum vorherigen oder nächsten Titel wechseln und die Wiedergabe pausieren oder fortsetzen. Funktionen, die Spotify aktuell nicht freigibt, sind deaktiviert.

Beim ersten Countdown eines echten Matches setzt Rocket Viewer eine pausierte Wiedergabe in der geöffneten Spotify-App fort. Unter **Einstellungen → Pausierte Spotify-Wiedergabe beim ersten Anstoß fortsetzen** kannst du das abschalten. Die Option ist standardmäßig aktiv. Nach Toren, bei einer manuellen Pause während des Matches und in der Simulation bleibt die Wiedergabe unverändert.

Wenn Spotify eine Windows-Mediensitzung bereitstellt, zeigt Rocket Viewer oben rechts Titel, Interpret und Pausenstatus. Cover, Fortschritt und Restzeit erscheinen, soweit Spotify die Daten an Windows liefert. Die Anzeige aktualisiert sich jede Sekunde. Der Lautstärkeregler steuert den Spotify-Kanal im Windows-Mixer und ist ohne lokalen Audiokanal deaktiviert. Es ist keine zusätzliche Anmeldung erforderlich. Die App richtet sich an Windows 10 ab Version 2004 und Windows 11.

**Einstellungen → Aktuellen Spotify-Titel und Interpret mit dem anderen Spieler teilen** ist standardmäßig ausgeschaltet. Wer seinen Titel teilen möchte, aktiviert die Option auf seinem PC und wählt **Speichern**. Die andere Person sieht den Titel unterhalb der eigenen Spotify-Anzeige. Das funktioniert auch ohne eigene Freigabe. Die App meldet die laufende Wiedergabe alle fünf Sekunden an den aktualisierten Server, auch im Infobereich. Pausieren entfernt den Titel bei der nächsten Meldung. Bei einem Verbindungsabbruch oder nach dem Abschalten läuft die Freigabe spätestens 15 Sekunden nach der letzten Meldung ab. Der Server hält nur den aktuellen Titel und Interpreten im Arbeitsspeicher. In der Simulation werden keine Titel geteilt.

## Live-Prognosen und Arenen

- **Live** zeigt die geschätzte Siegchance ab dem ersten Match mit bekanntem Team, Spielstand und Spieluhr. Das Modell nimmt gleich starke Teams an. Bei Gleichstand startet es mit 50 %. Je weniger Zeit bleibt, desto stärker wirkt die Tordifferenz. Der Modellwert zählt wie zehn Spiele. Jeder vergleichbare frühere Sieg erhöht den Zähler um eins, jede Vergleichspartie den Nenner um eins. Für die persönliche Historie zählen dieselbe Playlist und die Tordifferenz bei gleicher Restzeit. Führungen ab drei Toren und Rückstände ab drei Toren werden jeweils zusammengefasst. Verlängerungen zählen separat. Die Simulation verwendet nur das Modell. Die Anzeige ist eine Orientierung, die Modellparameter sind nicht empirisch kalibriert.
- Nach 30 Sekunden vergleicht die App Punkte, Schüsse und Paraden mit dem zeitanteiligen Durchschnitt aus mindestens fünf regulär ausgespielten Partien. Zur Halbzeit zählt die Hälfte des durchschnittlichen Endwerts. Bei Toren zeigt die Animation die gemeldete Geschwindigkeit und bei zugeordnetem Ballkontakt zusätzlich Entfernung und Winkel.
- Nach drei lokal beobachteten Niederlagen in Folge empfiehlt die App einmal pro Serie eine Pause. Das funktioniert auch offline. Ein Sieg, ein Abbruch, eine neue Sitzung oder mehr als 30 Minuten Abstand unterbrechen die Serie.
- **Statistik → Arenen** vergleicht die Siegquoten je Spieler aus der geladenen Historie, inklusive zugeordneter Replays. Lieblings- und Angstarenen erscheinen ab zwei Arenen mit je fünf entschiedenen Matches und unterschiedlichen Siegquoten. Varianten zählen separat.

## Gemeinsame Matches bei Verbindungsabbrüchen

Laden beide PCs dieselbe Partie hoch, kann der Server das bestätigte Ergebnis und den Endstand aus der zweiten Aufnahme ergänzen. Das funktioniert auch nach einem verzögerten Upload.

Falls nur ein PC aufzeichnet, tragt auf beiden PCs unter **Einstellungen** jeweils die freiwillig geteilte **PrimaryId des anderen Spielers** ein und wählt **Speichern**. Die IDs bleiben lokal. Erkennt der aufzeichnende PC beide Konten, kann der Server bei bestätigtem Sieger beide Spieler auswerten. Ein späterer eigener Upload ersetzt die ergänzte Zeile. Die persönliche Spielzeit wird aus der eigenen Aufnahme berechnet.

Bei einem Abbruch ohne bestätigten Sieger bleibt ein Fragezeichen. Der Tooltip zeigt den zuletzt erfassten Spielstand.

## Replays

Beim Start und alle 20 Sekunden liest die App gespeicherte `.replay`-Dateien unter `Dokumente\My Games\Rocket League\TAGame\Demos`. Über **Replays → Replays importieren** lassen sich auch mehrere Dateien aus anderen Ordnern auswählen. Die App speichert selbst keine laufenden Matches als Replay.

Die Datei `%LOCALAPPDATA%\RocketViewer\Windows\replays.json` enthält die lokalen Dateipfade, Spielinformationen, Spielernamen, Statistiken und Torfolgen aus den Replay-Headern. Wiederholte Importe desselben Pfads aktualisieren den Eintrag. Die Originaldatei muss für die Wiedergabe am gespeicherten Ort bleiben.

Die Windows-App synchronisiert bestehende und neue Replay-Daten automatisch mit dem konfigurierten Server. Im Tab **Replays** steht der Synchronisierungsstand. Fehlgeschlagene Übertragungen werden erneut versucht. Im Simulationsmodus startet keine Synchronisierung. Die App überträgt Match-ID bzw. Replay-ID, Datum, Karte, Spielstand, Replay-Dauer, Torfolge und Spielerwerte mit Teamnummer und optionalem Spielerslot. Namen, Kontokennungen, lokale Pfade und Originaldateien bleiben auf diesem PC.

Die Zuordnung erfolgt lokal über die eingestellten Spielernamen. Frühere Namen im Tab **Replays** pro Spieler mit Semikolon getrennt eintragen und **Namen speichern** wählen. Die App aktualisiert die Zuordnung auf dem Server. Nur eindeutige Treffer zählen zur persönlichen Statistik. Ohne gemeinsame Match-ID kann die App Überschneidungen mit Live-Aufnahmen nicht sicher erkennen.

Unter **Analyse & Historie → Gesamte Historie → Mit Replay** sind auch Spiele ohne Zuordnung sichtbar. Für einzelne Partien eine Tabellenzeile auswählen, für Vergleiche mehrere Zeilen mit Strg markieren. **Offensive und Defensive** zeigt Spielerwerte, Teamabschlüsse, Gegentore und Paraden. Zeitangaben für Tore sind Positionen im Replay. Spielfeldpositionen, Ballbesitz, Berührungen und Demolierungen werden aus dem Replay-Header nicht ermittelt. Für ältere Spiele in den Trends **Gesamter Zeitraum** und **Alle Kategorien** wählen.

Rocket League mit eingerichteter Stats API starten, im Tab **Replays** einen Eintrag auswählen und **In Rocket League abspielen** anklicken. Die App sendet `LoadReplay` mit dem Dateipfad an den konfigurierten lokalen WebPort.

## Coaching, Spielstil und Kalender

**Coaching** vergleicht 5, 10, 20 oder 50 abgeschlossene Spiele mit den vorherigen Spielen derselben Auswahl. Das erste Trainingsziel richtet sich nach dem Anteil verfehlter Versuche. Über **Beispiel ansehen** oder die Ergebnisleiste öffnet sich die jeweilige Partie. **Ziel starten** verfolgt die nächsten fünf auswertbaren Spiele im gewählten Filter. Ein Ziel pro Spielerslot wird lokal gespeichert, getrennt für echte Spiele und Simulation.

Die **Übersicht** zeigt die letzten zwölf Monate oder ein Kalenderjahr in Ortszeit. Bei beiden Spielern zählt eine gemeinsame Match-ID einmal. Unter **Spielstil & Duo** stehen Radar, Rekorde, Comebacks und der Teamvergleich. Für Comebacks müssen Torfolge und Endstand übereinstimmen. Für Endstände aus Live-Aufnahmen den Server mit der aktualisierten Datei `src/analysis.mjs` neu bauen.

**Analyse & Historie → Schussorte der Tore** zeigt Entfernung und Winkel in der Spielfeldebene bis zur Tormitte. Die Geschwindigkeitsansicht nutzt die gemessene Torgeschwindigkeit. Im Tab **Replays** startet ein Klick auf eine Torzeile die Wiedergabe in Rocket League fünf Sekunden vor dem Treffer, sofern Bildrate und Torframe vorliegen.

**Replays → 2D-Analyse öffnen** liest die Bewegungsdaten der lokalen Originaldatei mit RocketLeagueReplayParser. Spielertausch, Zeitleiste und Sprünge zu Toren, Schüssen und möglichen Doppelcommits funktionieren ohne laufendes Spiel. Die Positionskarte ist auf Angriffe nach rechts ausgerichtet. Die Taktikwerte sind Näherungen für Standardfelder. Die verwendeten Kriterien stehen unter der Karte. Bewegungsdaten werden lokal berechnet. Dateien über 64 MiB oder mit mehr als 120.000 Frames werden von der 2D-Analyse übersprungen.

### Was lief in dieser Partie schlechter als sonst?

Der Rückblick unter **2D-Analyse** wertet die ganze Partie für den ausgewählten Spieler und dessen Team aus. Er vergleicht zum Beispiel die eigene Schussquote und die Gegentore des Teams mit bis zu zehn früheren lokalen Replays derselben Teamgröße. Dabei zählt das Team des ausgewählten Spielers auch nach einem Farbwechsel. Die Mitspieler können wechseln. Bei weniger als drei passenden Vergleichsspielen beschreibt die App nur das aktuelle Spiel.

Bewegungswerte wie Zeit mit wenig Boost werden ergänzt, sobald genügend auswertbare Daten vorliegen. Bei einer verspielten Führung oder einer Gegentorserie kannst du zur Szene springen. Die Wiedergabe beginnt bis zu fünf Sekunden vor dem Tor. Nutze die Szene, um die Ursache selbst zu prüfen. Ein möglicher Doppelcommit allein belegt keinen Fehler.

## Zusätzliche Auswertungen aus Live-Ereignissen

Für die Spieluhr und die Trennung von Live-Werten und Replay-Werten bei kombinierten Aufnahmen muss der Server mit dem aktuellen `src/analysis.mjs` neu gebaut werden. Beim Start aktualisiert der Server seinen Analyseindex im Hintergrund aus den vorhandenen Paketen. Nach Abschluss **Aktualisieren** wählen. Bestehende Aufnahmen bleiben erhalten.

* **Coaching** vergleicht die heutige Form in Ortszeit mit den vorherigen Spielen. Der Tilt-Check vergleicht Siegquoten nach mindestens zwei Niederlagen in derselben Sitzung mit den übrigen entschiedenen Matches. Mehr als 30 Minuten Abstand unterbrechen die Serie. Erst ab fünf Spielen nach Serien und zehn Vergleichsspielen wird ein Rückgang ab 15 Prozentpunkten hervorgehoben. Die Hinweise beschreiben Muster in Ergebnissen. Emotionen und konkrete Spielfehler lassen sich damit nicht feststellen.
* **Statistik → Spielphasen & Chancen** betrachtet Anstöße, umkämpfte Kontakte, Folgekontakte, Spielfelddrittel, Druckphasen und reguläre Spielminuten. Für frühe und späte Phasen zählt die Spieluhr. Ohne zugehörige Uhrzeit bleibt die Phase unbekannt. Die Chancenanalyse vergleicht Schüsse mit mindestens 20 ähnlichen Situationen aus anderen Spielen derselben Auswahl. Sie schätzt eigene Tore und Teamparaden. Der Vergleich nutzt ausschließlich Live-Ereignisse und verknüpft einen gewerteten Schuss mit dem vorherigen Ballkontakt. Die Stichprobengröße steht neben dem Ergebnis.
* **Spielstil & Duo** zeigt gemeinsame Kontaktorte, mögliche Passwege, Rückwechsel nach Vorstößen und zwei Trainingsziele. Für jeden Spielzug wird nur eine Aufnahme verwendet. Direkte Kontaktfolgen belegen keine Passabsicht. Die normale Spieler-API liefert weder laufende Fahrzeugpositionen noch den Boostverbrauch. Positionsabhängige Analysen bleiben in der lokalen 2D-Replay-Ansicht.

## Build und Prüfungen

Installiere unter Windows das .NET 10 SDK und öffne PowerShell im Ordner `windows`. Der erste Build lädt die NuGet-Pakete. Der letzte Befehl erstellt die eigenständige EXE.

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
- Im unteren Live-Bereich stehen Tore, Schüsse, Paraden, Vorlagen und Demolierungen. Anzeigenamen aus Rocket League werden mit Matchdaten auf dem Pi gespeichert und in der Live-Leiste angezeigt, auch für Ereignisse des anderen Clients. Konto-IDs bleiben lokal. Eigene Schuss- und Paraden-Zähler ergänzen fehlende Einzelereignisse.

## Analyse und Live-Ansicht

Zuerst den Server mit den bisherigen Compose-Dateien und der neuen Version des Ordners src neu bauen. Beide Windows-Clients danach aktualisieren. Die bisherige Konfiguration und ausstehende Uploads bleiben erhalten.

- Unter **Analyse** erscheinen zunächst 50 Matches. **Ältere laden** ergänzt eine Seite. **Gesamte Historie** lädt alle Seiten in den Arbeitsspeicher. Filter, Rekorde und Diagramme beziehen sich auf die geladene Auswahl. Bei langen Sessions auch ältere Seiten laden.
- Ein Doppelklick zeigt den Ereignisverlauf. Mit Strg mehrere Zeilen auswählen. **Zeitraum merken** hält die aktuelle Zusammenfassung für den Vergleich mit einer zweiten Auswahl fest. Im Diagramm mit dem Regler zoomen und per Maus verschieben.
- Eigene und gemeinsame Sessions lassen sich getrennt auswählen. Gemeinsame Zeit ist die Überschneidung beobachteter Zeitintervalle bei gleicher Teamzugehörigkeit. Ein Duell zählt separat. Die Zeit basiert auf den Uhren der PCs. Zeitabstände über zwei Sekunden zählen als mögliche Lücken. Die aktive Zeit beginnt mit erkannten Rundenstarts oder Fortsetzungen. Ein Strich bedeutet fehlende Messwerte.
- Die Live-Ansicht passt sich an die Fenstergröße an. Die Toranzeige erscheint unter dem Spielstand. Nur die letzten Ereignisse sind scrollbar. Alle Ansichten verwenden feste Anordnungen. Alte Layoutprofile werden ignoriert.
- Training und freies Spiel nur nach bestätigter Playlist-ID mit der Kategorie training oder freeplay freigeben. Unbekannte Playlists bleiben gesperrt. Bot-Erkennung setzt ein ausdrückliches bBot-Signal voraus. Für die Heatmap der Kontaktpositionen wird pro Match eine Quelle verwendet. Die Torkarte ist schematisch.
- Die Windows-Benachrichtigungen basieren auf dem letzten geladenen Serverstand. Bei ausstehenden Uploads können Rekorde und Serien veraltet sein.

## Noch praktisch prüfen

Mit beiden Rechnern ein Teamspiel, ein Duell und parallele Matches aufzeichnen. Danach eine Verbindung unterbrechen und wiederherstellen, einen Client neu starten und das Spiel schließen. Matchanzahl, verfügbare Zeitbereiche, unbekannte Ergebnisse, Teamzeit, Puffer und Datenbanklast auf dem Pi prüfen. Die bisherige Feldfreigabe bleibt aktiv. Unbekannte API-Felder werden aus Datenschutzgründen weiterhin verworfen.

## Divoom Pixoo 16×16

Kopple den Pixoo über die Windows-Bluetooth-Einstellungen und trenne die Handy-App. Aktiviere in Rocket Viewer unter **Einstellungen** den Schalter **Divoom Pixoo 16×16**. Bei mehreren Geräten trägst du den genauen Bluetooth-Namen ein. Wähle **Speichern** und anschließend **Anzeige testen (3 : 2)**.

Oben steht Blau, unten Orange. Bei einem Tor steigen Funken in der Teamfarbe auf. Am Ende erscheint kurz ein Pokal mit Konfetti, danach zeigt die Trennlinie die Siegerfarbe. Die Testanzeige spielt beide Animationen ab und kehrt nach etwa drei Sekunden zum letzten lokalen Spielstand zurück, sofern einer vorliegt. Zum Trennen den Schalter ausschalten und speichern. Der Pixoo kann das letzte Bild weiter anzeigen.

### Status und Turniere

Der Serverstatus ist beim Verbindungsaufbau orange, bei bestehender Verbindung grün und bei Fehlern rot. **Speichern** übernimmt Anzeigeoptionen ohne Neustart der Erfassung. Ein Wechsel von Server, Zugangsdaten, Spielerslot, Konten, Stats-API-Port oder Playlist-Zuordnung startet die Erfassung neu.

Die Kopfzeile zeigt den nächsten EU-Termin von [RL Garage](https://rocket-league.com/tournaments) in der Ortszeit des PCs. Der Countdown wechselt 15 Minuten vor Beginn von Blau auf Orange und 5 Minuten vorher auf Rot. Bei Abrufproblemen erscheint ein gespeicherter zukünftiger Termin mit Kennzeichnung. Ohne passenden Termin bleibt der Countdown leer.
