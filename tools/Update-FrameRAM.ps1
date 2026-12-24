# FrameRAM one-time migration updater.
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File .\Update-FrameRAM.ps1

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

$Owner = "reikidod"
$Repository = "FrameRAM"
$ApiUrl = "https://api.github.com/repos/$Owner/$Repository/releases/latest"
$Headers = @{
    "User-Agent" = "FrameRAM-Migration-Updater"
    "Accept" = "application/vnd.github+json"
    "X-GitHub-Api-Version" = "2022-11-28"
}
$MaximumBytes = 200MB
$TemporaryPath = $null
$BackupPath = $null
$InstalledPath = $null
$NewProcess = $null

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $quotedScript = '"' + $PSCommandPath + '"'
    Start-Process -FilePath "powershell.exe" -Verb RunAs -ArgumentList @(
        "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", $quotedScript
    )
    exit 0
}

function Write-Step([string]$Message) {
    Write-Host ""
    Write-Host "[FrameRAM] $Message" -ForegroundColor Cyan
}

function Get-FrameRamProcesses([string]$ExecutablePath) {
    $expected = [IO.Path]::GetFullPath($ExecutablePath)
    @(Get-CimInstance Win32_Process -Filter "Name = 'FrameRAM.exe'" -ErrorAction SilentlyContinue |
        Where-Object {
            $_.ExecutablePath -and
            [string]::Equals([IO.Path]::GetFullPath($_.ExecutablePath), $expected, [StringComparison]::OrdinalIgnoreCase)
        })
}

