# Mudanças

## 0.3.0-beta.2 (31/12/2026)

- Aceita o atalho `royalquest.url` e o endereço `B.A.S.E.://runApp?appId=…` como launcher oficial. A beta.1 recusava os dois.
- Do arquivo `.url`, o RQ guarda só o endereço. Outros protocolos continuam recusados.

## 0.3.0-beta.1 (31/12/2026)

Reescrita sobre a versão 0.2. O ZIP original não foi alterado.

**Novo**
- Interface do conceito 03 com launcher, comparação, histórico, diagnósticos e configurações.
- Sessão real no CMD, com modo discreto e registro único para tela, CMD e arquivos.
- Comparação em três janelas (atual, candidata, atual) com resultado inconclusivo quando a prova é fraca.
- Reconhecimento somente leitura do WireGuard e da rota usada até o destino.
- Mapa offline, tabela de saltos e demonstração separada.
- Journal de restauração, CLI documentada e instalador em português.

**Corrigido em relação à 0.2**
- O programa não pede mais administrador para abrir, e o jogo nunca é aberto elevado.
- O caminho completo do launcher é guardado, separado do processo do jogo.
- Cada sessão e cada janela de comparação tem as próprias amostras, mesmo com o mesmo destino.
- Sem amostras, a tela mostra "—" em vez de 0 ms. Há mediana e P95; o gráfico deixa lacuna nas falhas.
- As conexões do jogo são listadas para você confirmar, em vez de usar a primeira encontrada.
- `tracert` e `pathping` têm limite de tempo, cancelamento e código de saída conferido.

**Retirado**
- Aplicação de ajustes de TCP, QoS e energia. Para desfazer os antigos, use "Restaurar tudo" na 0.2.
