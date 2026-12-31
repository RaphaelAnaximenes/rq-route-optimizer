# Funções comuns. Nenhuma pede administrador, altera a rede, o Registro ou a política do PowerShell.
$ErrorActionPreference = 'Stop'
$Root = Split-Path $PSScriptRoot -Parent
$Logs = Join-Path $Root 'artifacts\logs'
New-Item -ItemType Directory -Force $Logs | Out-Null

function Find-Tool([string]$Given, [string]$Variable, [string[]]$Relative, [string]$Command, [string]$Help) {
    $list = @($Given, [Environment]::GetEnvironmentVariable($Variable))
    foreach ($r in $Relative) { $list += Join-Path $Root $r; $list += Join-Path (Split-Path $Root -Parent) $r }
    foreach ($p in $list) { if ($p -and (Test-Path -LiteralPath $p -PathType Leaf)) { return (Resolve-Path -LiteralPath $p).Path } }
    $c = Get-Command $Command -ErrorAction SilentlyContinue
    if ($c) { return $c.Source }
    throw $Help
}

function Initialize-Dotnet([string]$Given) {
    $exe = Find-Tool $Given 'RQ_DOTNET' @('.tools\dotnet\dotnet.exe') 'dotnet.exe' 'SDK do .NET 10 não encontrado. Baixe em https://dotnet.microsoft.com/download/dotnet/10.0 ou informe -Dotnet.'
    $env:DOTNET_ROOT = Split-Path $exe -Parent
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'
    $tools = Split-Path $env:DOTNET_ROOT -Parent
    if ((Split-Path $tools -Leaf) -eq '.tools') { $env:NUGET_PACKAGES = Join-Path $tools 'nuget'; $env:DOTNET_CLI_HOME = $tools }
    return $exe
}

# Troca a pasta do usuário por um marcador, para o log poder ser compartilhado.
function Protect-Log([string]$Path) {
    $t = [IO.File]::ReadAllText($Path)
    foreach ($p in @($env:USERPROFILE, $env:USERPROFILE.Replace('\', '/'))) { $t = $t -replace [regex]::Escape($p), '%USERPROFILE%' }
    [IO.File]::WriteAllText($Path, $t, (New-Object Text.UTF8Encoding $true))
}

function ConvertTo-Argument([string]$a) { if ($a -match '[\s;]') { '"' + $a.TrimEnd('\') + '"' } else { $a } }

function Start-Logged([string]$Name, [string]$Exe, [string[]]$Arguments) {
    $line = ($Arguments | ForEach-Object { ConvertTo-Argument $_ }) -join ' '
    $p = Start-Process -FilePath $Exe -ArgumentList $line -WorkingDirectory $Root -NoNewWindow -PassThru -RedirectStandardOutput "$Logs\$Name.out" -RedirectStandardError "$Logs\$Name.err"
    $null = $p.Handle
    [pscustomobject]@{ Name = $Name; Line = "$(Split-Path $Exe -Leaf) $line"; Process = $p; Started = Get-Date }
}

function Complete-Logged($Run) {
    $Run.Process.WaitForExit(); $code = $Run.Process.ExitCode; $log = "$Logs\$($Run.Name).log"
    $utf8 = New-Object Text.UTF8Encoding $false
    $out = [IO.File]::ReadAllText("$Logs\$($Run.Name).out", $utf8); $err = [IO.File]::ReadAllText("$Logs\$($Run.Name).err", $utf8)
    $seconds = [math]::Round(($Run.Process.ExitTime - $Run.Process.StartTime).TotalSeconds, 1)
    [IO.File]::WriteAllText($log, "> $($Run.Line)`r`n$out$err`r`nExit code: $code  Duração: $seconds s  Início: $($Run.Started.ToString('yyyy-MM-ddTHH:mm:sszzz'))`r`n")
    Remove-Item -LiteralPath "$Logs\$($Run.Name).out", "$Logs\$($Run.Name).err"
    Protect-Log $log
    Write-Host ("[{0}] {1} ({2} s, código {3})" -f $(if ($code) { 'FALHOU' } else { ' OK ' }), $Run.Name, $seconds, $code)
    return $code
}

function Invoke-Step([string]$Name, [string]$Exe, [string[]]$Arguments) {
    $code = Complete-Logged (Start-Logged $Name $Exe $Arguments)
    if ($code -ne 0) { Get-Content -LiteralPath "$Logs\$Name.log" -Tail 40 | Write-Host; throw "$Name falhou com código $code. Log: $Logs\$Name.log" }
}