try {
    Write-Step "Определяю расположение установленного FrameRAM..."

    $running = @(Get-CimInstance Win32_Process -Filter "Name = 'FrameRAM.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.ExecutablePath })

    if ($running.Count -gt 1) {
        $paths = @($running.ExecutablePath | Select-Object -Unique)
        if ($paths.Count -gt 1) {
            throw "Обнаружено несколько копий FrameRAM в разных папках. Закройте приложение и запустите скрипт из папки нужной копии."
        }
    }

    if ($running.Count -gt 0) {
        $InstalledPath = [IO.Path]::GetFullPath($running[0].ExecutablePath)
    }
    elseif (Test-Path -LiteralPath (Join-Path $PSScriptRoot "FrameRAM.exe") -PathType Leaf) {
        $InstalledPath = Join-Path $PSScriptRoot "FrameRAM.exe"
    }
    else {
        $folder = Read-Host "Введите полный путь к папке, где находится FrameRAM.exe"
        $InstalledPath = Join-Path $folder.Trim('"') "FrameRAM.exe"
    }

    if (-not (Test-Path -LiteralPath $InstalledPath -PathType Leaf)) {
        throw "Файл не найден: $InstalledPath"
    }

    $InstallDirectory = Split-Path -Parent $InstalledPath
    $currentVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($InstalledPath).ProductVersion
    if ([string]::IsNullOrWhiteSpace($currentVersion)) {
        $currentVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($InstalledPath).FileVersion
    }
    Write-Host "Текущая версия: $currentVersion"
    Write-Host "Папка приложения: $InstallDirectory"

    Write-Step "Получаю последнюю стабильную версию с GitHub..."
    $release = Invoke-RestMethod -Uri $ApiUrl -Headers $Headers -Method Get
    if ($release.draft -or $release.prerelease) {
        throw "GitHub вернул черновой или предварительный релиз."
    }

    if ($release.tag_name -notmatch '^v?(\d+\.\d+\.\d+)$') {
        throw "Не удалось определить номер версии релиза."
    }
    $latestVersion = $Matches[1]

    $exeAsset = @($release.assets | Where-Object { $_.name -eq "FrameRAM.exe" } | Select-Object -First 1)
    if ($exeAsset.Count -eq 0 -or -not $exeAsset[0].browser_download_url) {
        throw "В последнем релизе отсутствует FrameRAM.exe."
    }
    $downloadUrl = [string]$exeAsset[0].browser_download_url
    $uri = [Uri]$downloadUrl
    if ($uri.Scheme -ne "https" -or $uri.Host -ne "github.com" -or $uri.AbsolutePath -notmatch "/releases/download/") {
        throw "Ссылка на EXE не прошла проверку безопасности."
    }
    if ($exeAsset[0].size -gt $MaximumBytes) {
        throw "Размер EXE превышает допустимый предел."
    }

    $expectedHash = $null
    if ($exeAsset[0].digest -match '^sha256:([0-9a-fA-F]{64})$') {
        $expectedHash = $Matches[1].ToLowerInvariant()
    }

    if (-not $expectedHash) {
        $checksumAsset = @($release.assets | Where-Object { $_.name -eq "SHA256SUMS.txt" } | Select-Object -First 1)
        if ($checksumAsset.Count -gt 0 -and $checksumAsset[0].browser_download_url) {
            $checksumUri = [Uri]$checksumAsset[0].browser_download_url
            if ($checksumUri.Scheme -eq "https" -and $checksumUri.Host -eq "github.com") {
                $checksumText = (Invoke-WebRequest -Uri $checksumUri.AbsoluteUri -Headers $Headers -UseBasicParsing).Content
                if ($checksumText -match '(?im)^\s*([0-9a-f]{64})\s+\*?FrameRAM\.exe\s*$') {
                    $expectedHash = $Matches[1].ToLowerInvariant()
                }
            }
        }
    }

    if (-not $expectedHash) {
        throw "GitHub не предоставил проверяемую SHA-256. Установка отменена."
    }

    Write-Host "Доступна версия: $latestVersion"
    Write-Host "SHA-256: $expectedHash"

    $TemporaryPath = Join-Path $InstallDirectory (".FrameRAM-{0}.update" -f [Guid]::NewGuid().ToString("N"))
    $probePath = Join-Path $InstallDirectory (".FrameRAM-write-test-{0}.tmp" -f [Guid]::NewGuid().ToString("N"))
    try {
        [IO.File]::WriteAllText($probePath, "write-test")
    }
    finally {
        Remove-Item -LiteralPath $probePath -Force -ErrorAction SilentlyContinue
    }

    Write-Step "Скачиваю обновление..."
    Invoke-WebRequest -Uri $downloadUrl -Headers $Headers -OutFile $TemporaryPath -UseBasicParsing
    $downloaded = Get-Item -LiteralPath $TemporaryPath
    if ($downloaded.Length -le 0 -or $downloaded.Length -gt $MaximumBytes) {
        throw "Загруженный файл имеет недопустимый размер."
    }

    $actualHash = (Get-FileHash -LiteralPath $TemporaryPath -Algorithm SHA256).Hash.ToLowerInvariant()
    if (-not [string]::Equals($actualHash, $expectedHash, [StringComparison]::OrdinalIgnoreCase)) {
        throw "SHA-256 не совпадает. Старая версия не изменена."
    }
    Write-Host "Проверка SHA-256 пройдена."

    $processes = @(Get-FrameRamProcesses $InstalledPath)
    if ($processes.Count -gt 0) {
        Write-Step "Закройте FrameRAM обычным способом (в том числе через меню в трее)."
        Write-Host "Скрипт продолжит работу автоматически после завершения приложения."
        $deadline = [DateTime]::UtcNow.AddMinutes(5)
        while ([DateTime]::UtcNow -lt $deadline) {
            $processes = @(Get-FrameRamProcesses $InstalledPath)
            if ($processes.Count -eq 0) { break }
            Start-Sleep -Seconds 1
        }
        if ($processes.Count -gt 0) {
            throw "FrameRAM всё ещё работает. Обновление не применено; закройте приложение и повторите запуск."
        }
    }

    Write-Step "Устанавливаю FrameRAM $latestVersion..."
    $BackupPath = "$InstalledPath.backup"
    if (Test-Path -LiteralPath $BackupPath) {
        $BackupPath = "$InstalledPath.backup-$(Get-Date -Format 'yyyyMMdd-HHmmss')"
    }

    Move-Item -LiteralPath $InstalledPath -Destination $BackupPath
    try {
        Move-Item -LiteralPath $TemporaryPath -Destination $InstalledPath
        $TemporaryPath = $null

        $NewProcess = Start-Process -FilePath $InstalledPath -WorkingDirectory $InstallDirectory -PassThru
        $startupDeadline = [DateTime]::UtcNow.AddSeconds(30)
        $windowReady = $false

        while ([DateTime]::UtcNow -lt $startupDeadline) {
            $NewProcess.Refresh()
            if ($NewProcess.HasExited) { break }
            if ($NewProcess.MainWindowHandle -ne [IntPtr]::Zero) {
                $windowReady = $true
                break
            }
            Start-Sleep -Milliseconds 250
        }

        if (-not $windowReady) {
            throw "Новая версия не создала главное окно за 30 секунд."
        }

        Remove-Item -LiteralPath $BackupPath -Force
        $BackupPath = $null
        Write-Host ""
        Write-Host "FrameRAM успешно обновлён до v$latestVersion." -ForegroundColor Green
    }
    catch {
        if ($NewProcess) {
            try {
                $NewProcess.Refresh()
                if (-not $NewProcess.HasExited) { $NewProcess.Kill() }
            }
            catch { }
        }

        if (Test-Path -LiteralPath $InstalledPath) {
            Remove-Item -LiteralPath $InstalledPath -Force -ErrorAction SilentlyContinue
        }
        if ($BackupPath -and (Test-Path -LiteralPath $BackupPath)) {
            Move-Item -LiteralPath $BackupPath -Destination $InstalledPath -Force
            $BackupPath = $null
        }
        throw
    }
}
catch {
    Write-Host ""
    Write-Host "ОШИБКА: $($_.Exception.Message)" -ForegroundColor Red
    if ($BackupPath -and (Test-Path -LiteralPath $BackupPath) -and
        $InstalledPath -and -not (Test-Path -LiteralPath $InstalledPath)) {
        Move-Item -LiteralPath $BackupPath -Destination $InstalledPath -Force
    }
    exit 1
}
finally {
    if ($TemporaryPath -and (Test-Path -LiteralPath $TemporaryPath)) {
        Remove-Item -LiteralPath $TemporaryPath -Force -ErrorAction SilentlyContinue
    }
}
