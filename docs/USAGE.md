# Guia de Instalação, Uso e Testes — Gabiru

Este documento explica como instalar o agente no PC do filho (Windows 11), configurar o controlador no PC do pai (Arch Linux ou Windows 11), usar todos os comandos da CLI e executar as suítes de testes.

---

## 1. Pré-requisitos e Rede (Tailscale)

Para controlar o PC do filho dentro ou fora de casa sem abrir portas no roteador e sem precisar renovar tokens:

1. Instale o **Tailscale** nos dois computadores (no Windows 11, ele roda em segundo plano como serviço).
2. No painel administrativo do Tailscale (Admin Console), abra as opções de cada uma das duas máquinas e ative **Disable key expiry**. Assim o túnel nunca expira.
3. Anote o IP Tailscale do PC do filho (ex.: `100.64.0.10`).

---

## 2. Instalação no PC Filho (Windows 11)

### 2.1. Publicar os binários para Windows (`win-x64`)

Em uma máquina com acesso à internet para baixar o runtime `win-x64` na primeira publicação:

```bash
dotnet publish agent/Gabiru.Service/Gabiru.Service.csproj -c Release -r win-x64 --self-contained
dotnet publish agent/Gabiru.UI/Gabiru.UI.csproj -c Release -r win-x64 --self-contained
```

### 2.2. Instalar o Serviço Windows

No PC do filho, abra o **PowerShell como Administrador** na pasta do projeto e execute:

```powershell
.\agent\scripts\install.ps1
```

O script faz automaticamente:
- Copia `Gabiru.Service` (e `Gabiru.UI.exe`, se publicado) para `C:\Program Files\Gabiru`.
- Cria a pasta oculta `C:\ProgramData\Gabiru` e gera `config.json` com um **Bearer Token** aleatório de 64 caracteres (exibido no terminal uma única vez — anote para configurar no PC Pai).
- Registra o serviço `GabiruAgent` com inicialização automática (`LocalSystem`) e **auto-recovery** em 5 segundos caso seja encerrado.
- Cria a regra de firewall para a porta TCP `5874`.

### 2.3. Modos de Bloqueio (`lockMode`)

Em `C:\ProgramData\Gabiru\config.json`, o campo `lockMode` controla como o bloqueio funciona:
- `"session"` *(padrão)*: desconecta a sessão ativa (`WTSDisconnectSession`), levando o Windows para a tela de bloqueio nativa. Se o usuário digitar a senha, o **Lock Loop** trava a tela novamente em ~1,5s.
- `"overlay"`: abre o `Gabiru.UI.exe` em tela cheia por cima de tudo com o motivo do bloqueio (não fecha com `Alt+F4` e fecha automaticamente quando desbloqueado via CLI ou ao entrar em um horário permitido).

Para alterar, edite `C:\ProgramData\Gabiru\config.json` e reinicie o serviço:

```powershell
Restart-Service GabiruAgent
```

### 2.4. Desinstalar

No PowerShell como Administrador:

```powershell
.\agent\scripts\uninstall.ps1
# Para apagar também config.json, state.json e rules.json:
.\agent\scripts\uninstall.ps1 -PurgeData
```

---

## 3. Instalação no PC Pai (Arch Linux ou Windows 11)

### 3.1. Compilar a CLI (`gabiru`)

No **Arch Linux**:

```bash
cd cli
go build -o bin/gabiru ./cmd/gabiru
```

Para **Windows 11** (dual boot):

```bash
cd cli
GOOS=windows GOARCH=amd64 go build -o bin/gabiru.exe ./cmd/gabiru
```

*(Opcional)* No Arch Linux, você pode mover `cli/bin/gabiru` para `/usr/local/bin/gabiru` para chamar de qualquer pasta.

### 3.2. Configurar conexão com o agente

```bash
./cli/bin/gabiru config set --host http://100.64.0.10:5874 --token SEU_TOKEN_AQUI
./cli/bin/gabiru config show
```

