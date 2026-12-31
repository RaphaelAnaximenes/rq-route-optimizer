# RQ Route Optimizer 0.3.0-beta.2

Launcher complementar para o Royal Quest no Windows 11 x64. Ele verifica o PC e a rede, registra a sessão e abre o launcher oficial que você já usa. É um projeto independente, sem vínculo com o jogo.

![Tela principal do RQ durante uma sessão de teste com jogo falso](docs/telas/04-sessao-em-andamento.png)

> **Projeto encerrado, mantido como portfólio.** Os testes reais mostraram que a latência vinha da distância até o servidor, e não de algo que um app no PC pudesse corrigir. Veja [os resultados](docs/RESULTADOS.md).

**Destaques técnicos**

- C# e .NET 10, com interface em WPF e uma CLI que executa a sessão em processo separado.
- Comparação em três etapas (atual, candidata, atual), para uma oscilação da internet não parecer ganho.
- Leitura de rotas e conexões por APIs do Windows, sem ler nem modificar o jogo.
- 173 testes automatizados, prova dos executáveis e instalador em Inno Setup.

Desenvolvido com apoio de IA (Claude Code): requisitos, decisões e testes no PC real são do autor.

Esta é uma versão beta. O que foi e o que não foi testado está em [docs/BUILD_REPORT.md](docs/BUILD_REPORT.md); os limites estão em [docs/LIMITATIONS.md](docs/LIMITATIONS.md).

## Instalar

- **Instalador:** `RQRouteOptimizer-Setup-win-x64.exe`. Pergunta se instala para todos (pede administrador) ou só para você.
- **Portátil:** copie a pasta `portable` inteira e abra `RQRouteOptimizer.exe`. Os arquivos precisam ficar juntos.

Não é preciso instalar o .NET. Os arquivos **não têm assinatura digital**, então o Windows pode mostrar um aviso do SmartScreen. Confira o SHA-256 em `SHA256SUMS.txt` antes de abrir.

## Primeira vez

1. Abra o **RQ Launcher**. Nada é testado nem alterado ao abrir.
2. Escolha o launcher oficial: um `.exe`, um atalho `.lnk` ou `.url` (como o `royalquest.url` do B.A.S.E.) ou o endereço que está dentro dele.
3. Clique em **Executar pré-verificação**. Uma janela do CMD mostra as mesmas mensagens da tela.
4. Clique em **Preparar e jogar**. O RQ pede confirmação antes de abrir o launcher oficial.

O atalho **Jogar com RQ** pula direto para a etapa 4. Para não ver o CMD, desligue "Mostrar CMD ao preparar o jogo" em Configurações.

O login, as atualizações e o anti-cheat continuam por conta do launcher oficial. Se o jogo já estiver aberto, o RQ só acompanha: não reinicia, não fecha e não troca a rota.

## Confirmar o servidor

O destino inicial, `37.9.53.144:4254`, veio da versão 0.2 e **não foi verificado**. Para achar o servidor real:

1. Abra o jogo e entre no mundo.
2. No RQ, abra **Diagnósticos** e clique em **Procurar conexões do jogo**.
3. Escolha a conexão do mundo do jogo e clique em **Usar este destino**.

As portas 80 e 443 costumam ser de login ou atualização, não do mundo.

## Medir sem VPS

O RQ não precisa de servidor próprio. Ele compara conexões que você já tem.

1. Em **+ Perfil**, cadastre a outra conexão: um túnel WireGuard, outra rede (como o celular) ou outro serviço de VPN.
2. Selecione o perfil e abra **Comparar rotas**.
3. Com o jogo fechado, siga as três janelas: conexão atual, candidata e atual de novo. **Você** liga e desliga a conexão quando o RQ pedir.

O resultado só favorece a candidata se o ganho for de pelo menos 10 ms e 5%, sem piorar falhas, P95 e jitter. Se a internet oscilar entre a primeira e a última janela, o resultado é inconclusivo. Esses limites são uma escolha de projeto, não uma garantia de melhora no jogo.

Os testes ativos ficam desligados até você permitir. Leia antes as regras do seu canal. A EULA publicada no Steam, por exemplo, tem uma cláusula (3.2.8) sobre programas de terceiros que interfiram no jogo.

### Usar o WireGuard que já está instalado

1. No programa WireGuard, importe ou selecione o seu perfil. O RQ não instala, não atualiza e não edita nada nele.
2. No RQ, cadastre um perfil do tipo **WireGuard já configurado neste PC** com o **mesmo nome do túnel**.
3. Ative o túnel no WireGuard quando a comparação pedir. O RQ confere se o destino passa mesmo por ele; "serviço em execução" sozinho não conta como prova.

Se você usa Proton VPN, o provedor explica como gerar e importar o arquivo: [arquivos WireGuard](https://protonvpn.com/support/wireguard-configurations) e [uso no Windows](https://protonvpn.com/support/wireguard-manual-windows). Limites e planos podem mudar. Não envie o arquivo `.conf` a ninguém: ele contém a sua chave privada.

## Restaurar

Por padrão o RQ não altera nada. A única alteração possível é a prioridade do processo do jogo, em **Configurações > Avançado**, sempre com confirmação e desfeita no fim.

- Pela tela: **Restaurar alterações do RQ**.
- Pelo terminal: `RQRouteOptimizer.Cli.exe recover --all`.
- Se a sessão cair, o RQ oferece a restauração na próxima abertura.

Os ajustes de TCP e QoS da versão 0.2 são desfeitos **na própria 0.2**, em "Restaurar tudo". Esta versão só avisa que eles existem.

## Seus dados

| O quê | Onde |
|---|---|
| Configurações, histórico e registros | `%LocalAppData%\RQRouteOptimizer` |
| Relatórios | `Documentos\RQRouteOptimizer`, ou a pasta escolhida |

Nada é enviado para fora. Relatórios escondem os IPs por padrão. Desinstalar mantém essas pastas.

## Compilar

Requisitos: Windows 11 x64, SDK do .NET 10 e, para o instalador, Inno Setup 6.

```powershell
powershell -NoProfile -File .\build.ps1
```

Se o Windows bloquear scripts, esta forma libera só esta execução, sem mudar a configuração do PC:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

`-Dotnet` e `-Iscc` indicam ferramentas em outra pasta. O resultado sai em `dist`, e os logs em `artifacts\logs`.
