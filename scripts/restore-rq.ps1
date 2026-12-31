<# Restaura só o que o RQ registrou como alterado e ainda pendente. Pergunta antes de cada sessão. #>
param([string]$Cli)
. "$PSScriptRoot\common.ps1"
$exe = Find-Tool $Cli 'RQ_CLI' @('dist\portable\RQRouteOptimizer.Cli.exe') 'RQRouteOptimizer.Cli.exe' 'CLI não encontrada. Informe -Cli com o caminho de RQRouteOptimizer.Cli.exe.'
& $exe recover --all
exit $LASTEXITCODE
