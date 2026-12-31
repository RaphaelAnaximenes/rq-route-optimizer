<# Grava um diagnóstico somente leitura, sem IPs nem nomes pessoais. Confira o arquivo antes de enviar. #>
param([string]$Pasta = [Environment]::GetFolderPath('Desktop'), [string]$Cli)
. "$PSScriptRoot\common.ps1"
$exe = Find-Tool $Cli 'RQ_CLI' @('dist\portable\RQRouteOptimizer.Cli.exe') 'RQRouteOptimizer.Cli.exe' 'CLI não encontrada. Informe -Cli com o caminho de RQRouteOptimizer.Cli.exe.'
& $exe diagnostics --read-only --output (Resolve-Path -LiteralPath $Pasta).Path --support
exit $LASTEXITCODE
