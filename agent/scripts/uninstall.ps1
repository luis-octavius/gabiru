param(
    [string]$InstallDir = "C:\Program Files\Gabiru",
    [string]$DataDir = "C:\ProgramData\Gabiru",
    [string]$ServiceName = "GabiruAgent",
    [int]$Port = 5874,
    [switch]$PurgeData
)

$ErrorActionPreference = "Stop"

$currentPrincipal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $currentPrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Error "Este script precisa ser executado como Administrador."
    exit 1
}

$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($existing) {
    if ($existing.Status -ne "Stopped") {
        Stop-Service -Name $ServiceName -Force
        $existing.WaitForStatus("Stopped", [TimeSpan]::FromSeconds(15))
    }
    sc.exe delete $ServiceName | Out-Null
    Write-Host "Servico $ServiceName removido."
}

$fwRuleName = "GabiruAgent-TCP-$Port"
if (Get-NetFirewallRule -DisplayName $fwRuleName -ErrorAction SilentlyContinue) {
    Remove-NetFirewallRule -DisplayName $fwRuleName
    Write-Host "Regra de firewall $fwRuleName removida."
}

if (Test-Path $InstallDir) {
    Remove-Item -Path $InstallDir -Recurse -Force
    Write-Host "Diretorio $InstallDir removido."
}

if ($PurgeData -and (Test-Path $DataDir)) {
    Remove-Item -Path $DataDir -Recurse -Force
    Write-Host "Dados em $DataDir removidos."
}
