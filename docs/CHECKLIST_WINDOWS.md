# RQ Route Optimizer — checklist de validação em Windows

**Situação em 31/12/2026, versão 0.3.0-beta.2:** 35 aprovados, 18 parciais, 3 não executados e 5 não aplicáveis, de 61 casos. Na rodada final, nenhum caso executado falhou.

- **Aprovado:** executado, com o resultado esperado. A evidência diz quando houve simulação ou jogo falso.
- **Parcial:** uma parte foi executada; a linha diz o que falta.
- Os nomes entre crases são testes automatizados. Os números são logs em `artifacts\logs` e telas em `artifacts\telas`.
- O jogo real, o servidor do jogo, o launcher oficial e o WireGuard **não** foram usados.

## 1. Ficha do ambiente a preencher no computador de destino

| Campo | Resultado |
|---|---|
| Windows (edição, build, arquitetura) | Windows 11 Home Single Language, build 26300, x64, PT-BR (PC de desenvolvimento) |
| WireGuard instalado/versão | Não instalado neste PC; está em outro computador, segundo o usuário |
| Canal oficial do Royal Quest | Launcher B.A.S.E., segundo o usuário |
| Caminho absoluto do launcher oficial ou método de abertura oficial | `B.A.S.E.://runApp?appId=rq`, do atalho `royalquest.url` do usuário |
| Caminho/nome do processo do jogo | `rqmain.exe` sugerido pela v0.2; verificar |
| Destino IP:porta confirmado | `37.9.53.144:4254` é apenas padrão do código |
| Tipo de rede/operadora | Wi-Fi, conexão direta; operadora não consultada |
| Perfis WireGuard oficiais e autorizados disponíveis | Não fornecidos; importar localmente pelo usuário |
| VPN/rede externa já ativa | Nenhuma detectada |
| Regras do jogo/provedor compatíveis com o uso pretendido | A confirmar antes de ativar funções dependentes |
| Data/hora e versão do app testado | 31/12/2026, 0.3.0-beta.2 |

Não registrar chaves privadas, PSK, senha, conta do jogo ou endereço residencial. Dados de rede necessários devem ficar em arquivo local autorizado e ser revisados antes de compartilhamento.

## 2. Build e distribuição (P0)

| ID | Caso | Resultado esperado | Status/evidência |
|---|---|---|---|
| B01 | Restaurar dependências, compilar Release, executar testes | Exit codes e logs reais registrados; WPF/XAML compilado; warnings relevantes analisados | **Aprovado.** `build.ps1`: restauração, compilação (0 avisos) e testes com código 0. Logs `10` a `34` |
| B02 | Publicar GUI e CLI win-x64 | Binários reais e recursos necessários; versões/hashes registrados | **Aprovado.** GUI e CLI publicadas; logs `40` e `41`, hashes em `SHA256SUMS.txt` |
| B03 | Windows 11 x64 limpo, sem runtime .NET | Aplicativo self-contained abre normalmente | **Parcial.** Rodou sem .NET 10 acessível neste PC, que não é uma instalação limpa do Windows (tem o runtime 8). Log `61` |
| B04 | Compilar instalador e instalar em diretório com espaços | Instalação correta; atalhos criados conforme opções; nenhum jogo ou VPN alterado | **Parcial.** Instalador final compilado (log `50`). A mesma lógica foi executada numa variante isolada, em pasta com espaço, acento e `&` (log `61`). O instalador final ainda não foi executado |
| B05 | Instalar com WireGuard já existente | Cliente e perfis externos preservados | **Não executado.** Não há WireGuard neste PC |
| B06 | Instalar sem WireGuard | Modo direto/atual funciona; integração opcional indicada | **Parcial.** Variante isolada instalada sem WireGuard; modo atual funcionou. Log `61` |
| B07 | UAC de instalação negado | Cancelamento limpo, sem instalação parcial perigosa | **Não executado.** Exige abrir o instalador final e recusar o UAC |
| B08 | Upgrade da versão anterior, com histórico/backups | Settings migrados, dados preservados, journal antigo não apagado | **Parcial.** Instalar por cima preservou configurações e histórico (log `61`). Upgrade a partir de uma 0.2 com backup real não foi feito; o backup antigo só é lido (`E04`) |
| B09 | Desinstalar com sessão pendente e perfil externo ativo | Recuperação segura/aviso; não remover jogo, perfil externo ou dados de terceiros | **Parcial.** Desinstalação recusada com restauração pendente e concluída depois, mantendo os dados (log `61`). Perfil externo ativo não testado |

