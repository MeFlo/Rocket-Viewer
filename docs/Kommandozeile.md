# Kommandozeilen-Client für Windows

Für die Diagnose und automatisierte Tests kannst du anstelle der [Windows-App](../windows/README.md) den Node.js-Client verwenden. Du brauchst Node.js ab Version 24 und für den Upload einen [eingerichteten Server](Server.md). Führe die Befehle im Stammverzeichnis aus. Starte pro Spiel nur einen Client. Die beiden Clients haben eigene Upload-Puffer.

## Client starten und simulieren

1. `client.example.json` nach `client.json` kopieren. `player` auf `spieler1` oder `spieler2` setzen und den entsprechenden Server-Token eintragen. Für einen entfernten Server die konfigurierte HTTPS-Adresse in `server` eintragen.
2. `npm run simulate` ausführen und [die lokale Diagnose](http://127.0.0.1:4172) öffnen. Über **Serverausfall simulieren** die Übertragung unterbrechen und wieder verbinden. Beide Clients können gleichzeitig simulieren. Auf einem Computer brauchen sie verschiedene Diagnose-Ports und jeweils eine eigene Konfigurationsdatei.
3. Für eine andere Konfigurationsdatei `npm run simulate -- --config=client.zwei.local.json` verwenden. Die Repository-Vorlage `client.example.json` enthält keine Zugangsdaten. Weitere private Konfigurationen außerhalb des Repositories ablegen oder über das ignorierte Namensmuster `client.*.local.json` speichern.

Simulation und reale Aufzeichnung werden lokal und serverseitig getrennt gespeichert. Der Client braucht für Erfassung und Simulation keine zusätzlichen npm-Abhängigkeiten.

## Die Stats API unter Windows einrichten

1. Rocket League schließen und `npm run configure-game` ausführen. Die Einrichtung sucht über Steam und Epic nach dem Installationsordner. Bei Bedarf `npm run configure-game -- "--path=D:\\Spiele\\RocketLeague"` verwenden. Das Hilfsprogramm sichert die vorhandene INI, setzt 120 Zustandsmeldungen pro Sekunde und aktiviert den lokalen WebSocket. Bei einem abweichenden WebSocket-Port `--port=...` angeben und `gamePort` in der Client-Konfiguration anpassen.
2. Rocket League erneut starten und mit `npm run probe-game -- "--name=Mein Anzeigename"` in einem Match die eigene `PrimaryId` und die Playlist-ID prüfen. Der Prüfmodus gibt nur das eindeutig ausgewählte eigene Konto und technische Matchmerkmale aus. Die eigene ID in `accounts.spieler1` bzw. `accounts.spieler2` übernehmen. Den zweiten Slot bei Bedarf mit der explizit geteilten ID ergänzen.
3. Eine Playlist in `verifiedPlaylists` erst freigeben, nachdem ihre ID und Abgrenzung gegen private Matches, Beobachter und Replay-Wiedergabe in eigenen Spielen überprüft sind. Das Objekt ordnet die bestätigte numerische ID einer Kategorie aus `ranked`, `casual` oder `turnier` zu. Die Vorlage enthält eine leere Liste.
4. `npm run client` ausführen. Der Client überwacht den Rocket-League-Prozess, arbeitet bei geschlossenem Diagnosefenster weiter und öffnet selbst kein Browserfenster.

Verwendet wird der lokale WebSocket aus der [offiziellen Stats-API-Dokumentation](https://www.rocketleague.com/developer/stats-api?lang=en).
