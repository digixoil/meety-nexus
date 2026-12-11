#!/usr/bin/env bash
# Saves the database of this installation and its .env to backups/, and keeps the last 14 of each. Nexus
# goes on meanwhile. Ends with an error and leaves the older ones alone if something fails. The folder
# contains secrets and everybody's names: copy it to another machine, to a safe place.
#
# Usage: ./backup.sh            by hand, or every night with cron (doc/operations.md)
# Only for the database in compose.database.yaml. Back up a PostgreSQL of your own with its own tools.
set -euo pipefail
umask 077
cd "$(dirname "${BASH_SOURCE[0]}")"
mkdir -p backups
now="$(date +%Y-%m-%d-%H%M)"
docker compose exec -T database pg_dump -U nexus -Fc nexus > "backups/$now.partial"
docker compose exec -T database pg_restore --list < "backups/$now.partial" > /dev/null # Can be read?
mv "backups/$now.partial" "backups/$now.dump"
cp .env "backups/$now.env"
for kind in dump env; do
  find backups -maxdepth 1 -name "20*.$kind" | sort -r | tail -n +15 | while read -r old; do unlink "$old"; done
done
echo "$(date -Is) backups/$now.dump"
