@echo off
setlocal
title FrameRAM - TPM 2.0 for Windows 11

echo.
echo ============================================================
echo   FrameRAM - TPM 2.0 check and provisioning helper
echo ============================================================
echo.
echo This tool does NOT bypass Windows 11 requirements and cannot
echo switch firmware settings from Windows.
echo.

:: Request administrator rights so the TPM provisioning cmdlets can run.
fltmc >nul 2>&1
if errorlevel 1 (
    echo Requesting administrator permission...
    powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)

powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -Command "$ErrorActionPreference='Stop'; try { Import-Module TrustedPlatformModule -ErrorAction Stop; $t=Get-Tpm; Write-Host 'TPM status:' -ForegroundColor Cyan; $t | Format-List TpmPresent,TpmReady,TpmEnabled,TpmActivated,AutoProvisioning,ManufacturerIdTxt,ManufacturerVersion; $w=Get-CimInstance -Namespace 'root\CIMV2\Security\MicrosoftTpm' -ClassName Win32_Tpm -ErrorAction SilentlyContinue; if ($w) { Write-Host ('TPM specification: ' + $w.SpecVersion) -ForegroundColor Cyan; if ($w.SpecVersion -notmatch '2\.0') { Write-Warning 'The detected TPM does not report specification 2.0.' } }; if ($t.TpmPresent -and $t.TpmEnabled) { Enable-TpmAutoProvisioning -ErrorAction Stop; Write-Host 'Automatic TPM provisioning is enabled.' -ForegroundColor Green; if (-not $t.TpmReady) { Write-Warning 'TPM is enabled but is not ready. Follow the Windows TPM initialization prompt or contact your administrator.' } } elseif (-not $t.TpmPresent) { Write-Warning 'Windows cannot detect a TPM. Enable Intel PTT or AMD fTPM in UEFI/BIOS if your motherboard and CPU support it.' } elseif (-not $t.TpmEnabled) { Write-Warning 'TPM is detected but disabled in firmware. Enable Intel PTT or AMD fTPM in UEFI/BIOS.' } } catch { Write-Host ('TPM check failed: ' + $_.Exception.Message) -ForegroundColor Red; Write-Host 'Run this file on Windows 10/11 with the built-in TrustedPlatformModule module.' }";
if errorlevel 1 echo The TPM check returned an error.

echo.
echo Next steps:
echo 1. Open tpm.msc to review the TPM management console.
echo 2. If TPM is absent or disabled, open Settings ^> System ^> Recovery ^> Advanced startup.
echo 3. In UEFI firmware settings, enable Intel PTT (Intel) or AMD fTPM (AMD).
echo 4. Save firmware changes, restart Windows, and run this file again.
echo.
echo IMPORTANT:
echo - Do NOT choose Clear TPM unless you understand the consequences.
echo - Before firmware or TPM changes, save your BitLocker recovery key.
echo - This script never clears TPM data, changes Secure Boot, or edits BCD.
echo.
start "" tpm.msc
pause
endlocal
