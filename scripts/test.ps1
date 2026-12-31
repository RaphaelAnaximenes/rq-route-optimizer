<# Executa todos os testes. As partes são independentes e rodam em paralelo, em duas levas.
   Usa só jogo falso, loopback e pastas temporárias. Não acessa o servidor do jogo. #>
param([string]$Dotnet)
. "$PSScriptRoot\common.ps1"
$exe = Initialize-Dotnet $Dotnet
$parts = [ordered]@{
    '30-teste-core'        = @('Core.Tests', '')
    '31-teste-windows'     = @('Windows.Tests', 'FullyQualifiedName!~E2E&FullyQualifiedName!~CliContract')
    '32-teste-sessao-e2e'  = @('Windows.Tests', 'FullyQualifiedName~E2E|FullyQualifiedName~CliContract')
    '33-teste-ui-fluxo'    = @('App.Tests', 'FullyQualifiedName~ViewModelTests')
    '34-teste-ui-telas'    = @('App.Tests', 'FullyQualifiedName~RenderTests')
}
# Duas levas: os testes medem tempos reais, e carga demais no PC mudaria o resultado.
$failed = @()
foreach ($wave in @('30-teste-core', '31-teste-windows', '34-teste-ui-telas'), @('32-teste-sessao-e2e', '33-teste-ui-fluxo')) {
    $runs = foreach ($k in $wave) {
        $a = @('test', "tests\RQRouteOptimizer.$($parts[$k][0])", '-c', 'Release', '--no-build', '--logger', 'console;verbosity=normal')
        if ($parts[$k][1]) { $a += @('--filter', $parts[$k][1]) }
        Start-Logged $k $exe $a
    }
    $failed += @($runs | Where-Object { (Complete-Logged $_) -ne 0 } | ForEach-Object Name)
}
if ($failed.Count) { throw "Testes com falha: $($failed -join ', '). Logs em $Logs" }
