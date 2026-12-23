# Arquitetura e Roadmap — Gabiru

> **Documento vivo:** manter este arquivo atualizado a cada mudança arquitetural, decisão técnica relevante ou conclusão de tarefa.

---

## 1. Visão Geral

O **Gabiru** é um sistema cliente-servidor para gerenciar o tempo de uso, bloqueio, mensagens e desligamento remoto de um computador **Windows 11** (PC Filho) a partir de um computador **Arch Linux** ou **Windows 11** (PC Pai).

### Requisitos Principais
- Controle a partir do terminal (CLI) no PC Pai (e opcionalmente GUI simples no futuro).
- Agente discreto no PC Filho rodando em segundo plano sem ícone na barra de tarefas ou bandeja do sistema.
- Suporte a bloqueio remoto, envio de mensagens específicas, desligamento remoto e agendamento de horários permitidos.
- Funcionamento confiável na rede local ou via **Tailscale**, sem necessidade de renovação frequente de tokens.
- Regras de horário persistidas localmente no PC Filho para funcionar mesmo com o PC Pai desligado.

---

## 2. Arquitetura do Sistema

```text
+-----------------------------------+          Tailscale (WireGuard)          +-------------------------------------------+
|         PC Pai (Controlador)      |       HTTP + Bearer Token estático      |          PC Filho (Windows 11)            |
|      Arch Linux / Windows 11      | --------------------------------------> |                                           |
|                                   |                                         |  +-------------------------------------+  |
|  gabiru (CLI em Go)               |                                         |  | Gabiru.Service (C# / .NET)          |  |
|  - status                         |                                         |  | Windows Service (LocalSystem)       |  |
|  - lock / unlock                  |                                         |  | - API HTTP (HttpListener)         |  |
|  - msg "texto"                    |                                         |  | - Lock Loop / Sessão                |  |
|  - shutdown --delay 60            |                                         |  | - Agendador de Horários             |  |
|  - schedule ...                   |                                         |  | - Persistência (ProgramData)        |  |
+-----------------------------------+                                         |  +------------------+------------------+  |
                                                                              |                     |                     |
                                                                              |         CreateProcessAsUser / IPC         |
                                                                              |                     v                     |
                                                                              |  +-------------------------------------+  |
                                                                              |  | Gabiru.UI (C# / WinForms ou WPF)    |  |
                                                                              |  | Sessão do Usuário (sob demanda)     |  |
                                                                              |  | - Pop-up de mensagens               |  |
                                                                              |  | - Tela de bloqueio (Fase 3)         |  |
                                                                              |  +-------------------------------------+  |
                                                                              +-------------------------------------------+
```

### Estrutura de Diretórios Planejada

```text
gabiru/
├── docs/
│   └── ARCHITECTURE.md       # Este documento
├── agent/
│   ├── Gabiru.Service/       # Windows Service (C# / .NET): API HTTP, agendador, controle de sessão
│   ├── Gabiru.UI/            # Processo auxiliar de interface na sessão do usuário (mensagens / bloqueio)
│   └── scripts/              # Scripts PowerShell para instalação, configuração de serviço e permissões
└── cli/                      # Controlador multiplataforma em Go (Arch Linux & Windows)
```

---

## 3. Decisões Técnicas

### 3.1. Stack
- **Agente (`agent/`):** C# (.NET 8 LTS, `Microsoft.NET.Sdk`, zero dependências NuGet externas) pela integração nativa com Windows Services (`advapi32.dll` via P/Invoke), APIs Win32 (`WTSGetActiveConsoleSessionId`, `WTSQuerySessionInformationW`, `WTSDisconnectSession`, `WTSSendMessageW`, `CreateProcessAsUserW`) e servidor HTTP embarcado via `System.Net.HttpListener` na porta padrão `5874`.
- **Interface no PC Filho (`agent/Gabiru.UI`):** C# (.NET 8, `WinExe`, zero dependências NuGet) usando APIs Win32 GUI nativas (`user32.dll` + `gdi32.dll`) para exibir mensagens estilizadas (`--mode message`) e tela de bloqueio em tela cheia (`--mode lock`).
- **Controlador (`cli/`):** Go (apenas biblioteca padrão) por gerar binário único, leve, rápido e multiplataforma (Arch Linux e Windows 11).

