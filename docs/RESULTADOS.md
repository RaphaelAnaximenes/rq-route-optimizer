# Resultados no uso real

Teste feito em 31/12/2026, em um PC com Windows 11 e conexão por cabo, com o jogo de verdade.

## O que funcionou

- O RQ abriu o launcher oficial pelo atalho `.url` e detectou o jogo em 10 segundos.
- O servidor foi identificado pela conexão que o próprio jogo abriu e confirmado pelo usuário.
- Um túnel WireGuard ativado por fora foi reconhecido na rota até o servidor.

## O que as medições mostraram

| Medição | Sem VPN, antes | VPN na Polônia | Sem VPN, depois |
|---|---|---|---|
| Mediana TCP | 251 ms | 238 ms | 252 ms |
| Falhas TCP | 5 de 33 | 0 de 35 | 4 de 32 |

O app classificou a comparação como **inconclusiva**, porque a média sem VPN mudou 37,7 ms entre o início e o fim.

Um ping separado, de cerca de 3 minutos e sem VPN, não perdeu nenhum pacote: 0 de 179 até o roteador, 0 de 172 dentro do Brasil e 0 de 165 até o servidor, com média de 251 ms.

## Conclusão

- A latência vem quase toda da distância. O trecho dentro do Brasil somou 13 ms.
- O desvio testado ganhou cerca de 13 ms, mas o jogo não funcionou por ele. A causa não foi identificada.
- As falhas TCP não apareceram no ping. A hipótese é que o servidor limite conexões repetidas, o que não foi comprovado.
- Sem servidores próprios em pontos melhores da rota, um app não encurta esse caminho. O projeto foi encerrado com base nisso.

## O que eu mudaria

- Tela de comparação com uma instrução por vez e resultado em linguagem simples.
- Ping ICMP junto da sonda TCP, com intervalo maior entre as tentativas.
- Confirmar o servidor com a sessão aberta, sem precisar encerrá-la.
