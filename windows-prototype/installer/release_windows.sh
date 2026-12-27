#!/usr/bin/env bash
# release_windows.sh - Build the Mac Mouse Fix Windows Inno Setup installer on
# the Parallels Windows VM (Lux-Tiny11-ARM), pull the built Setup.exe + .sha256
# into windows-prototype/installer/dist/, and update appcast.json / appcast-beta.json
# while preserving all sibling platform entries (e.g. macOS).
#
# Mirrors Lux scripts/release_all.sh with zero hardcoded secrets or Drive IDs.
#
# Usage:
#   bash release_windows.sh [patch|minor|major|X.Y.Z] [stable|beta]
#
# Optional environment variables:
#   MMF_VM_NAME            Parallels VM name (default: Lux-Tiny11-ARM)
#   MMF_VM_DEST            Guest staging root (default: C:\mmf-win-proto)
#   MMF_DOWNLOAD_BASE_URL  Optional HTTPS base URL for appcast download links
#                          (e.g. https://releases.example.com/mmf)
#   MMF_RELEASE_NOTES      Optional release notes string for appcast JSON
#   MMF_SKIP_BRIDGE_BUILD  Set to 1 to pass -SkipBridgeBuild to build_installer.ps1

set -euo pipefail

BUMP="${1:-patch}"
CHANNEL="${2:-beta}"

if [[ "$CHANNEL" != "stable" && "$CHANNEL" != "beta" ]]; then
  echo "FATAL: channel must be 'stable' or 'beta', got '$CHANNEL'" >&2
  exit 1
fi

VM_NAME="${MMF_VM_NAME:-Lux-Tiny11-ARM}"
DEST_DIR="${MMF_VM_DEST:-C:\\mmf-win-proto}"
DOWNLOAD_BASE_URL="${MMF_DOWNLOAD_BASE_URL:-}"
RELEASE_NOTES="${MMF_RELEASE_NOTES:-}"
SKIP_BRIDGE_BUILD="${MMF_SKIP_BRIDGE_BUILD:-0}"

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
PROTO_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
BRIDGE_DIR="$PROTO_DIR/mmf-win-bridge"
ASSETS_DIR="$PROTO_DIR/assets"
DIST_DIR="$SCRIPT_DIR/dist"
APPCAST_STABLE="$SCRIPT_DIR/appcast.json"
APPCAST_BETA="$SCRIPT_DIR/appcast-beta.json"
MMF_CONFIG_CS="$BRIDGE_DIR/MmfConfig.cs"

mkdir -p "$DIST_DIR"

# Backup MmfConfig.cs so we can cleanly restore on failure.
CONFIG_BACKUP=""
TMPDIR_WORK="$(mktemp -d)"

cleanup_on_exit() {
  local ec=$?
  if [[ "$ec" -ne 0 && -n "$CONFIG_BACKUP" && -f "$CONFIG_BACKUP" ]]; then
    echo "==> [ERROR] Restoring MmfConfig.cs from backup..." >&2
    cp -f "$CONFIG_BACKUP" "$MMF_CONFIG_CS"
  fi
  rm -rf "$TMPDIR_WORK"
}
trap cleanup_on_exit EXIT

# 1. Read current version from MmfConfig.cs (AppVersion) or appcast.json, then bump.
CURRENT_VERSION="$(python3 - "$MMF_CONFIG_CS" "$APPCAST_STABLE" "$APPCAST_BETA" <<'PY'
import json, os, re, sys

cfg_path, stable_path, beta_path = sys.argv[1:4]
if os.path.isfile(cfg_path):
    text = open(cfg_path, "r", encoding="utf-8", errors="replace").read()
    m = re.search(r'public\s+const\s+string\s+AppVersion\s*=\s*"([^"]+)"', text)
    if m:
        print(m.group(1).strip())
        sys.exit(0)

for p in (stable_path, beta_path):
    if os.path.isfile(p):
        try:
            data = json.load(open(p, "r", encoding="utf-8"))
            v = (data.get("windows") or {}).get("version") or data.get("version")
            if v:
                print(str(v).strip())
                sys.exit(0)
        except Exception:
            pass

print("0.1.0")
PY
)"

NEXT_VERSION="$(python3 - "$CURRENT_VERSION" "$BUMP" <<'PY'
import re, sys

cur = sys.argv[1].strip().lstrip("vV")
bump = sys.argv[2].strip().lstrip("vV")

if re.match(r'^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$', bump):
    print(bump)
    sys.exit(0)

