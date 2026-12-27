#!/usr/bin/env bash
# Deploy windows-prototype/{vhf-ptp,mmf-win-bridge} to the Parallels Windows VM
# using a single fast zip-over-stdin transfer, then verify every file by SHA256.
#
# Usage: deploy_to_vm.sh [VM_NAME] [DEST_DIR]
#   VM_NAME  defaults to Lux-Tiny11-ARM
#   DEST_DIR defaults to C:\mmf-win-proto
set -euo pipefail

VM_NAME="${1:-Lux-Tiny11-ARM}"
DEST_DIR="${2:-C:\\mmf-win-proto}"
REPO_ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
PROTO_DIR="$REPO_ROOT/windows-prototype"

# Files to deploy, as paths relative to windows-prototype/.
FILES=(
    vhf-ptp/Ioctl.h
    vhf-ptp/HidDescriptor.h
    vhf-ptp/Driver.c
    vhf-ptp/MmfVhfPtp.inf
    vhf-ptp/MmfVhfPtp.vcxproj
    vhf-ptp/enable_testsigning.ps1
    vhf-ptp/build_and_install.ps1
    vhf-ptp/build_driver.ps1
    vhf-ptp/sign_and_install.ps1
    mmf-win-bridge/Curves.cs
    mmf-win-bridge/DragInertiaEngine.cs
    mmf-win-bridge/PointerFreeze.cs
    mmf-win-bridge/AppMatcher.cs
    mmf-win-bridge/LogitechHidpp.cs
    mmf-win-bridge/PtpTransport.cs
    mmf-win-bridge/VhfPtpClient.cs
    mmf-win-bridge/SyntheticPtpClient.cs
    mmf-win-bridge/UsbipVhciClient.cs
    mmf-win-bridge/UsbipPtpClient.cs
    mmf-win-bridge/PtpScrollSession.cs
    mmf-win-bridge/PtpGestureSession.cs
    mmf-win-bridge/MediaControl.cs
    mmf-win-bridge/HudOverlay.cs
    mmf-win-bridge/ExposeOverlay.cs
    mmf-win-bridge/ScrollAnalyzer.cs
    mmf-win-bridge/ScrollDebugLog.cs
    mmf-win-bridge/InputDebugStream.cs
    mmf-win-bridge/MmfConfig.cs
    mmf-win-bridge/ProfileManager.cs
    mmf-win-bridge/DriverSetupHelper.cs
    mmf-win-bridge/TelemetryClient.cs
    mmf-win-bridge/DiagnosticsExporter.cs
    mmf-win-bridge/AutoUpdater.cs
    mmf-win-bridge/SmoothWheelSession.cs
    mmf-win-bridge/RemapEngine.cs
    mmf-win-bridge/MmfSettingsUi.cs
    mmf-win-bridge/MmfSettingsApp.html
    mmf-win-bridge/MmfWinBridge.cs
    mmf-win-bridge/MmfWinBridge.exe.manifest
    mmf-win-bridge/build_bridge.ps1
    mmf-win-bridge/install_usbip_driver.ps1
    mmf-win-bridge/drivers/usbip-win2-LICENSE.txt
    mmf-win-bridge/drivers/x64/usbip/usbip2_ude.inf
    mmf-win-bridge/drivers/x64/usbip/usbip2_ude.sys
    mmf-win-bridge/drivers/x64/usbip/usbip2_ude.cat
    mmf-win-bridge/drivers/arm64/usbip/usbip2_ude.inf
    mmf-win-bridge/drivers/arm64/usbip/usbip2_ude.sys
    mmf-win-bridge/drivers/arm64/usbip/usbip2_ude.cat
    mmf-win-bridge/test_e2e_clicks.ps1
    mmf-win-bridge/lib/Microsoft.Web.WebView2.Core.dll
    mmf-win-bridge/lib/Microsoft.Web.WebView2.WinForms.dll
    mmf-win-bridge/lib/WebView2Loader_x64.dll
    assets/app.ico
    assets/mmf-tray-active.ico
    assets/mmf-tray-paused.ico
    ProbeWindow.cs
    TouchpadProto.cs
    KMDF_VHF_SKELETON.md
)

# --- Guest exec transport -----------------------------------------------------
#
# Two hard-won rules about `prlctl exec <vm> powershell -EncodedCommand`:
#
#   1. It wedges the guest agent once the encoded command grows past a few KB
#      (observed hang at ENC_LEN ~13 KB for the 16-file verify script). So we
#      NEVER put the real script in -EncodedCommand. Instead -EncodedCommand is
#      a tiny fixed bootstrap (~400 bytes) that reads the real script from
#      stdin and runs it. Script size is then unlimited.
#
#   2. The guest PowerShell keeps the stdin handle open and never exits if it
#      inherits an open pipe/tty. We always drive stdin from a pipe that we
#      close (printf | prlctl), which delivers EOF and lets the process finish.
#
# stdin wire format into the bootstrap:
#     <script-base64>\n---PAYLOAD---\n<raw-payload-bytes>
# Everything before the first "---PAYLOAD---" line is the UTF-8 script (base64).
# Everything after is raw payload, exposed to the script as $MmfStdin.
BOOTSTRAP_PS='$ErrorActionPreference="Stop";$all=[Console]::In.ReadToEnd();$m="`n---PAYLOAD---`n";$i=$all.IndexOf($m);if($i -lt 0){$b64=$all.Trim();$MmfStdin=""}else{$b64=$all.Substring(0,$i).Trim();$MmfStdin=$all.Substring($i+$m.Length)};$script=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($b64));Invoke-Expression $script'

