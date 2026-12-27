# Run in an elevated PowerShell prompt AFTER disabling EFI Secure Boot in Parallels:
#   Lux-Tiny11-ARM -> Configure -> Hardware -> Boot Order -> Advanced -> uncheck "Enable EFI Secure Boot"
$ErrorActionPreference = "Stop"

try {
    $sb = Confirm-SecureBootUEFI
    Write-Host "Confirm-SecureBootUEFI = $sb"
    if ($sb) {
        Write-Error "EFI Secure Boot is still ENABLED. Shut down the VM, disable EFI Secure Boot in Parallels VM settings, boot back up, and re-run this script."
        exit 1
    }
} catch {
    Write-Host "Secure Boot query returned: $($_.Exception.Message) (likely disabled / not active)"
}

Write-Host "Enabling testsigning..."
bcdedit /set testsigning on
Write-Host "Done. Rebooting in 5 seconds..."
Start-Sleep -Seconds 5
Restart-Computer -Force