core = cur.split("-", 1)[0]
parts = [int(x) for x in core.split(".")[:3]]
while len(parts) < 3:
    parts.append(0)

if bump == "major":
    parts = [parts[0] + 1, 0, 0]
elif bump == "minor":
    parts = [parts[0], parts[1] + 1, 0]
elif bump == "patch":
    parts = [parts[0], parts[1], parts[2] + 1]
else:
    sys.stderr.write("Invalid bump argument: %s (use patch|minor|major|X.Y.Z)\n" % bump)
    sys.exit(1)

print("%d.%d.%d" % (parts[0], parts[1], parts[2]))
PY
)"

echo "==> Mac Mouse Fix Windows Release"
echo "    Channel : $CHANNEL"
echo "    Version : $CURRENT_VERSION -> $NEXT_VERSION"
echo "    VM      : $VM_NAME ($DEST_DIR)"

# Bump AppVersion in MmfConfig.cs if present.
if [[ -f "$MMF_CONFIG_CS" ]] && grep -q 'public const string AppVersion' "$MMF_CONFIG_CS"; then
  CONFIG_BACKUP="$TMPDIR_WORK/MmfConfig.cs.bak"
  cp "$MMF_CONFIG_CS" "$CONFIG_BACKUP"
  python3 - "$MMF_CONFIG_CS" "$NEXT_VERSION" <<'PY'
import re, sys
path, ver = sys.argv[1], sys.argv[2]
text = open(path, "r", encoding="utf-8").read()
updated, count = re.subn(
    r'(public\s+const\s+string\s+AppVersion\s*=\s*")[^"]+(")',
    r'\g<1>' + ver + r'\2',
    text,
    count=1,
)
if count != 1:
    sys.stderr.write("Failed to update AppVersion in %s\n" % path)
    sys.exit(1)
open(path, "w", encoding="utf-8", newline="").write(updated)
PY
  echo "==> Bumped MmfConfig.AppVersion to $NEXT_VERSION"
else
  echo "==> Note: AppVersion constant not yet in MmfConfig.cs; passing -Version $NEXT_VERSION to installer build."
fi

# 2. Proven prlctl stdin-bootstrap transport (mirrors deploy_to_vm.sh).
BOOTSTRAP_PS='$ErrorActionPreference="Stop";$all=[Console]::In.ReadToEnd();$m="`n---PAYLOAD---`n";$i=$all.IndexOf($m);if($i -lt 0){$b64=$all.Trim();$MmfStdin=""}else{$b64=$all.Substring(0,$i).Trim();$MmfStdin=$all.Substring($i+$m.Length)};$script=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($b64));Invoke-Expression $script'

bootstrap_enc() {
  printf '%s' "$BOOTSTRAP_PS" | iconv -f UTF-8 -t UTF-16LE | base64 | tr -d '\n'
}

strip_noise() {
  grep -av '^#< CLIXML' \
    | sed -E 's/^<Objs .*<\/Objs>//' \
    | grep -av '^$' || true
}

run_ps() {
  local script_file="$1"
  local script_b64
  script_b64="$(base64 < "$script_file" | tr -d '\n')"
  printf '%s' "$script_b64" \
    | prlctl exec "$VM_NAME" powershell.exe -NoProfile -NonInteractive -EncodedCommand "$(bootstrap_enc)" \
    | strip_noise
}

run_ps_stdin() {
  local script_file="$1"
  local payload="$2"
  local script_b64
  script_b64="$(base64 < "$script_file" | tr -d '\n')"
  { printf '%s\n---PAYLOAD---\n' "$script_b64"; printf '%s' "$payload"; } \
    | prlctl exec "$VM_NAME" powershell.exe -NoProfile -NonInteractive -EncodedCommand "$(bootstrap_enc)" \
    | strip_noise
}

# 3. Sync bridge sources + installer pipeline to VM via single zip transfer.
echo "==> Syncing mmf-win-bridge/ and installer/ to $VM_NAME:$DEST_DIR ..."
STAGE_SYNC="$TMPDIR_WORK/sync"
mkdir -p "$STAGE_SYNC/mmf-win-bridge/lib" "$STAGE_SYNC/assets" "$STAGE_SYNC/installer"