A configuração é salva em `~/.config/gabiru/config.json` (Linux) ou `%AppData%\gabiru\config.json` (Windows). Você também pode sobrescrever pontualmente via `--host` / `--token` ou variáveis `GABIRU_HOST` / `GABIRU_TOKEN`.

---

## 4. Comandos da CLI (`gabiru`)

### Estado do computador
```bash
gabiru status
```
Mostra se está bloqueado (manual ou por horário), usuário ativo, sessão travada, uso acumulado hoje, limite diário, bônus e desligamento pendente.

### Bloqueio e desbloqueio manual
```bash
gabiru lock --reason "Hora de fazer a lição"
gabiru unlock
```

### Enviar mensagem para a tela
```bash
gabiru msg "Faltam 10 minutos para encerrar."
gabiru msg --title "Aviso do Pai" --timeout 30 "Jantar pronto!"
```
- `--timeout 0` (padrão): a janela permanece na tela até o usuário clicar em OK.

### Desligamento remoto
```bash
gabiru shutdown --delay 60 --msg "O computador vai desligar em 1 minuto."
gabiru shutdown --cancel
```

### Controle de horários e limite diário
```bash
# Ver regras e uso de hoje
gabiru schedule show

# Habilitar agendador com limite de 90 min/dia e janela na segunda-feira
gabiru schedule set --enable --daily-limit 90 --day monday --window 14:00-18:00

# Múltiplas janelas no mesmo dia
gabiru schedule set --day saturday --window 09:00-12:00 --window 15:00-20:00

# Remover janelas de um dia ou desabilitar o agendador
gabiru schedule set --clear-day sunday
gabiru schedule set --disable

# Conceder 30 minutos extras apenas para hoje
gabiru schedule add-time 30
```

Também é possível carregar todas as regras de um arquivo JSON (`gabiru schedule set --file rules.json`):

```json
{
  "enabled": true,
  "dailyLimitMinutes": 120,
  "warningMinutes": [10, 5, 1],
  "windows": {
    "monday": [{ "start": "14:00", "end": "18:00" }],
    "tuesday": [{ "start": "14:00", "end": "18:00" }],
    "saturday": [
      { "start": "09:00", "end": "12:00" },
      { "start": "15:00", "end": "20:00" }
    ]
  }
}
```

---

## 5. Como Executar os Testes e Verificações

### 5.1. Testes unitários e de integração com mocks (Agente C#)

Executa testes de validação/persistência de `rules.json`, lógica de horários/limites/avisos/virada de dia (`ScheduleEvaluator`), re-travamento (`LockEnforcementWorker`), parser da UI e servidor HTTP completo com `FakeSystemController` e `FakeClock`:

```bash
dotnet run --project agent/Gabiru.Service.Tests/Gabiru.Service.Tests.csproj
```

*(Em ambiente offline com cache local em `~/.nuget/packages`, utilize `NUGET_PACKAGES=$HOME/.nuget/packages` e `--no-restore` após restaurar com `--source $HOME/.nuget/packages`.)*

### 5.2. Testes unitários e com servidor mock (CLI Go)

Executa testes de configuração (`XDG_CONFIG_HOME` temporário), cliente HTTP e todos os subcomandos da CLI contra `httptest.NewServer`:

```bash
cd cli
go test -v ./...
```

### 5.3. Teste ponta a ponta manual no Linux (modo simulado)

Você pode subir o agente em modo simulado no Linux e enviar comandos reais com a CLI:

```bash
# Terminal 1: iniciar o agente simulado
GABIRU_TOKEN=dev-token GABIRU_LISTEN_URL=http://127.0.0.1:15874/ GABIRU_DATA_DIR=/tmp/gabiru-dev \
  dotnet run --project agent/Gabiru.Service/Gabiru.Service.csproj

# Terminal 2: testar comandos da CLI
./cli/bin/gabiru --host http://127.0.0.1:15874 --token dev-token status
./cli/bin/gabiru --host http://127.0.0.1:15874 --token dev-token lock --reason "Teste"
./cli/bin/gabiru --host http://127.0.0.1:15874 --token dev-token msg "Olá"
./cli/bin/gabiru --host http://127.0.0.1:15874 --token dev-token unlock
```
