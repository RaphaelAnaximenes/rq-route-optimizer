<# Restaura, compila, testa e empacota o RQ Route Optimizer.
   Uso: powershell -NoProfile -File .\build.ps1 [-Dotnet caminho] [-Iscc caminho] [-SkipTests] [-SkipInstaller]
   Não precisa de administrador. Não altera rede, Registro nem jogo. #>
param([string]$Dotnet, [string]$Iscc, [switch]$SkipTests, [switch]$SkipInstaller)
. "$PSScriptRoot\scripts\common.ps1"
$exe = Initialize-Dotnet $Dotnet
Invoke-Step '00-dotnet-info' $exe @('--info')
Invoke-Step '10-restaurar' $exe @('restore', 'RQRouteOptimizer.slnx')
Invoke-Step '20-compilar' $exe @('build', 'RQRouteOptimizer.slnx', '-c', 'Release', '--no-restore', '--no-incremental')
if (-not $SkipTests) { & "$PSScriptRoot\scripts\test.ps1" -Dotnet $exe }
& "$PSScriptRoot\scripts\package.ps1" -Dotnet $exe -Iscc $Iscc -SkipInstaller:$SkipInstaller
Write-Host "Pronto. Resultado em $Root\dist e logs em $Logs"