### 3.2. Rede e Autenticação (Tailscale + Token Estático)
- **Transporte:** Tailscale cria uma rede privada criptografada ponta a ponta via WireGuard entre o PC Pai e o PC Filho.
- **Expiração do Tailscale:** Por padrão, chaves de máquina no Tailscale expiram em 180 dias. Ao marcar **Disable key expiry** no painel administrativo do Tailscale para os dois PCs, a autenticação do túnel **nunca expira**.
- **Autenticação da API:** Token secreto estático (ex.: 32–64 bytes aleatórios) configurado na instalação em ambos os lados e enviado via cabeçalho `Authorization: Bearer <token>`. Não expira automaticamente, podendo ser rotacionado manualmente quando desejado.

### 3.3. Estratégia de Bloqueio (Lock Loop) e `Gabiru.UI`
- Apenas chamar `LockWorkStation()` trava a tela do Windows, mas permite que o usuário desbloqueie imediatamente digitando a senha.
- **Modo `session` (padrão):** O serviço mantém um estado persistente (`state.json` com `isLocked`) e utiliza `WTSDisconnectSession` (compatível com execução na Sessão 0 do `LocalSystem`) para enviar a sessão ativa para a tela de bloqueio do Windows. Enquanto estiver bloqueado, o `LockEnforcementWorker` monitora o estado da sessão (`WTSConnectState`) a cada ~1,5s e também reage a eventos `SERVICE_CONTROL_SESSIONCHANGE` do SCM: se o usuário desbloquear com a senha, o serviço trava a sessão novamente de imediato.
- **Modo `overlay`:** Configurando `"lockMode": "overlay"` em `config.json`, o serviço lança `Gabiru.UI.exe --mode lock` na sessão ativa via `CreateProcessAsUserW` (`UserSessionLauncher`). A janela cobre todo o desktop virtual, ignora `Alt+F4` e fecha automaticamente quando `state.json` indica desbloqueio.
- O desbloqueio só acontece via comando `gabiru unlock` ou quando o relógio retorna para uma janela de horário permitida.
- **Mensagens na tela:** Quando `Gabiru.UI.exe` está presente ao lado do serviço, `ShowMessage` o lança na sessão do usuário (`--mode message`, janela escura centralizada com botão "Entendi (OK)" e timeout opcional); caso contrário, faz fallback automático para `WTSSendMessageW`.

