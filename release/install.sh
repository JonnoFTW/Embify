#!/usr/bin/env bash
set -euo pipefail

# Usage: sudo ./install.sh [Emby program-data directory] [service account]
package_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
emby_root="${1:-/var/lib/emby}"
emby_user="${2:-emby}"

if [[ $EUID -ne 0 ]]; then
    echo "Run with sudo so the files can be installed for the Emby service." >&2
    exit 1
fi
if [[ ! -d "$emby_root/plugins" ]]; then
    echo "Emby plugins directory does not exist: $emby_root/plugins" >&2
    exit 1
fi
emby_group="$(id -gn "$emby_user")"
for file in plugins/Embify.dll data/embify/audio_model.onnx data/embify/vector.so data/embify/worker/Embify.Worker; do
    if [[ ! -f "$package_dir/$file" ]]; then
        echo "Package file missing: $file" >&2
        exit 1
    fi
done

restart=false
if command -v systemctl >/dev/null && systemctl is-active --quiet emby-server; then
    systemctl stop emby-server
    restart=true
fi
restore_service() {
    if $restart; then
        systemctl start emby-server
    fi
}
trap restore_service EXIT

install -d -o "$emby_user" -g "$emby_group" -m 0755 "$emby_root/data/embify" "$emby_root/data/embify/worker"
install -o "$emby_user" -g "$emby_group" -m 0644 "$package_dir/plugins/Embify.dll" "$emby_root/plugins/Embify.dll"
install -o "$emby_user" -g "$emby_group" -m 0644 "$package_dir/data/embify/audio_model.onnx" "$package_dir/data/embify/vector.so" "$emby_root/data/embify/"
cp -R "$package_dir/data/embify/worker/." "$emby_root/data/embify/worker/"
chown -R "$emby_user:$emby_group" "$emby_root/data/embify/worker"
chmod 0755 "$emby_root/data/embify/worker/Embify.Worker"
echo "Installed Embify in $emby_root."
