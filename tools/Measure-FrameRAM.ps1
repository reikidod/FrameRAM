param(
    [ValidateRange(10, 3600)]
    [int]$DurationSeconds = 60,

    [ValidateRange(1, 10)]
    [int]$SampleIntervalSeconds = 1,

    [string]$CsvPath = ""
)

if ([string]::IsNullOrWhiteSpace($CsvPath)) {
    $CsvPath = Join-Path $PWD ("FrameRAM-performance-{0}.csv" -f (Get-Date -Format "yyyyMMdd-HHmmss"))
}

$ErrorActionPreference = "Stop"
$processorCount = [Math]::Max(1, [Environment]::ProcessorCount)
$samples = [System.Collections.Generic.List[object]]::new()
$startedAt = [DateTime]::UtcNow
$deadline = $startedAt.AddSeconds($DurationSeconds)
$previousCpu = $null
$previousTime = $null

Write-Host "FrameRAM performance sampler" -ForegroundColor Cyan
Write-Host "Duration: $DurationSeconds sec; interval: $SampleIntervalSeconds sec"
Write-Host "Close other FrameRAM copies before measuring."
Write-Host ""

while ([DateTime]::UtcNow -lt $deadline) {
    $process = Get-Process -Name "FrameRAM" -ErrorAction SilentlyContinue |
        Sort-Object StartTime |
        Select-Object -First 1

    if (-not $process) {
        Write-Warning "FrameRAM.exe is not running. Waiting..."
        Start-Sleep -Seconds $SampleIntervalSeconds
        continue
    }

    $now = [DateTime]::UtcNow
    $cpuSeconds = $process.CPU
    $cpuPercent = 0.0

    if ($null -ne $previousCpu -and $null -ne $previousTime) {
        $elapsed = ($now - $previousTime).TotalSeconds
        if ($elapsed -gt 0) {
            $cpuPercent = [Math]::Max(0, (($cpuSeconds - $previousCpu) / $elapsed) * 100.0 / $processorCount)
        }
    }

    $samples.Add([pscustomobject]@{
        Timestamp = $now.ToString("o")
        CpuPercent = [Math]::Round($cpuPercent, 3)
        PrivateMemoryMB = [Math]::Round($process.PrivateMemorySize64 / 1MB, 2)
        WorkingSetMB = [Math]::Round($process.WorkingSet64 / 1MB, 2)
        Threads = $process.Threads.Count
        Handles = $process.HandleCount
    })

    $previousCpu = $cpuSeconds
    $previousTime = $now
    Start-Sleep -Seconds $SampleIntervalSeconds
}

if ($samples.Count -eq 0) {
    throw "No FrameRAM samples were collected. Start FrameRAM and run the script again."
}

$samples | Export-Csv -LiteralPath $CsvPath -NoTypeInformation -Encoding UTF8
$avgCpu = ($samples | Measure-Object -Property CpuPercent -Average).Average
$maxCpu = ($samples | Measure-Object -Property CpuPercent -Maximum).Maximum
$avgPrivate = ($samples | Measure-Object -Property PrivateMemoryMB -Average).Average
$maxPrivate = ($samples | Measure-Object -Property PrivateMemoryMB -Maximum).Maximum
$avgWorkingSet = ($samples | Measure-Object -Property WorkingSetMB -Average).Average

Write-Host ""
Write-Host "Samples: $($samples.Count)" -ForegroundColor Green
Write-Host ("Average CPU: {0:N3}% | Peak CPU: {1:N3}%" -f $avgCpu, $maxCpu)
Write-Host ("Average Private Bytes: {0:N2} MB | Peak: {1:N2} MB" -f $avgPrivate, $maxPrivate)
Write-Host ("Average Working Set: {0:N2} MB" -f $avgWorkingSet)
Write-Host "CSV: $CsvPath" -ForegroundColor Cyan
