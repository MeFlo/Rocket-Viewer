# Rocket Viewer

Rocket Viewer erfasst die lokale Rocket-League-Stats-API für zwei Spielerkonten. Ein lokaler Windows-Client synchronisiert bereinigte Aufzeichnungen mit einem gemeinsamen PostgreSQL-Server. Die deutsche Diagnoseansicht zeigt die Verbindung, den Upload-Puffer und den aktuellen Stand beider Spieler. Die Entwicklung folgt der [Projektspezifikation in MeFlo/Doku](https://github.com/MeFlo/Doku/blob/main/Projekte/Rocket-League-Statistik/README.md).

## Voraussetzungen

- Windows mit Node.js 24 LTS oder neuer für den Client.
- Docker mit Compose für den Server. Die Konfiguration ist für einen Raspberry Pi mit 64-Bit-System vorgesehen. Für den Zugriff außerhalb des Servers dient der bestehende Traefik-Proxy mit HTTPS.
- Eingebauter Simulationsmodus für einen Test ohne gestartetes Spiel.

## Server starten

1. `.env.example` nach `.env` kopieren. Ein Datenbankpasswort und drei unterschiedliche Tokens erzeugen. Das folgende Kommando erzeugt pro Aufruf einen passenden Zufallswert.

   ```powershell
   node -e "console.log(require('node:crypto').randomBytes(32).toString('hex'))"
   ```

2. Für den lokalen Betrieb `docker compose up -d --build` ausführen. Die API ist auf dem Computer des Servers unter `http://127.0.0.1:8080` erreichbar.
3. Für Traefik die vier Traefik-Einstellungen in `.env` an die bestehende Installation anpassen. Dann `docker compose -f compose.yaml -f compose.traefik.yaml up -d --build` ausführen. Der Traefik-Router veröffentlicht die Spieler-API und den Bereitschaftsstatus. Der separat geschützte Status-Endpunkt `/admin/status` ist über die lokale Serverbindung erreichbar.

Die Datenbankmigration läuft beim Start. Spielerdaten liegen im benannten Volume `rocket_data`. Aktualisierungen erfolgen durch einen neuen Checkout und einen erneuten Compose-Start mit `--build`. Bei einem Versionskonflikt bleibt der noch nicht bestätigte Upload im lokalen Puffer.

## Client starten und simulieren

1. `client.example.json` nach `client.json` kopieren. `player` auf `spieler1` oder `spieler2` setzen und den entsprechenden Server-Token eintragen. Für den Pi die konfigurierte HTTPS-Adresse in `server` eintragen.
2. `npm run simulate` ausführen und [die lokale Diagnose](http://127.0.0.1:4172) öffnen. Über **Serverausfall simulieren** die Übertragung unterbrechen und wieder verbinden. Beide Clients können gleichzeitig simulieren. Auf einem Computer brauchen sie verschiedene Diagnose-Ports und jeweils eine eigene Konfigurationsdatei.
3. Für eine andere Konfigurationsdatei `npm run simulate -- --config=client-zwei.json` verwenden. Die Repository-Vorlage `client.example.json` enthält keine Zugangsdaten. Weitere private Konfigurationen außerhalb des Repositories ablegen oder über das ignorierte Namensmuster `client.*.local.json` speichern.

Simulation und reale Aufzeichnung werden lokal und serverseitig getrennt gespeichert. Der Client braucht für Erfassung und Simulation keine zusätzlichen npm-Abhängigkeiten.

## Die Stats API unter Windows einrichten

1. Rocket League schließen und `npm run configure-game` ausführen. Die Einrichtung sucht über Steam und Epic nach dem Installationsordner. Bei Bedarf `npm run configure-game -- "--path=D:\\Spiele\\RocketLeague"` verwenden. Das Hilfsprogramm sichert die vorhandene INI, setzt 120 Zustandsmeldungen pro Sekunde und aktiviert den lokalen WebSocket. Bei einem abweichenden WebSocket-Port `--port=...` angeben und `gamePort` in der Client-Konfiguration anpassen.
2. Rocket League erneut starten und mit `npm run probe-game -- "--name=Mein Anzeigename"` in einem Match die eigene `PrimaryId` und die Playlist-ID prüfen. Der Prüfmodus gibt nur das eindeutig ausgewählte eigene Konto und technische Matchmerkmale aus. Die eigene ID in `accounts.spieler1` bzw. `accounts.spieler2` übernehmen. Den zweiten Slot bei Bedarf mit der explizit geteilten ID ergänzen.
3. Eine Playlist in `verifiedPlaylists` erst freigeben, nachdem ihre ID und Abgrenzung gegen private Matches, Beobachter und Replay-Wiedergabe in eigenen Spielen überprüft sind. Das Objekt ordnet die bestätigte numerische ID einer Kategorie aus `ranked`, `casual` oder `turnier` zu. Die Vorlage enthält eine leere Liste.
4. `npm run client` ausführen. Der Client überwacht den Rocket-League-Prozess, arbeitet bei geschlossenem Diagnosefenster weiter und öffnet selbst kein Browserfenster.

Verwendet wird der lokale WebSocket aus der [offiziellen Stats-API-Dokumentation](https://www.rocketleague.com/developer/stats-api?lang=en). An den Spielsocket werden keine Steuerbefehle gesendet.

## Daten und Grenzen des Entwicklungsstands

- Die Erfassung verlangt eine gültige Match-GUID, eine bestätigte Playlist, das eigene Konto im Teilnehmerfeld und das Fehlen bekannter Zuschauersignale. Daten aus unbekannten Playlists, geladenen Replays sowie Aktivitäten ohne Match-GUID bleiben derzeit außen vor. Training, Freeplay, Bot-Klassifikation und zuverlässige Moduserkennung sind separat zu validieren.
- Vor der dauerhaften Speicherung erfolgt eine feldgenaue Projektion. Direkte Spieleridentifikatoren werden durch Spielerslots und matchlokale Teilnehmernummern ersetzt. Unbekannte Felder bleiben bis zur Prüfung ungespeichert.
- SQLite behält die Uploads unter `%LOCALAPPDATA%\RocketViewer`. Der Server speichert die bereinigten Pakete gzip-komprimiert. Eine wiederholte Übertragung derselben bestätigten Paket-ID erzeugt keine weiteren Aufzeichnungen. Pro Match-GUID können beide Spieler ihre jeweilige Quelle behalten.
- Die Windows-Prozesskennung besteht aus PID und Startzeit. Nach einem Client-Neustart kann dieselbe noch laufende Spielsession fortgesetzt werden. Bekannte Verbindungsunterbrechungen bleiben als Erfassungslücken in den Rohdaten erhalten.
- Die lokale Live-Ansicht wird aus direkt empfangenen Paketen aktualisiert. Der zweite Client sieht den über den Server verteilten Stand mit Aktualitätsanzeige. Ende-zu-Ende-Latenz und Speicherbedarf müssen mit einer realen Raspberry-Pi-Installation und echten Matchdaten gemessen werden.
- Die Server-API stellt versionierte Uploads, aktuelle Zustände, die letzten 30 Match-GUIDs mit ihren Quellen und einen getrennten Admin-Status bereit. Offen sind die native Windows-Oberfläche mit Tray und Autostart, Widgetprofile und Toranimation, vollständige Match- und Sessionauswertungen, Admin-Datenverwaltung sowie Replay-Import und die weiteren Prioritäten der Spezifikation.

## Tests

`npm ci` und `npm test` ausführen. Die Tests verwenden unter anderem die PostgreSQL-Engine PGlite für den HTTP-Integrationstest. Das erlaubt den Test von Migration, Commit und Duplikaterkennung ohne Docker-Installation. Die Compose-Installation auf dem Pi und die Erfassung in realen Matches benötigen einen separaten Vor-Ort-Test.
