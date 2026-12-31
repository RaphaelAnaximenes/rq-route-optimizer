# Relatório de build e testes

Versão 0.3.0-beta.2, 31/12/2026.

## Resultado

O projeto compila com 0 avisos. Os 173 testes automatizados passaram, e as 14 verificações dos executáveis e do instalador também. **O jogo real, o launcher oficial, o servidor do jogo e o WireGuard não foram usados.** Por isso a versão continua beta.

| Grupo de testes | Aprovados |
|---|---|
| Núcleo | 109 de 109 |
| Windows, em leitura e loopback | 30 de 30 |
| Sessão completa pelo CMD real | 5 de 5 |
| Fluxos da interface | 10 de 10 |
| Telas, contraste e teclado | 19 de 19 |
| Executáveis e instalador (`61-prova-executaveis.log`) | 14 de 14 |

## Situação por item

**Implementado e compilado**
- Interface WPF do conceito 03, CLI, sessão no CMD, comparação, histórico, diagnósticos, configurações e demonstração.
- Restauração, relatórios, executáveis sem dependência do .NET e instalador.

**Testado com simulação ou jogo falso**
- Abertura do launcher, espera, detecção e fechamento do jogo.
- VPN de terceiros, WireGuard ativo e inativo, troca de rede e comparação entre rotas.
- Falha de restauração, UAC negado e jogo já aberto.

**Testado de verdade neste Windows**
- Executáveis finais, janela do CMD, atalhos e segunda abertura.
- Leitura de rota, tabela TCP e assinatura de arquivos; `tracert` e conexões em loopback.
- Instalação, atualização e desinstalação por uma **variante isolada** do instalador, com a mesma lógica, mas sem gravar no Registro nem no menu Iniciar.
- Prioridade de processo, só em processos criados pelos testes.

**Não testado**
- O instalador final: foi compilado, mas não executado, porque altera o Registro e os atalhos deste PC.
- Royal Quest, launcher oficial, login, atualização e anti-cheat. O endereço do B.A.S.E. foi validado, mas não aberto, porque o B.A.S.E. não está instalado neste PC.
- O destino `37.9.53.144:4254`: nenhuma conexão foi feita a ele.
- WireGuard real, qualquer VPN ativa e qualquer ganho de latência.
- PC sem nenhum .NET (este tem o runtime 8), Windows em inglês, leitor de tela e reinício do PC.
- Escala de 125, 150 e 200% trocada no Windows. O layout foi testado em tamanhos equivalentes.
- `pathping` real e atualização a partir de uma 0.2 instalada.

**Desligado de propósito**
- Túnel gerenciado pelo RQ (P2) e o assistente administrativo. Exigem perfil autorizado e teste em Windows com WireGuard.

O roteiro para o PC do jogo está em [TEST_WINDOWS.md](TEST_WINDOWS.md), e cada caso do aceite em [CHECKLIST_WINDOWS.md](CHECKLIST_WINDOWS.md).

## Ambiente

- Windows 11 Home Single Language, build 26300, x64, PT-BR. Tela de 1366×768 a 100%. Tudo rodou sem elevação de administrador.
- SDK do .NET 10.0.405 e Inno Setup 6.7.4, em pasta local, sem instalar no sistema.
- Pacotes NuGet com versão fixa e `packages.lock.json`.

## Comandos

Tudo sai de `build.ps1`, seguido de `scripts\smoke-test.ps1`. Os logs completos ficam em `artifacts\logs`.

