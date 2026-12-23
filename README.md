<p align="center">
  <img src="assets/gabiru_logo.png" alt="Gabiru Logo" width="240" />
</p>

# Gabiru

Sistema de controle parental remoto desenvolvido em **C# (.NET)** (Agente no PC Filho — Windows 11) e **Go** (Controlador no PC Pai — Arch Linux / Windows 11).

## Funcionalidades Planejadas

- Bloqueio e desbloqueio remoto do computador (com manutenção ativa do bloqueio).
- Envio de mensagens diretas para a tela do usuário.
- Desligamento remoto com aviso prévio configurável.
- Controle de horários permitidos e limite diário de uso (armazenado localmente no agente).
- Execução discreta em segundo plano como Windows Service.

## Documentação

- [Guia de Instalação, Uso e Testes](docs/USAGE.md) — passo a passo para PC Pai (Arch Linux/Windows), PC Filho (Windows 11), comandos da CLI e execução dos testes.
- [Arquitetura e Roadmap](docs/ARCHITECTURE.md) — documento vivo com decisões técnicas, diagrama de componentes, contrato da API e checklist de tarefas.

## Convenções do Repositório

- Todas as mudanças significativas devem seguir **Conventional Commits** (`feat:`, `fix:`, `docs:`, `refactor:`, `chore:`, etc.).
- O documento [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) deve ser atualizado sempre que houver mudança de arquitetura ou avanço nas fases do roadmap.
