param(
    [string]$SourceDir = "$PSScriptRoot\..\Gabiru.Service\bin\Release\net8.0\win-x64\publish",
    [string]$UiSourceDir = "$PSScriptRoot\..\Gabiru.UI\bin\Release\net8.0\win-x64\publish",
    [string]$InstallDir = "C:\Program Files\Gabiru",
    [string]$DataDir = "C:\ProgramData\Gabiru",
    [string]$ServiceName = "GabiruAgent",
    [int]$Port = 5874
)

$ErrorActionPreference = "Stop"

$currentPrincipal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $currentPrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Error "Este script precisa ser executado como Administrador."
    exit 1
}

if (-not (Test-Path $SourceDir)) {
    Write-Error "Diretorio de origem nao encontrado: $SourceDir. Execute 'dotnet publish -c Release -r win-x64 --self-contained' primeiro."
    exit 1
}

$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($existing) {
    Write-Host "Parando servico existente $ServiceName..."
    if ($existing.Status -ne "Stopped") {
        Stop-Service -Name $ServiceName -Force
        $existing.WaitForStatus("Stopped", [TimeSpan]::FromSeconds(15))
    }
    sc.exe delete $ServiceName | Out-Null
    Start-Sleep -Seconds 2
}

New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
Copy-Item -Path "$SourceDir\*" -Destination $InstallDir -Recurse -Force

if (Test-Path $UiSourceDir) {
    Copy-Item -Path "$UiSourceDir\*" -Destination $InstallDir -Recurse -Force
    Write-Host "Gabiru.UI copiado para $InstallDir."
}

New-Item -ItemType Directory -Path $DataDir -Force | Out-Null
$dataItem = Get-Item -Path $DataDir -Force
$dataItem.Attributes = $dataItem.Attributes -bor [System.IO.FileAttributes]::Hidden

$configPath = Join-Path $DataDir "config.json"
if (-not (Test-Path $configPath)) {
    $bytes = New-Object byte[] 32
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $rng.GetBytes($bytes)
    $rng.Dispose()
    $token = ($bytes | ForEach-Object { $_.ToString("x2") }) -join ""

    $configObj = [ordered]@{
        listenUrl = "http://0.0.0.0:$Port"
        token = $token
        dataDir = $DataDir
        lockPollIntervalMs = 1500
        lockMode = "session"
    }
    $configObj | ConvertTo-Json -Depth 4 | Set-Content -Path $configPath -Encoding UTF8

    Write-Host ""
    Write-Host "==========================================================" -ForegroundColor Cyan
    Write-Host "Token gerado (salve para configurar a CLI no PC Pai):" -ForegroundColor Yellow
    Write-Host "  $token" -ForegroundColor Green
    Write-Host "==========================================================" -ForegroundColor Cyan
    Write-Host ""
} else {
    Write-Host "config.json ja existe em $configPath; mantendo token atual."
}

$exePath = Join-Path $InstallDir "Gabiru.Service.exe"
if (-not (Test-Path $exePath)) {
    Write-Error "Executavel nao encontrado em $exePath"
    exit 1
}

$binPath = "`"$exePath`" --service"
sc.exe create $ServiceName binPath= $binPath start= auto DisplayName= "Gabiru Background Agent" | Out-Null
sc.exe description $ServiceName "Servico de gerenciamento e seguranca do sistema." | Out-Null
sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/5000/restart/5000 | Out-Null

$fwRuleName = "GabiruAgent-TCP-$Port"
if (-not (Get-NetFirewallRule -DisplayName $fwRuleName -ErrorAction SilentlyContinue)) {
    New-NetFirewallRule -DisplayName $fwRuleName -Direction Inbound -Protocol TCP -LocalPort $Port -Action Allow | Out-Null
}

Start-Service -Name $ServiceName
Write-Host "Servico $ServiceName instalado e iniciado na porta $Port." -ForegroundColor Green