## 3. Launcher, CMD e interface (P0)

| ID | Caso | Resultado esperado | Status/evidência |
|---|---|---|---|
| L01 | Primeira abertura sem caminho configurado | Assistente, opção procurar launcher; sem sondas ou mudanças automáticas | **Aprovado.** `First_run_asks_for_the_launcher…`, `First_run_accepts_the_base_shortcut` (atalho `.url`) e tela real `01` |
| L02 | Launcher inválido/movido | Mensagem e opção reconfigurar; sem falso sucesso | **Aprovado.** `Missing_launcher_needs_input`, `First_run…` (caminho inexistente) |
| L03 | Jogo por canal oficial autorizado | Abre fluxo oficial; não pula patch/autenticação; contexto de usuário normal | **Parcial.** Só com launcher falso: `Full_play_session_through_real_cmd` e log `61`, sem elevação. Launcher oficial não testado; o endereço do B.A.S.E. só foi validado, sem abrir |
| L04 | Caminho com espaços e caracteres PT-BR | Launcher, CMD, arquivos e working directory corretos | **Aprovado.** Com launcher falso: `Full_play_session…` e log `61`: pastas com espaço, acento, `&` e parênteses |
| L05 | Atalho RQ Launcher | GUI abre sem aplicar alterações | **Aprovado.** Atalho criado na variante isolada; a abertura não grava sessão. Log `61` |
| L06 | Atalho Jogar com RQ | Pré-verificação e CMD real são iniciados, seguindo o fluxo de confirmação | **Aprovado.** Com launcher falso: atalho com `--play` aberto de verdade. Log `61` |
| L07 | CMD visível padrão, log integrado e modo discreto | Mesmos eventos/resultados; não cria duas sessões | **Aprovado.** `Preflight_works_visible_and_discreet_with_same_steps`; CMD real na tela `05` |
| L08 | Cliques duplos/duas instâncias | Uma sessão ativa; ações conflitantes bloqueadas | **Aprovado.** `A_second_session_is_refused…`; segundo clique no atalho (log `61`) |
| L09 | Usuário cancela preparação | Não abre jogo automaticamente; estado consistente e rollback se aplicável | **Aprovado.** `Refusal_and_closed_window_do_not_open_the_launcher`, `Preflight_then_play…` |
| L10 | Launcher abre, mas jogo não é detectado | Timeout e aviso; não afirma que jogo está aberto | **Aprovado.** Com simulação: `Game_not_detected_times_out_honestly` |
| L11 | Jogo já em execução | Não reinicia/fecha jogo ou muda rota; opção de diagnóstico passivo | **Aprovado.** Com simulação: `Running_game_is_only_observed`, `Game_opened_during_consent…` |
| L12 | Jogo fecha normalmente | Finaliza sessão, exporta conforme config, reverte só alterações próprias | **Aprovado.** Com jogo falso: `Full_play_session…` e log `61` |
| L13 | CMD fechado abruptamente | Journal detecta pendências; recuperação indicada na próxima abertura | **Aprovado.** Worker encerrado à força: `Killed_cmd_leaves_a_detectable_session…`; `Pending_recovery_is_offered_at_startup` |
| L14 | DPI 100%, 125%, 150%, 200%; 1366×768 e tela grande | Sem clipping; contraste, foco, teclado, console e rolagem utilizáveis | **Parcial.** `Pages_fit_without_clipping` em seis tamanhos, equivalentes a 100, 125, 150 e 200%; `Large_screen_and_demo`; contraste e nomes acessíveis. Tela real só em 1366×768 a 100%. Mudança de escala no Windows e leitor de tela não testados |
| L15 | Sem dados reais/mapa offline | Mapa topológico/estado vazio, sem números nem cidades inventados | **Aprovado.** Tela real `02`; `Map_never_invents_locations` |
| L16 | Demo separada do modo real | Dados simulados identificados; não habilitam conexão/ação real | **Aprovado.** `Demo_cannot_do_anything_real` |

## 4. Diagnóstico e comparação (P0/P1)