bootstrap_enc() {
    printf '%s' "$BOOTSTRAP_PS" | iconv -f UTF-8 -t UTF-16LE | base64 | tr -d '\n'
}

# Strip the CLIXML/progress noise prlctl prepends. PowerShell's CLIXML output
# stream emits a '#< CLIXML' line and a one-line <Objs>...</Objs> progress
# record that often has real output text glued onto its end (after </Objs>).
# Drop the '#< CLIXML' line and rewrite any <Objs>...</Objs> prefix away,
# keeping whatever real text trails it.
strip_noise() {
    grep -av '^#< CLIXML' \
        | sed -E 's/^<Objs .*<\/Objs>//' \
        | grep -av '^$' || true
}

run_ps() {
    # Run a PowerShell script FILE on the VM (script piped over stdin, no payload).
    local script_file="$1"
    local script_b64
    script_b64="$(base64 < "$script_file" | tr -d '\n')"
    printf '%s' "$script_b64" \
        | prlctl exec "$VM_NAME" powershell.exe -NoProfile -NonInteractive -EncodedCommand "$(bootstrap_enc)" \
        | strip_noise
}

run_ps_stdin() {
    # Like run_ps but also makes $2 available to the script as $MmfStdin.
    local script_file="$1"
    local payload="$2"
    local script_b64
    script_b64="$(base64 < "$script_file" | tr -d '\n')"
    { printf '%s\n---PAYLOAD---\n' "$script_b64"; printf '%s' "$payload"; } \
        | prlctl exec "$VM_NAME" powershell.exe -NoProfile -NonInteractive -EncodedCommand "$(bootstrap_enc)" \
        | strip_noise
}

tmpdir="$(mktemp -d)"
trap 'rm -rf "$tmpdir"' EXIT

# 1. Stage the files under a mirror tree and zip them (preserving relative paths).
stage="$tmpdir/stage"
for rel in "${FILES[@]}"; do
    mkdir -p "$stage/$(dirname "$rel")"
    cp "$PROTO_DIR/$rel" "$stage/$rel"
done
zipfile="$tmpdir/payload.zip"
( cd "$stage" && zip -q -r "$zipfile" . )

# 2. Compute expected SHA256 for each file locally.
expected="$tmpdir/expected.txt"
: > "$expected"
for rel in "${FILES[@]}"; do
    h="$(shasum -a 256 "$PROTO_DIR/$rel" | awk '{print $1}')"
    printf '%s %s\n' "$h" "$rel" >> "$expected"
done

# 3. Transfer the zip in ONE call ($MmfStdin = base64 of the zip) and expand it.
b64="$(base64 < "$zipfile" | tr -d '\n')"
recv="$tmpdir/recv.ps1"
cat > "$recv" <<PS
\$ProgressPreference='SilentlyContinue'
\$dest = '$DEST_DIR'
if (-not (Test-Path \$dest)) { New-Item -ItemType Directory -Force -Path \$dest | Out-Null }
\$zip = Join-Path \$dest '__deploy_payload.zip'
[IO.File]::WriteAllBytes(\$zip, [Convert]::FromBase64String(\$MmfStdin.Trim()))
Expand-Archive -Path \$zip -DestinationPath \$dest -Force
Remove-Item -Force \$zip
Write-Output 'EXPAND_OK'
PS
echo "Transferring $(wc -c < "$zipfile") bytes (zip) to $VM_NAME:$DEST_DIR ..."
run_ps_stdin "$recv" "$b64"

# 4. Verify SHA256 on the VM for every file.
verify="$tmpdir/verify.ps1"
{
    echo '$ProgressPreference="SilentlyContinue"'
    printf '$dest = "%s"\n' "$DEST_DIR"
    echo '$fail = 0'
    while read -r h rel; do
        win_rel="${rel//\//\\}"
        printf '$p = Join-Path $dest "%s"\n' "$win_rel"
        printf '$want = "%s"\n' "$h"
        echo '$got = (Get-FileHash -Algorithm SHA256 $p).Hash.ToLower()'
        echo 'if ($got -ne $want) { $fail++; Write-Output ("MISMATCH " + $p + " want=" + $want + " got=" + $got) } else { Write-Output ("OK " + $p) }'
    done < "$expected"
    echo 'if ($fail -gt 0) { Write-Output ("VERIFY_FAIL " + $fail) } else { Write-Output "VERIFY_OK" }'
} > "$verify"
verify_out="$(run_ps "$verify")"
printf '%s\n' "$verify_out"

if printf '%s' "$verify_out" | grep -q 'VERIFY_OK'; then
    echo "Deploy + SHA256 verification complete."
else
    echo "Deploy FAILED verification." >&2
    exit 1
fi
