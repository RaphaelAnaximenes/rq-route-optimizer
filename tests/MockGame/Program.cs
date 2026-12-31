// Programa de teste. Copiado como "launcher" e como "rqmock.exe"; não tem relação com o jogo real.
// mock.txt ao lado do EXE: "<ms até abrir o jogo>;<ms de duração do jogo>;<1 abre o jogo, 0 não abre>"
var me = Environment.ProcessPath!;
var folder = Path.GetDirectoryName(me)!;
var c = File.ReadAllText(Path.Combine(folder, "mock.txt")).Trim().Split(';');
if (Path.GetFileName(me).Equals("rqmock.exe", StringComparison.OrdinalIgnoreCase)) { Thread.Sleep(int.Parse(c[1])); return; }
File.WriteAllText(Path.Combine(folder, "launcher-abriu.txt"), $"{Environment.CurrentDirectory}\n{Environment.IsPrivilegedProcess}\n{args.Length}");
Thread.Sleep(int.Parse(c[0]));
if (c[2] == "1") System.Diagnostics.Process.Start(Path.Combine(folder, "rqmock.exe"))?.Dispose();
