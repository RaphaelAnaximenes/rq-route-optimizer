# Testes no Windows

## Automáticos

```powershell
powershell -NoProfile -File .\scripts\test.ps1
```

Precisa do projeto compilado (`build.ps1` já compila e testa). Os testes usam jogo falso, loopback e pastas temporárias. Não acessam o servidor do jogo, não ativam VPN e não mudam o Registro. A única alteração é a prioridade de processos que os próprios testes criam.

Depois de `build.ps1`, esta prova instala, abre, joga com o jogo falso, atualiza e desinstala dentro de `artifacts\prova`:

```powershell
powershell -NoProfile -File .\scripts\smoke-test.ps1
```

Janelas do RQ e do CMD aparecem por cerca de um minuto. Ela usa uma variante do instalador que não grava no Registro nem cria atalhos no menu Iniciar.

## No computador do jogo

Faça nesta ordem e pare se algo não bater com o esperado.

| # | O que fazer | Esperado | Casos |
|---|---|---|---|
| 1 | Abrir o instalador e recusar o UAC | Fecha sem instalar | B07 |
| 2 | Instalar e abrir | Abre sem pedir administrador; WireGuard aparece como instalado | B03, B04, B05 |
| 3 | Escolher o launcher oficial e executar a pré-verificação | Quatro etapas concluídas; o jogo não abre | L03 |
| 4 | Clicar em Preparar e jogar | Launcher oficial abre normalmente, com atualização e login dele | L03, L12 |
| 5 | Dentro do mundo, procurar as conexões em Diagnósticos | O servidor aparece; confirme o destino | D02 |
| 6 | Fechar o jogo | O RQ encerra a sessão e salva o relatório | L12 |
| 7 | Cadastrar o túnel com o mesmo nome do WireGuard e ativá-lo no WireGuard | Selo "WireGuard: em uso na rota" se o destino passar por ele | W01, W03, W06 |
| 8 | Com o jogo fechado e as regras conferidas, comparar rotas | Três janelas e um resultado, que pode ser inconclusivo | D03, D08 |
| 9 | Mudar a escala do Windows para 125% e 150% | Nada cortado | L14 |
| 10 | Desinstalar com o túnel ativo | O túnel continua ativo; os dados do RQ ficam | B09, W14 |

Para relatar um problema, use **Diagnósticos > Salvar versão para suporte** e confira o arquivo antes de enviar.