### 3.4. Discrição e Proteção no Windows 11
- O agente roda como **Windows Service** sob a conta `LocalSystem`, sem janela e sem ícone na bandeja.
- Configurado com **Service Recovery** automático (caso o serviço seja encerrado inesperadamente, o próprio Windows o reinicia em poucos segundos).
- Arquivos de configuração e regras salvos em `C:\ProgramData\Gabiru\` (oculto por padrão no Explorer).
- **Nota de segurança:** Atualmente a conta do filho possui privilégios de Administrador. Embora o serviço fique discreto e fora da vista comum, a recomendação definitiva contra remoção manual (caso ele aprenda a usar `services.msc` ou o Gerenciador de Tarefas avançado) é migrar a conta dele no futuro para **Usuário Padrão**, mantendo a conta Administrador exclusiva do pai.

---

## 4. Contrato Inicial da API HTTP (Agente)

Todas as rotas exigem `Authorization: Bearer <TOKEN>` (exceto opcionalmente `/health` ou todas protegidas por padrão — **decisão:** proteger todas as rotas).

| Método | Rota | Descrição |
| :--- | :--- | :--- |
| `GET` | `/api/v1/status` | Retorna estado atual (`locked`, motivo do bloqueio, usuário ativo, tempo usado hoje, uptime). |
| `POST` | `/api/v1/lock` | Ativa o estado de bloqueio (Lock Loop) com mensagem opcional. |
| `POST` | `/api/v1/unlock` | Desativa o bloqueio manual. |
| `POST` | `/api/v1/message` | Exibe uma mensagem na tela do usuário logado. |
| `POST` | `/api/v1/shutdown` | Agenda desligamento do PC (`delaySeconds`, `message`). |
| `POST` | `/api/v1/shutdown/cancel` | Cancela um desligamento pendente. |
| `GET` | `/api/v1/schedule` | Consulta regras de horário, uso hoje, bônus e tempo restante. |
| `PUT` | `/api/v1/schedule` | Valida, atualiza e persiste as regras de horário localmente (`rules.json`). |
| `POST` | `/api/v1/schedule/add-time` | Concede minutos extras (`minutes`) para o dia atual. |

### 4.1. Regras de Horário (`rules.json`) e Fluxo de Avisos
- As regras ficam persistidas em `<DataDir>/rules.json` (`enabled`, `dailyLimitMinutes`, `warningMinutes`, `windows` por dia da semana `sunday`..`saturday` com intervalos `HH:mm`).
- O `ScheduleWorker` avalia o estado periodicamente usando `IClock` e `ScheduleEvaluator`:
  - Contabiliza `usedSecondsToday` apenas quando a sessão está ativa e desbloqueada; zera uso, bônus e avisos na virada de dia.
  - Bloqueia (`isScheduleLocked = true`) fora da janela permitida ou ao atingir `dailyLimitMinutes + bonusMinutesToday`, e libera automaticamente ao retornar para uma janela válida ou receber tempo extra via `add-time`.
  - Emite avisos via `ShowMessage` uma única vez por marco (`warningMinutes`, padrão `[10, 5, 1]`).

### 4.2. Estratégia de Testes com Mocks
- **Agente C# (`agent/Gabiru.Service.Tests`):** Suíte executável sem dependências NuGet externas usando `FakeClock` e `FakeSystemController` para testar validação/persistência de `rules.json`, lógica de horários/limites/avisos/virada de dia (`ScheduleEvaluator`), re-travamento (`LockEnforcementWorker`) e servidor HTTP completo in-process (`AgentHttpServer`).
- **CLI Go (`cli/`):** Testes unitários e de integração com `httptest.NewServer` e `XDG_CONFIG_HOME` temporário cobrindo `config` (`config_test.go`), `client` (`client_test.go`) e todos os subcomandos da CLI (`main_test.go`).

---

## 5. Roadmap (O que deve ser feito)

### Fase 0 — Fundação e Documentação
- [x] Definir stack (C# + Go) e arquitetura base.
- [x] Inicializar repositório Git com `.gitignore`, `README.md` e `docs/ARCHITECTURE.md`.

### Fase 1 — MVP (Comunicação e Comandos Básicos)
- [x] Criar projeto `agent/Gabiru.Service` (.NET 8 + `HttpListener` nativo + autenticação Bearer Token).
- [x] Implementar endpoints `/status`, `/lock`, `/unlock`, `/shutdown`, `/shutdown/cancel` e `/message`.
- [x] Implementar **Lock Loop** na sessão ativa do Windows (`WTSDisconnectSession` + `LockEnforcementWorker` + eventos `SERVICE_CONTROL_SESSIONCHANGE`).
- [x] Implementar exibição básica de mensagem na sessão do usuário (`WTSSendMessageW`).
- [x] Criar projeto `cli/` em Go com configuração local (`~/.config/gabiru/config.json`) e comandos: `status`, `lock`, `unlock`, `msg`, `shutdown`.
- [x] Criar scripts PowerShell (`agent/scripts/install.ps1` e `uninstall.ps1`) para instalar o serviço, gerar token, configurar firewall (porta `5874`) e habilitar auto-recovery.
- [x] Validar compilação do agente, testes unitários da CLI, compilação cruzada da CLI (`linux/amd64` e `windows/amd64`) e fluxo E2E simulado no Linux.
- [x] Publicar (`win-x64`) e validar execução física como Windows Service no Windows 11.

### Fase 2 — Controle de Horários e Limite Diário
- [x] Definir schema JSON das regras de horário (`rules.json`: janelas por dia da semana + limite máximo de minutos/dia).
- [x] Implementar persistência local protegida em `C:\ProgramData\Gabiru\rules.json` + controle de tempo usado no dia.
- [x] Implementar loop verificador de horários no `Gabiru.Service` com avisos automáticos (ex.: faltando 10 min, 5 min e 1 min).
- [x] Adicionar comandos `gabiru schedule show|set|add-time` na CLI em Go.
- [x] Criar suíte de testes automatizados com mocks para C# (`Gabiru.Service.Tests`) e Go (`cli/`).

### Fase 3 — Interface de Usuário Avançada (`Gabiru.UI`)
- [x] Criar `Gabiru.UI` (Win32 GUI nativo, zero dependências NuGet) para exibir mensagens estilizadas que não somem sozinhas até confirmação.
- [x] Implementar tela de bloqueio em tela cheia (`--mode lock` / `lockMode: "overlay"`) com motivo personalizado, horário atual e integração via `CreateProcessAsUserW`.

### Fase 4 — Melhorias de Uso (PC Pai)
- [ ] (Opcional) Adicionar modo TUI ou interface Web local (`gabiru web`) no binário Go para controle visual rápido.
- [ ] Script de atualização rápida do agente no Windows 11.
