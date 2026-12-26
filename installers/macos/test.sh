#!/bin/bash
# Installs into a temporary folder, with the system commands stubbed.

here="$(cd "$(dirname "$0")" && pwd)"

# A path that ignores the target volume would delete the real app
if grep -nE '(^|[ "=^])/(Applications|Library)' "$here/preinstall" "$here/postinstall"; then
  echo "These paths ignore the target volume."
  exit 1
fi

tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT

mkdir "$tmp/stubs"
for name in launchctl pkill chown osascript sleep; do
  printf '#!/bin/sh\nexit 0\n' > "$tmp/stubs/$name"
  chmod +x "$tmp/stubs/$name"
done

root="$tmp/root"
app="$root/Applications/Cleanuparr.app"
config="$app/Contents/MacOS/config"
support="$root/Library/Application Support/Cleanuparr"
backup="$support/config-backup"
plist="$root/Library/LaunchDaemons/com.cleanuparr.daemon.plist"
failed=0

run_script() {
  local script="$1"
  PATH="$tmp/stubs:$PATH" bash "$here/$script" Cleanuparr.pkg "$root/Applications" "$root/" / > "$tmp/output" 2>&1
}

copy_app() {
  mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
  touch "$app/Contents/MacOS/Cleanuparr" "$app/Contents/Resources/com.cleanuparr.daemon.plist"
}

install_pkg() {
  run_script preinstall && copy_app && run_script postinstall
}

write_config() {
  mkdir -p "$config"
  echo "$1" > "$config/cleanuparr.db"
  chmod 600 "$config/cleanuparr.db"
}

reset() {
  rm -rf "$root"
  mkdir -p "$root/Applications" "$root/Library/LaunchDaemons"
}

check() {
  local name="$1"
  shift
  if "$@"; then
    echo "ok: $name"
  else
    echo "FAILED: $name"
    sed 's/^/    /' "$tmp/output"
    failed=1
  fi
}

fails() { ! "$@"; }
missing() {
  local path="$1"
  [[ ! -e "$path" ]]
}

contains() {
  local dir="$1" text="$2"
  grep -qsx "$text" "$dir/cleanuparr.db"
}

is_private() { [[ -n "$(find "$config/cleanuparr.db" -perm 600)" ]]; }

reset
check "first install succeeds" install_pkg
check "first install adds the launch daemon" test -f "$plist"
check "first install leaves no backup" missing "$backup"

write_config original
touch "$app/old-file"
check "upgrade succeeds" install_pkg
check "upgrade keeps the config" contains "$config" original
check "upgrade keeps the config private" is_private
check "upgrade removes the old app" missing "$app/old-file"
check "upgrade leaves no backup" missing "$backup"

check "interrupted install backs up the config" run_script preinstall
check "interrupted install moves the config" missing "$config"
check "retry after an interrupted install succeeds" install_pkg
check "retry restores the config" contains "$config" original

check "second interrupted install backs up the config" run_script preinstall
copy_app
write_config newer
check "retry after a manual start succeeds" install_pkg
check "retry keeps the newer config" contains "$config" newer
older="$(find "$support" -name 'config-backup-*')"
check "retry keeps the older config" contains "$older" original

reset
copy_app
write_config original
mkdir -p "$(dirname "$support")"
touch "$support"
check "failed backup stops the install" fails run_script preinstall
check "failed backup keeps the config" contains "$config" original

reset
copy_app
write_config newer
mkdir -p "$backup"
echo original > "$backup/cleanuparr.db"
check "restore over a config stops the install" fails run_script postinstall
check "failed restore keeps the backup" contains "$backup" original
check "failed restore keeps the config" contains "$config" newer
check "failed restore keeps the config private" is_private

exit "$failed"
