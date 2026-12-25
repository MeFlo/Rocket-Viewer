#!/bin/sh
# Im Compose-Verzeichnis ausführen. Der Betreiber wählt seine Router beim Start selbst.
set -eu
for file in compose.yaml Dockerfile .dockerignore; do
  test -f "$file" || { echo "Datei fehlt im aktuellen Verzeichnis: $file" >&2; exit 1; }
done
if ! grep -Fq './updates:/app/updates:ro' compose.yaml; then
  if ! awk '
    /^  [^ ]/ { server = ($1 == "server:") }
    server && $1 == "volumes:" { conflict = 1 }
    server && /^    build: \.[[:space:]]*$/ { found++ }
    END { exit !(found == 1 && !conflict) }
  ' compose.yaml; then
    echo "Eigene Compose-Konfiguration erkannt. Bitte ./updates:/app/updates:ro bei den Server-Volumes ergänzen." >&2
    exit 1
  fi
  sed -i.rv-backup '/^  server:/,/^  [^ ]/ { /^    build: \.[[:space:]]*$/a\
    volumes:\
      - ./updates:/app/updates:ro
  }' compose.yaml
fi
grep -Fq './updates:/app/updates:ro' compose.yaml
if grep -Fq 'COPY --chown=node:node updates/ ./updates/' Dockerfile; then
  sed -i.rv-backup '/^COPY --chown=node:node updates\/ \.\/updates\/[[:space:]]*$/d' Dockerfile
fi
if ! grep -qx 'updates/' .dockerignore && ! grep -q 'COPY .*updates/' Dockerfile; then
  cp -p .dockerignore .dockerignore.rv-backup
  printf '\nupdates/\n' >> .dockerignore
fi
mkdir -p updates
echo "Updateordner eingerichtet. Den Server einmal mit den bisherigen Compose-Dateien neu erstellen."
