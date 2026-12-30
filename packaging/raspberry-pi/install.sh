#!/bin/bash
# Installiert oder aktualisiert das Programm als Dienst: sudo ./install.sh
# Entfernen: sudo ./install.sh --remove (die Daten in /var/lib/landsuche bleiben)
set -euo pipefail
if [ "$(id -u)" != 0 ]; then
    echo "Bitte mit sudo starten: sudo ./install.sh"
    exit 1
fi
HERE=$(cd "$(dirname "$0")" && pwd)
PROGRAM=/opt/landsuche
DATA=/var/lib/landsuche

if [ "${1:-}" = "--remove" ]; then
    systemctl stop landsuche 2>/dev/null || true
    systemctl disable landsuche 2>/dev/null || true
    rm -rf "$PROGRAM" /etc/systemd/system/landsuche.service
    systemctl daemon-reload
    echo "Entfernt. Die Daten liegen noch in $DATA."
    exit 0
fi

id landsuche >/dev/null 2>&1 || useradd --system --user-group --home-dir "$DATA" --no-create-home --shell /usr/sbin/nologin landsuche
install -d -o landsuche -g landsuche -m 700 "$DATA"
# Auch nach dem Zurückspielen einer Sicherung gehören die Daten dem Dienst
chown -R landsuche:landsuche "$DATA"
# Zuerst vollständig daneben, dann tauschen: bei vollem Speicher läuft die alte Version einfach weiter
rm -rf "$PROGRAM.neu"
mkdir -p "$PROGRAM.neu"
cp -r "$HERE/Landsuche" "$HERE/wwwroot" "$HERE/appsettings.json" "$HERE"/*.so "$HERE/VERSION" "$HERE/LICENSE" "$HERE/LIZENZEN.txt" "$PROGRAM.neu/"
chown -R root:root "$PROGRAM.neu"
chmod -R go-w,a+rX "$PROGRAM.neu"
systemctl stop landsuche 2>/dev/null || true
rm -rf "$PROGRAM"
mv "$PROGRAM.neu" "$PROGRAM"
install -m 644 "$HERE/landsuche.service" /etc/systemd/system/landsuche.service
systemctl daemon-reload
systemctl enable --quiet landsuche
systemctl restart landsuche

PORT=$(sed -nE 's/^Urls=.*:([0-9]+).*/\1/p' /etc/default/landsuche 2>/dev/null | tail -1 || true)
PORT=${PORT:-5110}
for _ in $(seq 60); do
    if curl -sf "http://localhost:$PORT/api/session" >/dev/null 2>&1; then
        echo "Läuft. Im Browser öffnen: http://$(hostname -I | cut -d' ' -f1):$PORT oder http://$(hostname).local:$PORT"
        exit 0
    fi
    sleep 1
done
echo "Das Programm antwortet nicht auf Port $PORT. Die Ursache steht hier: sudo journalctl -u landsuche -n 50"
exit 1
