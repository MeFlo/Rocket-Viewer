# Rocket-Viewer-Server betreiben

[Zur Projektübersicht](../README.md) · [Windows-App einrichten](../windows/README.md)

Docker Compose startet die Node.js-API und PostgreSQL 17. Alle Befehle gehen vom Stammverzeichnis aus. Für den lokalen Betrieb genügen Docker und das Compose-Plugin. Für den Betrieb auf einem Raspberry Pi ist ein 64-Bit-System vorgesehen.

## Lokal starten

1. Kopiere bei der ersten Einrichtung [.env.example](../.env.example) nach `.env`. Unter PowerShell geht das mit `Copy-Item .env.example .env`, unter Linux mit `cp .env.example .env`. Behalte bei Updates deine bestehende Datei.
2. Erzeuge vier unabhängige Zufallswerte, zum Beispiel mit einem Passwortmanager oder durch vier Aufrufe dieses Befehls mit Node.js.

   ```sh
   node -e "console.log(require('node:crypto').randomBytes(32).toString('hex'))"
   ```

3. Trage die Werte in `.env` ein. Jeder Token muss 32 bis 128 Zeichen lang sein und darf Buchstaben von A bis Z, Kleinbuchstaben, Ziffern, Unterstriche und Bindestriche enthalten. Die drei Tokens müssen verschieden sein.

   | Variable | Verwendung |
   | --- | --- |
   | `RV_DB_PASSWORD` | Passwort für die erste Einrichtung der Datenbank |
   | `RV_TOKEN_PLAYER1` | Client mit dem Slot `spieler1` |
   | `RV_TOKEN_PLAYER2` | Client mit dem Slot `spieler2` |
   | `RV_ADMIN_TOKEN` | Ersteinrichtung und Wiederherstellung des Admin-Zugangs |
   | `RV_LOCAL_PORT` | Lokaler HTTP-Port, standardmäßig `8080` |

4. Starte die Dienste und prüfe den Zustand.

   ```sh
   docker compose up -d --build
   docker compose ps
   docker compose logs --tail 50 server
   ```

