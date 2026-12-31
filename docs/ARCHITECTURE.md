# Arquitetura

```text
RQRouteOptimizer.exe (WPF)                     RQ-Session.cmd → RQRouteOptimizer.Cli.exe
  telas, consentimento, comparação  ◄─ pipe ─►   SessionOrchestrator: executa a sessão
            │                                         │
            └────────── RQRouteOptimizer.Windows ─────┘   APIs do Windows e arquivos
                               │
                      RQRouteOptimizer.Core               regras, sem acesso ao Windows
```

| Projeto | Papel |
|---|---|
| `Core` | Estatística, comparação A/B/A, estados, leitura do tracert, validação de perfis, journal, relatórios e mapa |
| `Windows` | Rede e processos somente leitura, WireGuard, armazenamento, pipe, início do worker |
| `Cli` | Worker da sessão, diagnóstico e restauração. É o que aparece no CMD |
| `App` | Interface do conceito 03 |
| `tests/MockGame` | Launcher e jogo falsos para os testes |

## Uma sessão

1. A interface grava `request.json` com um GUID e abre um named pipe restrito ao usuário atual.
2. Ela inicia `cmd.exe /d /s /c` com o wrapper fixo. Só o GUID vai na linha de comando. No modo discreto, inicia a mesma CLI sem janela.
3. A CLI confere pedido, validade e trava de sessão única, e então roda o orquestrador.
4. Cada `SessionEvent` alimenta ao mesmo tempo a tela, o CMD, `console.log` e `events.jsonl`.
5. A interface só pode responder a uma pergunta, cancelar ou encerrar. Ela não envia comandos livres.

Sem a interface, a CLI não abre o jogo nem altera nada.

## Decisões

| Decisão | Motivo |
|---|---|
| Sem helper administrativo | Nada nesta versão precisa de administrador |
| P2 (túnel gerenciado) fora | O gate pede perfil legítimo, autorização e teste real |
| Comparação roda na interface | Exige que a pessoa troque a conexão entre as janelas; usa a mesma trava da sessão |
| Prioridade do processo como única alteração | É reversível e identificável por PID mais horário de início |
| Journal gravado antes de alterar | Permite desfazer mesmo depois de queda |
| Restauração compara o valor atual | Se outra pessoa mudou o valor, vira conflito e não é sobrescrito |
| Journal da 0.2 só é lido | A própria 0.2 sabe desfazer o que fez |
| Recursos visuais dentro do `App` | Só há um consumidor; um projeto separado não ajudaria |
| Instância única por mutex | Abrir de novo traz a janela existente; `--play` é repassado a ela |

## Dados

`settings.json`, `profiles.json`, `history\` e `recovery\` ficam em `%LocalAppData%\RQRouteOptimizer`. A escrita é atômica e versionada (`schemaVersion`). A variável `RQ_DATA_ROOT` troca a pasta e é usada pelos testes.

## Mapa

Projeção equirretangular: longitude −103° a 62° em 1000 unidades; latitude 75° a −58° em 580. A base local opcional é um CSV com `;`:

```text
rede;rótulo;latitude;longitude;fonte;data;confiança
```

Linhas sem fonte são recusadas.