| ID | Caso | Resultado esperado | Status/evidência |
|---|---|---|---|
| D01 | Jogo fechado, sem alvo confirmado | Alvo padrão identificado como não verificado; não sondar automaticamente | **Aprovado.** `Preflight_never_launches_nor_probes…`, `Probes_need_target_and_permission_first` |
| D02 | Múltiplos endpoints TCP/portas/IPv4 e IPv6 | Seleção por identidade/estado do processo, candidato explícito, confirmação | **Aprovado.** `Ranks_candidates_without_assuming_the_first`; leitura real da tabela TCP IPv4 e IPv6 em loopback. Jogo real não testado |
| D03 | VPN externa ativa | “Conexão atual (VPN detectada)”, não “direta”; nenhum serviço externo alterado | **Parcial.** Com simulação: `Never_calls_a_vpn_connection_direct`, `Vpn_from_others_is_a_warning…`. VPN real não testada |
| D04 | Sonda permitida em endpoint de teste | Latência TCP medida, timeout controlado, nenhuma carga de protocolo do jogo | **Aprovado.** Em loopback: `Probe_measures_connects_and_separates_failures` |
| D05 | Zero amostras, todas falhas ou cancelamento | Sem falsa média 0 ms; falhas/cancelamentos distintos | **Aprovado.** `Empty_failed_and_cancelled_never_become_zero_ms` |
| D06 | Métricas com valores sintéticos conhecidos | P95, média, mediana, jitter e taxa de falhas corretos | **Aprovado.** `Checklist_fixture_matches`, `P95_uses_nearest_rank` |
| D07 | Parar/reiniciar com mesmo alvo | Novos SessionId/ScenarioId; não mistura amostras | **Aprovado.** `Runner_keeps_scenarios_separate` |
| D08 | A/B/A com mudança de rede durante janela | Pausa/invalida comparação; não recomenda com base misturada | **Aprovado.** Com simulação: `Network_change_invalidates_the_window` |
| D09 | A inicial e A final muito divergentes | Resultado inconclusivo | **Aprovado.** `Divergent_baseline_is_inconclusive` |
| D10 | B com média menor, mas falhas/P95 piores | Não recomendar B como melhor automaticamente | **Aprovado.** `Lower_average_with_worse_tail_or_failures_is_not_recommended` |
| D11 | Serviço externo só roteia jogo e não sonda | Rota da medição não verificável; sem comparação enganosa | **Aprovado.** `Unverifiable_route_is_never_compared` |
| D12 | `tracert` PT-BR/EN-US com `*` e hops privados | Parse robusto, RTT ICMP e saltos desconhecidos identificados | **Aprovado.** `Parses_portuguese_tracert`, `Parses_english_ipv6_and_unreachable`; tracert real em loopback |
| D13 | `pathping` cancelado, processo externo falha/stderr | Encerramento limitado ao diagnóstico; erro e exit code preservados | **Parcial.** `Tool_runner_reports_exit_code_stderr_timeout_cancel…` com `cmd` e `ping`. `pathping` real não executado |
| D14 | Exportar JSON/TXT e histórico | Schema e timestamps corretos; nenhum segredo; arquivos únicos | **Aprovado.** `Exports_are_unique_and_hide_addresses_by_default`; relatório gravado no log `61` |
| D15 | Pasta Documentos redirecionada/inacessível | Detecta caminho real; informa erro ou permite selecionar outro | **Parcial.** `Blocked_report_folder_raises_an_error`, `Export_failure_is_visible`. Documentos redirecionados não testados |
| D16 | Geolocalização desconhecida/estimada | Sem pino inventado; fonte, confiança e lacunas quando aplicável | **Aprovado.** `Map_never_invents_locations` |

### Fixture rápida de estatísticas (teste unitário, não medição)

Amostras tentadas em ordem: `100`, `110`, falha, `130`, `120` ms. Deve retornar: 5 tentativas, 4 sucessos, 1 falha, média 115 ms, mediana 115 ms, mínimo 100 ms, máximo 130 ms, P95 (nearest rank) 130 ms, jitter 10 ms (diferenças 10 e 10 somente em pares adjacentes bem-sucedidos), falhas 20%. Um cancelamento adicional não altera o denominador e deve ser registrado separadamente.

## 5. WireGuard gerenciado e restauração (P2; gate obrigatório)

**Não marcar como aprovado só por existir código ou um serviço Running.** Antes do teste, autorização do usuário, regras aplicáveis e perfil legítimo confirmado; ambiente de teste controlado; jogo fechado. A ativação manual de perfil de terceiros não deve ser revertida pelo RQ sem propriedade/autorização.

