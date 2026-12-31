# Limitações

## O que as medidas significam

- **Média, P95 e jitter** medem o tempo de abrir uma conexão TCP. Não são o ping que o jogo mostra.
- **Falhas TCP** são conexões sem resposta. Não são perda de pacotes.
- **O percurso** usa ICMP (`tracert`). Ele pode ser diferente do caminho TCP do jogo, e roteadores podem não responder.
- **O mapa** só marca lugares que você informou ou que estão numa base local fornecida por você. Sem isso, mostra apenas os saltos. As linhas não representam cabos.
- Uma VPN pode melhorar, piorar ou não mudar nada. O RQ mede; não promete ganho.

## O que esta versão não faz

- **Não ativa nem edita VPN.** O modo de túnel gerenciado (P2) está desligado: exige perfil legítimo e teste real, que não existiam neste ambiente. Não há botão nem opção escondida para ele.
- **Não troca a conexão por você**, nem antes nem durante o jogo.
- **Não oferece os ajustes de TCP, QoS e energia da 0.2.** Não havia medição que mostrasse ganho.
- **Não importa o arquivo `.conf`.** "Conferir" lê na memória e descarta.
- **Não consulta serviços de localização de IP.**

## Limites técnicos

- Serviços que desviam só o processo do jogo não valem para a sonda do RQ. O resultado sai como inconclusivo.
- Se o CMD for fechado à força ou o PC desligar, o RQ não consegue restaurar na hora. O registro fica gravado e a restauração é oferecida na próxima abertura.
- Fechar o CMD não fecha o jogo.
- Pelo B.A.S.E. ou pela Steam, o RQ sabe que entregou o pedido de abertura, não que o launcher abriu. A confirmação vem quando o processo do jogo aparece.
- O Windows pode negar a leitura do caminho de um processo protegido. Nesse caso o RQ avisa que não conferiu a identidade.
- Se o RQ estiver numa pasta cujo nome tem `%`, o CMD não abre pelo wrapper: a sessão roda direto na CLI.
- O instalador para todos os usuários verifica pendências só da conta que o autorizou.
- Arquivos sem assinatura digital podem gerar aviso do SmartScreen. Não há como evitar sem um certificado.
- A demonstração usa dados fictícios em uma janela separada, com as ações desligadas.