cp "$BRIDGE_DIR"/*.cs "$STAGE_SYNC/mmf-win-bridge/"
cp "$BRIDGE_DIR/MmfSettingsApp.html" "$STAGE_SYNC/mmf-win-bridge/"
cp "$BRIDGE_DIR/MmfWinBridge.exe.manifest" "$STAGE_SYNC/mmf-win-bridge/"
cp "$BRIDGE_DIR/build_bridge.ps1" "$STAGE_SYNC/mmf-win-bridge/"
cp "$BRIDGE_DIR/install_usbip_driver.ps1" "$STAGE_SYNC/mmf-win-bridge/"
cp -R "$BRIDGE_DIR/drivers" "$STAGE_SYNC/mmf-win-bridge/"
cp "$BRIDGE_DIR/lib/Microsoft.Web.WebView2.Core.dll" "$STAGE_SYNC/mmf-win-bridge/lib/"
cp "$BRIDGE_DIR/lib/Microsoft.Web.WebView2.WinForms.dll" "$STAGE_SYNC/mmf-win-bridge/lib/"
cp "$BRIDGE_DIR/lib/WebView2Loader_x64.dll" "$STAGE_SYNC/mmf-win-bridge/lib/"

cp "$ASSETS_DIR/app.ico" "$STAGE_SYNC/assets/"
cp "$ASSETS_DIR/mmf-tray-active.ico" "$STAGE_SYNC/assets/"
cp "$ASSETS_DIR/mmf-tray-paused.ico" "$STAGE_SYNC/assets/"

cp "$SCRIPT_DIR/setup.iss" "$STAGE_SYNC/installer/"
cp "$SCRIPT_DIR/install_driver.ps1" "$STAGE_SYNC/installer/"
cp "$SCRIPT_DIR/uninstall_driver.ps1" "$STAGE_SYNC/installer/"
cp "$SCRIPT_DIR/build_installer.ps1" "$STAGE_SYNC/installer/"

SYNC_ZIP="$TMPDIR_WORK/sync.zip"
( cd "$STAGE_SYNC" && zip -q -r "$SYNC_ZIP" . )
SYNC_B64="$(base64 < "$SYNC_ZIP" | tr -d '\n')"

RECV_PS="$TMPDIR_WORK/recv.ps1"
cat > "$RECV_PS" <<PS
\$ProgressPreference = 'SilentlyContinue'
\$dest = '$DEST_DIR'
if (-not (Test-Path \$dest)) { New-Item -ItemType Directory -Force -Path \$dest | Out-Null }
\$zip = Join-Path \$dest '__release_sync.zip'
[IO.File]::WriteAllBytes(\$zip, [Convert]::FromBase64String(\$MmfStdin.Trim()))
Expand-Archive -Path \$zip -DestinationPath \$dest -Force
Remove-Item -Force \$zip
Write-Output 'SYNC_OK'
PS
run_ps_stdin "$RECV_PS" "$SYNC_B64"

# 4. Run build_installer.ps1 on the VM.
echo "==> Running build_installer.ps1 on $VM_NAME ..."
SKIP_FLAG=""
if [[ "$SKIP_BRIDGE_BUILD" == "1" ]]; then
  SKIP_FLAG="-SkipBridgeBuild"
fi

BUILD_PS="$TMPDIR_WORK/run_build.ps1"
cat > "$BUILD_PS" <<PS
\$ErrorActionPreference = 'Stop'
\$ProgressPreference = 'SilentlyContinue'
\$script = Join-Path '$DEST_DIR' 'installer\build_installer.ps1'
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File \$script -Version '$NEXT_VERSION' -Channel '$CHANNEL' $SKIP_FLAG
if (\$LASTEXITCODE -ne 0) { exit \$LASTEXITCODE }
PS
BUILD_OUT="$(run_ps "$BUILD_PS")"
printf '%s\n' "$BUILD_OUT"

if ! printf '%s' "$BUILD_OUT" | grep -q 'INSTALLER_BUILD_OK'; then
  echo "FATAL: VM installer build did not report INSTALLER_BUILD_OK" >&2
  exit 1
fi

VM_SHA256="$(printf '%s\n' "$BUILD_OUT" | awk -F= '/^OUTPUT_SHA256=/{print $2}' | tr -d '\r' | tail -n1)"
SETUP_NAME="MacMouseFix-${NEXT_VERSION}-Windows-Setup.exe"
LOCAL_EXE="$DIST_DIR/$SETUP_NAME"
LOCAL_SHA="$DIST_DIR/${SETUP_NAME}.sha256"

# 5. Pull built Setup.exe from VM into windows-prototype/installer/dist/.
echo "==> Pulling $SETUP_NAME from $VM_NAME ..."
PULL_PS="$TMPDIR_WORK/pull.ps1"
cat > "$PULL_PS" <<PS
\$ErrorActionPreference = 'Stop'
\$p = Join-Path '$DEST_DIR' 'installer\dist\\$SETUP_NAME'
if (-not (Test-Path \$p)) { throw "Missing built setup: \$p" }
[Convert]::ToBase64String([IO.File]::ReadAllBytes(\$p))
PS
run_ps "$PULL_PS" | tr -d '\r\n ' | base64 -d > "$LOCAL_EXE"

LOCAL_SIZE="$(wc -c < "$LOCAL_EXE" | tr -d ' ')"
LOCAL_HASH="$(shasum -a 256 "$LOCAL_EXE" | awk '{print $1}')"

if [[ -n "$VM_SHA256" && "$LOCAL_HASH" != "$VM_SHA256" ]]; then
  echo "FATAL: SHA-256 mismatch after pulling installer (vm=$VM_SHA256 local=$LOCAL_HASH)" >&2
  exit 1
fi

printf '%s  %s\n' "$LOCAL_HASH" "$SETUP_NAME" > "$LOCAL_SHA"
echo "==> Verified $LOCAL_EXE ($LOCAL_SIZE bytes, sha256=$LOCAL_HASH)"

# 6. Update appcast.json / appcast-beta.json preserving sibling platform keys.
PUBLISHED_UTC="$(date -u '+%Y-%m-%dT%H:%M:%SZ')"
python3 - "$APPCAST_STABLE" "$APPCAST_BETA" "$CHANNEL" "$NEXT_VERSION" "$LOCAL_HASH" "$LOCAL_SIZE" "$SETUP_NAME" "$DOWNLOAD_BASE_URL" "$RELEASE_NOTES" "$PUBLISHED_UTC" <<'PY'
import json, os, sys

stable_path, beta_path, channel, version, sha256, size_str, setup_name, base_url, notes, published = sys.argv[1:11]
size = int(size_str)

def parse_ver(v):
    core = str(v or "0.0.0").strip().lstrip("vV").split("+", 1)[0]
    pre = ""
    if "-" in core:
        core, pre = core.split("-", 1)
    nums = [int(p) if p.isdigit() else 0 for p in core.split(".")]
    while len(nums) < 3:
        nums.append(0)
    return (tuple(nums), 0 if pre else 1, pre)

def update_feed(path, feed_channel):
    if os.path.isfile(path):
        with open(path, "r", encoding="utf-8") as f:
            data = json.load(f)
    else:
        data = {}

    data["version"] = version
    data["channel"] = feed_channel
    data["publishedAt"] = published
    if notes:
        data["notes"] = notes
        data["releaseNotes"] = notes
    else:
        data.setdefault("notes", "")
        data.setdefault("releaseNotes", data.get("notes", ""))

    win = data.get("windows")
    if not isinstance(win, dict):
        win = {}
    win["version"] = version
    win["sha256"] = sha256
    win["size"] = size
    if base_url:
        win["url"] = base_url.rstrip("/") + "/" + setup_name
    else:
        win.setdefault("url", "")
    win.setdefault("arm64Url", "")
    win.setdefault("arm64Sha256", "")
    data["windows"] = win

    # Preserve sibling platform entries (such as macOS) untouched.
    with open(path, "w", encoding="utf-8") as f:
        json.dump(data, f, indent=2)
        f.write("\n")

if channel == "stable":
    update_feed(stable_path, "stable")
    # Advance beta feed when stable is strictly newer (matches Lux release_all.sh).
    beta_ver = "0.0.0"
    if os.path.isfile(beta_path):
        try:
            bd = json.load(open(beta_path, "r", encoding="utf-8"))
            beta_ver = (bd.get("windows") or {}).get("version") or bd.get("version") or "0.0.0"
        except Exception:
            pass
    if parse_ver(version) >= parse_ver(beta_ver):
        update_feed(beta_path, "beta")
else:
    update_feed(beta_path, "beta")
PY

echo ""
echo "==> Windows release complete!"
echo "    Installer : $LOCAL_EXE"
echo "    SHA-256   : $LOCAL_HASH ($LOCAL_SHA)"
echo "    Size      : $LOCAL_SIZE bytes"
if [[ "$CHANNEL" == "stable" ]]; then
  echo "    Appcasts  : $APPCAST_STABLE (and $APPCAST_BETA if advanced)"
else
  echo "    Appcast   : $APPCAST_BETA"
fi