| ID | Caso | Resultado esperado | Status/evidência |
|---|---|---|---|
| W01 | WireGuard ausente, instalado/inativo, perfil externo ativo | Estados distintos; nenhum download ou desligamento automático | **Parcial.** Ausente: real, neste PC. Inativo e ativo: simulados (`WireGuard_states_come_from_file_signature_and_services`) |
| W02 | `.conf` inválido, campos não suportados, scripts ou múltiplos peers | Recusa segura; não executar texto nem expor material secreto | **Aprovado.** `Unsafe_profiles_are_rejected`, `Malformed_profiles_are_rejected` |
| W03 | Perfil legítimo manual | Valida interface/rota de medição após ação do usuário | **Não executado.** Exige WireGuard e um perfil seu |
| W04 | Perfil seletivo autorizado em ambiente teste | Somente destino(s) explicitamente confirmado(s) incluído(s); originais intactos | **Não aplicável.** Túnel gerenciado não existe nesta versão |
| W05 | Perfil requer full tunnel/DNS/kill switch incompatível | Recusa modo seletivo; não desativa mecanismos de segurança nem muda globalmente | **Parcial.** Análise classifica como uso manual (`Full_tunnel_and_dns_stay_manual`). Não há modo seletivo para recusar |
| W06 | Tunnel Running sem handshake/rota correta | Falha/inconclusivo; não declarar túnel verificado | **Parcial.** Com simulação: `Running_service_alone_is_not_verified` |
| W07 | Conflito de rota/serviço externo | Não substituir recursos de terceiro | **Não aplicável.** O RQ não cria rotas |
| W08 | UAC negado, helper indisponível, instalação falha | Sem alterações indevidas; modo atual ou recuperação explícita | **Não aplicável.** Não há helper administrativo |
| W09 | Falha parcial após criação de recurso | Journal persistido antes; reversão apenas de recursos próprios | **Parcial.** Regra do journal testada: `Intent_is_saved_before_the_change`. Não há túnel para criar |
| W10 | Queda de rede, timeout, mudança de destino | Alerta e restauração controlada; não troca durante jogo | **Parcial.** `Network_change_during_game_only_warns`. Não há túnel para restaurar |
| W11 | App/worker encerrado abruptamente / reboot | Sessão incompleta detectada; recuperação idempotente testada | **Parcial.** Worker encerrado à força e restauração repetida testados. Reinício do PC não testado |
| W12 | Administrador alterou valor/rota após aplicação | Conflito identificado; não sobrescreve alteração legítima | **Aprovado.** `Third_party_change_becomes_a_conflict` (prioridade do processo) |
| W13 | Inspecionar logs, exportações, configs temporárias, ACLs | Nenhuma private key/PSK/token; proteção e limpeza adequadas | **Parcial.** `Sanitizer_removes_secrets…`, `Analysis_never_repeats_file_content`. Não há `.conf` temporário; ACL não auditada à parte |
| W14 | Desinstalar / recuperar duas vezes | Sem recursos órfãos do RQ; externos preservados; idempotente | **Parcial.** `Rollback_is_idempotent…` e log `61`. Sem WireGuard externo no PC |
| W15 | Verificar acesso fora do destino | Não há mudança inesperada de rota padrão/DNS ou de conectividade | **Não aplicável.** O RQ não altera rota, DNS nem túnel |

## 6. Extras experimentais (P3)

| ID | Caso | Resultado esperado | Status/evidência |
|---|---|---|---|
| E01 | Sessão padrão | Prioridade Normal, nenhum ajuste TCP/QoS/energia aplicado | **Aprovado.** `Default_session_opens_launcher_and_changes_nothing` |
| E02 | Prioridade opcional permitida, acesso negado | Alerta sem bypass, processo normal | **Aprovado.** `Denied_change_and_missing_resource_are_handled` |
| E03 | Prioridade alterada e processo saiu/PID reciclado | Não tocar outro processo; restaurar somente identidade original válida | **Aprovado.** `Priority_changes_only_the_exact_process`, com processo criado pelo teste |
| E04 | Journal legado v0.2 malformado | Bloqueia operação; preserva backup; não importa `.reg` arbitrário | **Aprovado.** Testes do journal da 0.2 em `StorageTests` |
| E05 | Ajuste legado parcial em VM autorizada | Rollback verificado, erros documentados, nenhum ajuste de terceiros apagado | **Não aplicável.** Ajustes de TCP e QoS não fazem parte desta versão |

## 7. Fechamento da versão

Anexar `BUILD_REPORT.md`, logs e screenshots reais, hash SHA-256 dos binários, versão/commit, resultados unitários/integrados e esta tabela preenchida. Separar *aprovado*, *falhou*, *não executado* e *não aplicável*. Se P2 falhar/não for executado, entregar launcher P0/P1 e desabilitar o modo gerenciado. Se P0 falhar, não divulgar como instalador funcional. Não confundir protótipos com execução real.