5. Öffne auf dem Server [den Bereitschaftsstatus](http://127.0.0.1:8080/health) und [die Verwaltung](http://127.0.0.1:8080/admin). Passe die URLs bei geändertem Port an. Nach der Anmeldung mit `RV_ADMIN_TOKEN` siehst du unter anderem Datenbankgröße, Uploads, Spielerverbindungen sowie Match- und Sitzungszahlen.

Die [Basiskonfiguration](../compose.yaml) bindet den HTTP-Port an `127.0.0.1`. PostgreSQL hat keinen veröffentlichten Host-Port. Gib jedem Spieler nur seinen eigenen Token. Beide Spielerslots können gemeinsame Auswertungen abrufen. Halte `.env`, private Client-Konfigurationen und Datenbanksicherungen aus dem Repository heraus.

## Zugriff von einem zweiten PC

Auf einem anderen PC verweist `127.0.0.1` auf diesen PC selbst. Verwende dort eine HTTPS-Adresse wie `https://rocket.example.org`. Die mitgelieferten Erweiterungen setzen einen laufenden Traefik-Proxy voraus.

Ergänze in `.env` den Namen des vorhandenen Docker-Netzes (`TRAEFIK_NETWORK`), den Zertifikatsresolver (`TRAEFIK_CERT_RESOLVER`), den HTTPS-Einstiegspunkt (`TRAEFIK_HTTPS_ENTRYPOINT`, Standard `websecure`) und den Hostnamen ohne Protokoll (`RV_DOMAIN`). Richte den DNS-Eintrag für diesen Hostnamen auf den Proxy ein.

```sh
docker compose -f compose.yaml -f compose.traefik.yaml up -d --build
```

Der [Spieler-Router](../compose.traefik.yaml) veröffentlicht `/api/` und `/health`. Für weitere Zugänge kannst du vor `up` zusätzliche Dateien mit `-f` ergänzen.

| Zusätzliche Datei | Konfiguration |
| --- | --- |
| [compose.traefik.port.yaml](../compose.traefik.port.yaml) | Zweiter Spielerzugang über `RV_EXTERNAL_DOMAIN` und `TRAEFIK_EXTERNAL_ENTRYPOINT` (Standard `rocketexternal`). Den Port am Proxy konfigurieren. |
| [compose.traefik.admin.yaml](../compose.traefik.admin.yaml) | Verwaltung unter `/admin` über den Traefik-Einstiegspunkt `rocketadmin`. Setze `RV_ADMIN_ALLOWED_CIDRS` auf das Verwaltungsnetz, in den Beispielen durch das Dokumentationsnetz `192.0.2.0/24` dargestellt. |

### Admin-Passwort

Öffne die Verwaltung über HTTPS oder den lokalen SSH-Tunnel. Gib beim ersten Mal den Wert von `RV_ADMIN_TOKEN` ins Passwortfeld ein. Lege unter **Admin-Passwort festlegen oder ändern** ein eigenes Passwort mit mindestens 14 Zeichen fest. Beim Speichern beendet der Server alle Admin-Sitzungen. Melde dich anschließend mit dem Passwort an. Der Einrichtungstoken bleibt in der Konfiguration, funktioniert aber bei gesetztem Passwort nicht mehr für die Anmeldung.

Die Datenbank speichert einen scrypt-Hash mit zufälligem Salt. Sitzungen enden spätestens nach acht Stunden oder beim Serverneustart. Nach fünf Fehlversuchen innerhalb einer Minute ist die Anmeldung vorübergehend für alle gesperrt.

Falls du das Passwort vergessen hast, kannst du im Compose-Verzeichnis den Zugang auf den Einrichtungstoken zurücksetzen. Nur zur Wiederherstellung ausführen.

```sh
docker compose exec -T postgres psql -U rocket_viewer -d rocket_viewer -c 'DELETE FROM admin_password'
docker compose restart server
```

Lege danach umgehend ein neues Passwort fest.

### Verwaltung per SSH

Ohne zusätzlichen Admin-Router kannst du auf deinem PC einen SSH-Tunnel zum Server öffnen. Ersetze Benutzer und Hostname. Der rechte Port entspricht `RV_LOCAL_PORT` auf dem Server.

```sh
ssh -N -L 18080:127.0.0.1:8080 BENUTZER@RASPBERRY_PI
```

Lass das Terminal offen und rufe [die Verwaltung über den Tunnel](http://127.0.0.1:18080/admin) auf.

### Verwaltung über Traefik im Heimnetz

Für den optionalen Admin-Router in Traefiks statischer Konfiguration unter `entryPoints` den Eintrag `rocketadmin` mit `address: ":18080"` anlegen. Den Port in Traefiks Compose-Datei nur an die LAN-Adresse des Servers binden, beispielsweise `192.0.2.10:18080:18080`. Der lokale DNS-Eintrag für `RV_DOMAIN` muss auf die LAN-Adresse zeigen. Keine WAN-Portweiterleitung für diesen Port einrichten. Traefik neu erstellen und den Stack mit der zusätzlichen Admin-Datei starten. Die Verwaltung liegt dann beispielsweise unter `https://rocket.example.org:18080/admin`.

## Leere Lobbys

Eine beendete Lobby mit nur einer erfassten Mannschaft, ohne bestätigten Sieger, Punkte oder Anzeichen für gestartetes Spiel erscheint weder im Formverlauf noch in der Analyse oder Statistik. Der Server berücksichtigt die Aufnahmen beider Spieler. Trifft später ein Anstoß, ein Ballkontakt oder ein anderer Spielnachweis ein, wertet der Server die Partie wieder aus.

Zur gezielten Löschung einer geprüften leeren Lobby nach einer Datenbanksicherung im bestehenden Compose-Projekt diesen Befehl mit der vollständigen Match-ID ausführen.

```sh
docker compose exec -T server node src/remove-lobby.mjs MATCH_ID
```

Der Befehl betrifft nur echte Daten und prüft die Lobby erneut. Bei einem zugeordneten Replay oder unvollständigem Analyseindex bricht er ab. Er entfernt die Lobby aus beiden Aufnahmen, Ereignissen, Analyseindex und komprimierten Uploads. Andere Partien und Sitzungsgrenzen bleiben erhalten.

## Aktualisieren

1. Sichere die Datenbank und die bisherige Konfiguration. Die Datenbank liegt im Compose-Volume `rocket_data`. Der Befehl `docker compose down -v` löscht die Volumes und damit die gespeicherten Daten.
2. Aktualisiere den Quellcode, bei einem unveränderten Git-Checkout beispielsweise mit `git pull --ff-only`. Behalte das Projektverzeichnis und den Compose-Projektnamen bei.
3. Wiederhole den bisherigen Startbefehl mit **allen verwendeten Compose-Dateien** und `up -d --build`. Die Migration läuft beim Start. Der Server erstellt fehlende Analyseindizes im Hintergrund aus den gespeicherten Paketen. Währenddessen können Details fehlen.
4. Prüfe `/health` und den Fortschritt in der Verwaltung. Aktualisiere anschließend beide Clients. Wähle nach abgeschlossener Berechnung in der App **Aktualisieren**. Bei einem Versionskonflikt bleiben unbestätigte Live-Uploads im lokalen Puffer.