| Log | Comando | Código | Tempo |
|---|---|---|---|
| `00-dotnet-info.log` | `dotnet.exe --info` | 0 | 1,6 s |
| `10-restaurar.log` | `dotnet.exe restore RQRouteOptimizer.slnx` | 0 | 7,6 s |
| `20-compilar.log` | `dotnet.exe build RQRouteOptimizer.slnx -c Release --no-restore --no-incremental` | 0 | 38,3 s |
| `30-teste-core.log` | `dotnet.exe test tests\RQRouteOptimizer.Core.Tests -c Release --no-build --logger "console;verbosity=normal"` | 0 | 22,1 s |
| `31-teste-windows.log` | `dotnet.exe test tests\RQRouteOptimizer.Windows.Tests -c Release --no-build --logger "console;verbosity=normal" --filter FullyQualifiedName!~E2E&Ful…` | 0 | 29,8 s |
| `32-teste-sessao-e2e.log` | `dotnet.exe test tests\RQRouteOptimizer.Windows.Tests -c Release --no-build --logger "console;verbosity=normal" --filter FullyQualifiedName~E2E|Full…` | 0 | 68,6 s |
| `33-teste-ui-fluxo.log` | `dotnet.exe test tests\RQRouteOptimizer.App.Tests -c Release --no-build --logger "console;verbosity=normal" --filter FullyQualifiedName~ViewModelTests` | 0 | 74,9 s |
| `34-teste-ui-telas.log` | `dotnet.exe test tests\RQRouteOptimizer.App.Tests -c Release --no-build --logger "console;verbosity=normal" --filter FullyQualifiedName~RenderTests` | 0 | 63,8 s |
| `40-publicar-app.log` | `dotnet.exe publish src\RQRouteOptimizer.App\RQRouteOptimizer.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:Pu…` | 0 | 70,1 s |
| `41-publicar-cli.log` | `dotnet.exe publish src\RQRouteOptimizer.Cli\RQRouteOptimizer.Cli.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:Pu…` | 0 | 27,4 s |
| `50-instalador.log` | `ISCC.exe /Qp /DVersao=0.3.0-beta.2 installer\RQRouteOptimizer.iss` | 0 | 37,7 s |
| `51-instalador-de-teste.log` | `ISCC.exe /Qp /DVersao=0.3.0-beta.2 /DTesteIsolado installer\RQRouteOptimizer.iss` | 0 | 37,4 s |
| `60-jogo-falso.log` | `dotnet.exe publish tests\MockGame\MockGame.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o artifacts\publish\Mock` | 0 | 11,4 s |

## Arquivos gerados

| Arquivo | Tamanho | SHA-256 |
|---|---|---|
| `portable/RQRouteOptimizer.Cli.exe` | 36,1 MB | `430fb4724d57e04b61ab0cb5e4950035bbba67f86b7f89414dcb5f33c8888e79` |
| `portable/RQRouteOptimizer.exe` | 66,9 MB | `2f5775dc346761a6a480c5d79bdad9961dcbec7c2fef6dbad3e4f3d2ebb1d1d1` |
| `portable/RQ-Session.cmd` | 245 bytes | `9f4b32f0f319ccaa01941dc13be619bcfb4971a45a6303d6588babe15c44ff93` |
| `RQRouteOptimizer-Setup-win-x64.exe` | 93,1 MB | `f913e66874ac1f20dc7611eb88ed00c9476f53477ac892c27130796d0704111e` |

Os arquivos **não têm assinatura digital**. A lista completa está em `dist\SHA256SUMS.txt`.

## Erros encontrados e corrigidos

| Erro | Causa | Correção |
|---|---|---|
| Sessão cancelada com "A interface foi fechada antes da confirmação" quando o PC estava carregado | A CLI tratava 5 s sem resposta da tela como tela fechada | O envio agora corre em segundo plano, e só uma desconexão real encerra. Há um teste com a tela parada por 7 s |
| Teste de encerramento forçado falhou em 2 de 4 repetições | O teste lia um processo que já tinha saído | Corrigido no teste |
| Testes de tempo falharam com cinco grupos ao mesmo tempo | Carga demais no PC | Os grupos rodam em duas levas |
| `Section directive "PrivilegesRequired" already specified` | Diretiva repetida na variante isolada do instalador | Configurações separadas |
| A prova acusou uma segunda janela no segundo clique | O script contava os processos após 2 s fixos, com o segundo ainda carregando. Só havia uma sessão | A prova espera o segundo processo aparecer e sair sozinho |
| Uma verificação da prova falhou na primeira rodada | O script lia um arquivo UTF-8 com a codificação errada | Leitura em UTF-8; a prova inteira foi repetida |
| O RQ recusava o `royalquest.url` | A beta.1 só previa `.exe`, `.lnk` e Steam; o jogo abre pelo protocolo do B.A.S.E. | Endereço do B.A.S.E. e arquivos `.url` aceitos, por lista fechada |
| Rótulo do mapa coberto e cabeçalho alto demais em 200% | Layout | Corrigido e conferido nas imagens |

Uma rodada anterior, com carga alta, também falhou no limite de tempo de `ToolRunner`. Não houve mudança nesse código, e o teste passou depois da divisão em levas.

## Riscos

- As regras do jogo podem restringir programas de terceiros. Leia a EULA do seu canal antes de usar.
- O SmartScreen ou o antivírus pode avisar sobre arquivos sem assinatura.
- O destino padrão pode estar desatualizado. Confirme-o com o jogo aberto antes de medir.

As decisões de arquitetura estão em [ARCHITECTURE.md](ARCHITECTURE.md), e as mudanças em relação à 0.2 em [CHANGELOG.md](CHANGELOG.md).
