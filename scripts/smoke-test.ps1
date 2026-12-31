<# Prova os executáveis e o instalador já gerados, como um usuário usaria.
   - Dados, instalação e jogo falso ficam em artifacts\prova. Nada vai para o Registro, o menu Iniciar ou a área de trabalho.
   - DOTNET_ROOT é removido: os executáveis precisam funcionar sem o SDK.
   - Usa o instalador "TESTE-ISOLADO", que tem a mesma lógica do instalador final. #>
param([string]$Dotnet)
. "$PSScriptRoot\common.ps1"
$exe = Initialize-Dotnet $Dotnet
$proof = Join-Path $Root 'artifacts\prova'; $shots = Join-Path $Root 'artifacts\telas'
if (Test-Path -LiteralPath $proof) { Remove-Item -LiteralPath $proof -Recurse -Force }
New-Item -ItemType Directory -Force $proof, $shots | Out-Null
Invoke-Step '60-jogo-falso' $exe @('publish', 'tests\MockGame\MockGame.csproj', '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-p:PublishSingleFile=true', '-o', 'artifacts\publish\Mock')
Remove-Item Env:DOTNET_ROOT
$env:PATH = ($env:PATH -split ';' | Where-Object { $_ -notmatch '\.tools' }) -join ';'
$data = "$proof\dados"; $env:RQ_DATA_ROOT = $data
$results = New-Object Collections.Generic.List[string]
function Check([string]$What, [bool]$Ok, [string]$Detail = '') { $results.Add(("[{0}] {1}{2}" -f $(if ($Ok) { ' OK ' } else { 'FALHOU' }), $What, $(if ($Detail) { " ($Detail)" }))); Write-Host $results[-1] }

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System; using System.Drawing; using System.Runtime.InteropServices; using System.Text; using System.Collections.Generic;
public static class Win {
  delegate bool P(IntPtr h, IntPtr l); [StructLayout(LayoutKind.Sequential)] public struct R { public int L, T, Rt, B; }
  [DllImport("user32.dll")] static extern bool EnumWindows(P p, IntPtr l); [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h); [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out R r); [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f);
  [DllImport("user32.dll")] static extern bool SetProcessDPIAware(); static Win() { SetProcessDPIAware(); }
  public static IntPtr Find(string part) { var f = IntPtr.Zero; EnumWindows((h, l) => { if (!IsWindowVisible(h)) return true; var s = new StringBuilder(300); GetWindowText(h, s, 300); if (s.ToString().IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0) { f = h; return false; } return true; }, IntPtr.Zero); return f; }
  // Lê só a própria janela, mesmo coberta; não captura o resto da tela.
  public static void Shot(IntPtr h, string file) { R r; GetWindowRect(h, out r); using (var b = new Bitmap(r.Rt - r.L, r.B - r.T)) { using (var g = Graphics.FromImage(b)) { var dc = g.GetHdc(); PrintWindow(h, dc, 2); g.ReleaseHdc(dc); } b.Save(file, System.Drawing.Imaging.ImageFormat.Png); } }
}
'@
function Wait-For([scriptblock]$Test, [int]$Seconds = 30) { $w = [Diagnostics.Stopwatch]::StartNew(); while ($w.Elapsed.TotalSeconds -lt $Seconds) { $v = & $Test; if ($v) { return $v }; Start-Sleep -Milliseconds 150 }; return $null }
function Get-Gui { @(Get-Process RQRouteOptimizer -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($proof, 'OrdinalIgnoreCase') }) }
function Find-Button($Process, [string]$Name) {
    $Process.Refresh(); if ($Process.HasExited -or $Process.MainWindowHandle -eq 0) { return $null }
    $w = [Windows.Automation.AutomationElement]::FromHandle($Process.MainWindowHandle)
    $c = New-Object Windows.Automation.AndCondition((New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $Name)), (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::IsEnabledProperty, $true)), (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Button)))
    $w.FindFirst('Descendants', $c)
}
function Push-Button($Process, [string]$Name, [int]$Seconds = 30) { $b = Wait-For { Find-Button $Process $Name } $Seconds; if (-not $b) { throw "Botão não encontrado: $Name" }; $b.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
function Invoke-Exe([string]$Path, [string]$Arguments) { $p = Start-Process $Path $Arguments -PassThru -WindowStyle Hidden; $null = $p.Handle; if (-not $p.WaitForExit(90000)) { $p.Kill(); return -1 }; $p.ExitCode }

$gui = $null
try {
    # --- instalador ---
    $setup = Join-Path $Root 'artifacts\instalador-teste\TESTE-ISOLADO-nao-distribuir.exe'
    $app = "$proof\Instalação com espaço & ção\RQ"
    $silent = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CURRENTUSER /DIR=`"$app`" /TASKS=`"launcher,jogar`""
    $code = Invoke-Exe $setup "$silent /LOG=`"$proof\instalar.log`""
    $portable = Join-Path $Root 'dist\portable'
    $same = -not (Get-ChildItem $portable -Recurse -File | Where-Object { $t = Join-Path $app $_.FullName.Substring($portable.Length + 1); -not (Test-Path -LiteralPath $t) -or (Get-FileHash -LiteralPath $t).Hash -ne (Get-FileHash -LiteralPath $_.FullName).Hash })
    Check 'Instala em pasta com espaço, acento e &' (($code -eq 0) -and $same) "código $code, arquivos idênticos aos de dist\portable: $same"
    $shell = New-Object -ComObject WScript.Shell
    $links = @(Get-ChildItem -LiteralPath "$app\atalhos-teste" -Recurse -Filter *.lnk); $play = $links | Where-Object { $_.Directory.Name -eq 'mesa' -and $_.Name -eq 'Jogar com RQ.lnk' }
    Check 'Cria os atalhos RQ Launcher e Jogar com RQ' (($links.Count -eq 4) -and ($shell.CreateShortcut($play.FullName).Arguments -eq '--play'))
    $cli = "$app\RQRouteOptimizer.Cli.exe"
    $v = (& $cli --version) | Out-String
    Check 'CLI roda sem .NET instalado para ela' ($v.Trim() -match '^0\.3\.0') $v.Trim()
    & $cli diagnostics --read-only --output $proof --support | Out-Null
    Check 'CLI grava diagnóstico somente leitura' ($LASTEXITCODE -eq 0)

    # --- primeira abertura ---
    $gui = Start-Process "$app\RQRouteOptimizer.exe" -PassThru
    $later = Wait-For { Find-Button $gui 'Configurar depois' } 40
    Check 'Primeira abertura mostra o assistente e nada mais' ([bool]$later -and -not (Test-Path -LiteralPath "$data\history\sessions"))
    if ($later) { [Win]::Shot($gui.MainWindowHandle, "$shots\01-primeira-abertura.png"); $later.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep -Milliseconds 700; [Win]::Shot($gui.MainWindowHandle, "$shots\02-launcher-sem-dados.png") }
    $gui.CloseMainWindow() | Out-Null
    Check 'Fecha sem sessão ativa' ($gui.WaitForExit(10000))

    # --- jogar pelo atalho, com CMD ---
    $game = "$proof\Jogo Ação"; New-Item -ItemType Directory $game | Out-Null
    Copy-Item "$Root\artifacts\publish\Mock\MockGame.exe" "$game\Launcher Fictício.exe"; Copy-Item "$Root\artifacts\publish\Mock\MockGame.exe" "$game\rqmock.exe"
    [IO.File]::WriteAllText("$game\mock.txt", '800;9000;1')
    New-Item -ItemType Directory -Force $data | Out-Null
    $settings = @{ schemaVersion = 1; launcher = @{ kind = 'Executable'; location = "$game\Launcher Fictício.exe"; confirmedAtUtc = (Get-Date).ToUniversalTime().ToString('o') }; gameProcess = @{ name = 'rqmock.exe'; fullPath = "$game\rqmock.exe" }; showCmd = $true; autoExportReport = $true }
    [IO.File]::WriteAllText("$data\settings.json", ($settings | ConvertTo-Json -Depth 5), (New-Object Text.UTF8Encoding $false))
    Start-Process $play.FullName
    $gui = Wait-For { Get-Gui | Select-Object -First 1 } 20; $null = $gui.Handle
    $open = Wait-For { Find-Button $gui 'Abrir launcher oficial' } 40
    $cmd = Wait-For { $h = [Win]::Find('RQ Route Optimizer - sessao'); if ($h -ne [IntPtr]::Zero) { $h } } 10
    Check 'Atalho Jogar com RQ inicia a pré-verificação e pede confirmação' ([bool]$open)
    Check 'CMD real abre junto' ([bool]$cmd)
    # O segundo processo precisa aparecer, repassar o pedido e sair sozinho, sem abrir janela.
    Start-Process $play.FullName; $first = $gui.Id
    $script:extraWindow = $false; $second = Wait-For { Get-Gui | Where-Object Id -ne $first | Select-Object -First 1 } 15
    $left = Wait-For { $o = @(Get-Gui | Where-Object Id -ne $first); if ($o | Where-Object { $_.MainWindowHandle -ne 0 -and $_.MainWindowTitle -like 'RQ Route*' }) { $script:extraWindow = $true }; $o.Count -eq 0 } 30
    Start-Sleep -Seconds 1
    Check 'Segundo clique não cria outra janela nem outra sessão' ([bool]$second -and [bool]$left -and -not $script:extraWindow -and (@(Get-Gui).Count -eq 1) -and (@(Get-ChildItem -LiteralPath "$data\history\sessions" -Directory).Count -eq 1)) "segundo processo visto: $([bool]$second), saiu sozinho: $([bool]$left)"
    [Win]::Shot($gui.MainWindowHandle, "$shots\03-confirmacao.png")
    Push-Button $gui 'Abrir launcher oficial'
    $running = Wait-For { Get-Process rqmock -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq "$game\rqmock.exe" } } 20
    Start-Sleep -Seconds 3
    [Win]::Shot($gui.MainWindowHandle, "$shots\04-sessao-em-andamento.png"); if ($cmd) { [Win]::Shot($cmd, "$shots\05-cmd.png") }
    $openBy = Get-Content -LiteralPath "$game\launcher-abriu.txt" -Encoding UTF8
    Check 'Launcher abre sem administrador e na própria pasta' ([bool]$running -and ($openBy[0] -eq $game) -and ($openBy[1] -eq 'False')) "elevado: $($openBy[1])"
    $again = Wait-For { Find-Button $gui 'Executar pré-verificação' } 30
    if (-not $again) { $again = Wait-For { Find-Button $gui 'Preparar e jogar' } 5 }
    $session = Get-ChildItem -LiteralPath "$data\history\sessions" -Directory | Select-Object -First 1
    $log = [IO.File]::ReadAllText("$($session.FullName)\console.log"); $report = Get-ChildItem -LiteralPath "$data\relatorios" -File -ErrorAction SilentlyContinue
    Check 'Sessão termina quando o jogo fecha e grava log e relatório' ([bool]$again -and $log.Length -gt 200 -and @($report).Count -ge 2)
    [Win]::Shot($gui.MainWindowHandle, "$shots\06-sessao-encerrada.png")
    $gui.CloseMainWindow() | Out-Null; $null = $gui.WaitForExit(10000)

    # --- atualização e desinstalação ---
    $before = (Get-FileHash -LiteralPath "$data\settings.json").Hash
    $code = Invoke-Exe $setup "$silent /LOG=`"$proof\atualizar.log`""
    Check 'Instalar por cima preserva configurações e histórico' (($code -eq 0) -and ((Get-FileHash -LiteralPath "$data\settings.json").Hash -eq $before) -and (Test-Path -LiteralPath $session.FullName))
    $id = [guid]::NewGuid(); $now = (Get-Date).ToUniversalTime().ToString('o'); New-Item -ItemType Directory -Force "$data\recovery" | Out-Null
    $journal = @{ schemaVersion = 1; sessionId = "$id"; createdAtUtc = $now; entries = @(@{ id = "$([guid]::NewGuid())"; resourceType = 'process-priority'; resourceId = '999999:1'; description = 'Prioridade do jogo'; before = 'Normal'; expected = 'AboveNormal'; status = 'Applied'; preparedAtUtc = $now; updatedAtUtc = $now }) }
    [IO.File]::WriteAllText("$data\recovery\$id.json", ($journal | ConvertTo-Json -Depth 5), (New-Object Text.UTF8Encoding $false))
    & $cli recover --check | Out-Null; $pending = $LASTEXITCODE
    $un = "$app\unins000.exe"; $code = Invoke-Exe $un '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'; Start-Sleep -Seconds 1
    Check 'Desinstalar com restauração pendente é recusado e preserva tudo' (($pending -eq 5) -and (Test-Path -LiteralPath $cli) -and (Test-Path -LiteralPath "$data\recovery\$id.json")) "check $pending, desinstalador $code"
    & $cli recover --all --yes | Out-Null; $fixed = $LASTEXITCODE
    $code = Invoke-Exe $un '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'; $gone = Wait-For { -not (Test-Path -LiteralPath $cli) } 20
    Check 'Depois de restaurar, desinstala e mantém os dados' (($fixed -eq 0) -and [bool]$gone -and (Test-Path -LiteralPath "$data\settings.json") -and (Test-Path -LiteralPath "$game\rqmock.exe")) "restauração $fixed, desinstalador $code"
}
finally {
    # Encerra só o que esta prova abriu.
    Get-Gui | Stop-Process -Force
    Get-Process rqmock, 'RQRouteOptimizer.Cli' -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($proof, 'OrdinalIgnoreCase') } | Stop-Process -Force
    $file = "$Logs\61-prova-executaveis.log"
    [IO.File]::WriteAllLines($file, [string[]](@("> scripts\smoke-test.ps1  $(Get-Date -Format 'yyyy-MM-ddTHH:mm:sszzz')") + $results)); Protect-Log $file
}
if ($results | Where-Object { $_ -like '`[FALHOU*' }) { throw 'A prova dos executáveis falhou.' }
