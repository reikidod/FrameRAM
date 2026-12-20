<#
.SYNOPSIS
    Сборка и публикация FrameRAM.
.EXAMPLE
    .\build.ps1
    .\build.ps1 -Configuration Release -Publish
    .\build.ps1 -Publish -Render C:\Temp\ramtune-render
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',

    [switch]$Publish,

    [string]$OutputDir = (Join-Path $PSScriptRoot 'dist'),

    [string]$Render,

    [string]$SelfTestLog,

    [string]$SelfTestHog
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$project = Join-Path $root 'src\RamTune\RamTune.csproj'

if ($Publish) {
    & dotnet publish $project -c $Configuration -r win-x64 --self-contained true -p:PublishSingleFile=true -o $OutputDir
} else {
    & dotnet build $project -c $Configuration
}
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$exe = if ($Publish) { Join-Path $OutputDir 'FrameRAM.exe' } else { Join-Path $root "src\RamTune\bin\$Configuration\net10.0-windows\win-x64\FrameRAM.exe" }
if (-not (Test-Path $exe)) {
    Write-Error "Не найден $exe"
    exit 1
}

if ($Render) {
    $dir = [System.IO.Path]::GetFullPath($Render)
    if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
    $p = Start-Process -FilePath $exe -ArgumentList '--render', $dir -PassThru
    if (-not $p.WaitForExit(60000)) {
        $p.Kill()
        Write-Error 'Режим --render не завершился за 60 секунд'
        exit 1
    }
    Write-Host "Render завершён (код $($p.ExitCode)): $dir"
    Get-ChildItem $dir -ErrorAction SilentlyContinue | Select-Object Name, Length | Format-Table -AutoSize
}

if ($SelfTestLog) {
    $argsList = @('--selftest', [System.IO.Path]::GetFullPath($SelfTestLog))
    if ($SelfTestHog) { $argsList += [System.IO.Path]::GetFullPath($SelfTestHog) }
    $p = Start-Process -FilePath $exe -ArgumentList $argsList -PassThru
    if (-not $p.WaitForExit(60000)) {
        $p.Kill()
        Write-Error 'Режим --selftest не завершился за 60 секунд'
        exit 1
    }
    Write-Host "Self-test завершён (код $($p.ExitCode)):"
    Get-Content ([System.IO.Path]::GetFullPath($SelfTestLog)) -Raw -Encoding UTF8
}
