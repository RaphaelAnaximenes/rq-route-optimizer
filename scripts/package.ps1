<# Publica a interface e a CLI (win-x64, sem precisar de .NET instalado) e compila o instalador.
   Não assina os arquivos: não há certificado. #>
param([string]$Dotnet, [string]$Iscc, [switch]$SkipInstaller)
. "$PSScriptRoot\common.ps1"
$exe = Initialize-Dotnet $Dotnet
$dist = Join-Path $Root 'dist'; $portable = Join-Path $dist 'portable'; $staging = Join-Path $Root 'artifacts\publish'
# Só pastas geradas por este script são limpas.
foreach ($d in $portable, $staging) { if (Test-Path -LiteralPath $d) { Remove-Item -LiteralPath $d -Recurse -Force } }
New-Item -ItemType Directory -Force $portable, "$portable\licencas" | Out-Null
$n = 40
foreach ($p in 'App', 'Cli') {
    Invoke-Step "$n-publicar-$($p.ToLower())" $exe @('publish', "src\RQRouteOptimizer.$p\RQRouteOptimizer.$p.csproj", '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-p:PublishSingleFile=true', '-p:PublishTrimmed=false',
        '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=true', '-p:DebugType=none', '-p:DebugSymbols=false', '-o', "$staging\$p")
    $n++
}
Copy-Item "$staging\App\RQRouteOptimizer.exe", "$staging\Cli\RQRouteOptimizer.Cli.exe", "$Root\installer\RQ-Session.cmd" $portable
$extra = Get-ChildItem "$staging\App", "$staging\Cli" -File | Where-Object Name -notin 'RQRouteOptimizer.exe', 'RQRouteOptimizer.Cli.exe', 'RQ-Session.cmd'
if ($extra) { throw "Arquivos inesperados na publicação: $($extra.Name -join ', ')" }
# Na pasta portátil não há "docs": os links do LEIA-ME apontam para o que vai junto.
$readme = [IO.File]::ReadAllText("$Root\README.md").Replace('[docs/BUILD_REPORT.md](docs/BUILD_REPORT.md)', '`docs/BUILD_REPORT.md`, no pacote completo').Replace('[docs/LIMITATIONS.md](docs/LIMITATIONS.md)', '[LIMITACOES.md](LIMITACOES.md)')
$readme = ($readme -replace '(?m)^!\[[^\]]*\]\(docs/telas/[^)]*\)\r?\n\r?\n', '').Replace('[os resultados](docs/RESULTADOS.md)', '`docs/RESULTADOS.md`, no código-fonte')
if ($readme -match '\]\(docs/') { throw 'O LEIA-ME portátil tem link para docs.' }
[IO.File]::WriteAllText("$portable\LEIA-ME.md", $readme)
Copy-Item "$Root\docs\LIMITATIONS.md" "$portable\LIMITACOES.md"
Copy-Item "$Root\src\RQRouteOptimizer.App\Assets\NOTICE-mapa.txt" "$portable\licencas"
Copy-Item "$env:DOTNET_ROOT\LICENSE.txt" "$portable\licencas\dotnet-LICENSE.txt"
Copy-Item "$env:DOTNET_ROOT\ThirdPartyNotices.txt" "$portable\licencas\dotnet-ThirdPartyNotices.txt"

if (-not $SkipInstaller) {
    $compiler = Find-Tool $Iscc 'RQ_ISCC' @('.tools\innosetup\ISCC.exe') 'ISCC.exe' 'Inno Setup 6 não encontrado. Baixe em https://jrsoftware.org/isdl.php, informe -Iscc ou use -SkipInstaller.'
    [xml]$props = Get-Content "$Root\Directory.Build.props"
    $version = "/DVersao=$($props.Project.PropertyGroup.Version)"
    Invoke-Step '50-instalador' $compiler @('/Qp', $version, 'installer\RQRouteOptimizer.iss')
    # Mesma lógica, sem Registro nem atalhos do usuário: serve para testar neste PC sem alterar o sistema.
    Invoke-Step '51-instalador-de-teste' $compiler @('/Qp', $version, '/DTesteIsolado', 'installer\RQRouteOptimizer.iss')
}
$sums = Get-ChildItem $dist -Recurse -File | Where-Object Name -ne 'SHA256SUMS.txt' | Sort-Object FullName | ForEach-Object { "{0}  {1}" -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.FullName.Substring($dist.Length + 1).Replace('\', '/') }
[IO.File]::WriteAllLines("$dist\SHA256SUMS.txt", [string[]]$sums)
Get-ChildItem $dist -Recurse -File | Where-Object Length -gt 1MB | ForEach-Object { Write-Host ("       {0}  {1:n1} MB" -f $_.FullName.Substring($dist.Length + 1), ($_.Length / 1MB)) }
