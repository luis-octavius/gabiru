package main

import (
	"encoding/json"
	"flag"
	"fmt"
	"io"
	"os"
	"sort"
	"strconv"
	"strings"
	"time"

	"gabiru-cli/internal/client"
	"gabiru-cli/internal/config"
)

func main() {
	os.Exit(run(os.Args[1:], os.Stdout, os.Stderr))
}

func run(args []string, stdout, stderr io.Writer) int {
	if len(args) == 0 {
		printHelp(stdout)
		return 1
	}

	globalFlags := flag.NewFlagSet("gabiru", flag.ContinueOnError)
	globalFlags.SetOutput(stderr)
	hostOverride := globalFlags.String("host", "", "URL do agente (ex: http://100.x.y.z:5874)")
	tokenOverride := globalFlags.String("token", "", "Bearer token do agente")

	if err := globalFlags.Parse(args); err != nil {
		return 2
	}

	rest := globalFlags.Args()
	if len(rest) == 0 {
		printHelp(stdout)
		return 1
	}

	cmd := rest[0]
	cmdArgs := rest[1:]

	switch cmd {
	case "help", "-h", "--help":
		printHelp(stdout)
		return 0
	case "config":
		if err := handleConfig(cmdArgs, stdout, stderr); err != nil {
			fmt.Fprintf(stderr, "Erro: %v\n", err)
			return 1
		}
		return 0
	}

	cfg, err := config.Load()
	if err != nil {
		fmt.Fprintf(stderr, "Erro: %v\n", err)
		return 1
	}
	if strings.TrimSpace(*hostOverride) != "" {
		cfg.Host = *hostOverride
	}
	if strings.TrimSpace(*tokenOverride) != "" {
		cfg.Token = *tokenOverride
	}
	cfg.Host = config.NormalizeHost(cfg.Host)

	c, err := client.New(cfg.Host, cfg.Token)
	if err != nil {
		fmt.Fprintf(stderr, "Erro: %v\n", err)
		return 1
	}

	switch cmd {
	case "status":
		st, err := c.Status()
		if err != nil {
			fmt.Fprintf(stderr, "Erro: %v\n", err)
			return 1
		}
		printStatus(stdout, st)
	case "lock":
		fs := flag.NewFlagSet("lock", flag.ContinueOnError)
		fs.SetOutput(stderr)
		reason := fs.String("reason", "", "Motivo do bloqueio")
		if err := fs.Parse(cmdArgs); err != nil {
			return 2
		}
		res, err := c.Lock(*reason)
		if err != nil {
			fmt.Fprintf(stderr, "Erro: %v\n", err)
			return 1
		}
		fmt.Fprintln(stdout, res.Message)
	case "unlock":
		res, err := c.Unlock()
		if err != nil {
			fmt.Fprintf(stderr, "Erro: %v\n", err)
			return 1
		}
		fmt.Fprintln(stdout, res.Message)
	case "msg":
		fs := flag.NewFlagSet("msg", flag.ContinueOnError)
		fs.SetOutput(stderr)
		title := fs.String("title", "Aviso", "Título da janela")
		timeout := fs.Int("timeout", 0, "Tempo em segundos (0 = aguarda OK)")
		if err := fs.Parse(cmdArgs); err != nil {
			return 2
		}
		msgText := strings.TrimSpace(strings.Join(fs.Args(), " "))
		if msgText == "" {
			fmt.Fprintln(stderr, `Erro: uso: gabiru msg [--title "Aviso"] [--timeout 0] "<mensagem>"`)
			return 1
		}
		res, err := c.SendMessage(*title, msgText, *timeout)
		if err != nil {
			fmt.Fprintf(stderr, "Erro: %v\n", err)
			return 1
		}
		fmt.Fprintln(stdout, res.Message)
	case "shutdown":
		fs := flag.NewFlagSet("shutdown", flag.ContinueOnError)
		fs.SetOutput(stderr)
		delay := fs.Int("delay", 60, "Atraso em segundos antes de desligar")
		msg := fs.String("msg", "", "Mensagem exibida antes do desligamento")
		cancel := fs.Bool("cancel", false, "Cancelar desligamento pendente")
		if err := fs.Parse(cmdArgs); err != nil {
			return 2
		}
		if *cancel {
			res, err := c.CancelShutdown()
			if err != nil {
				fmt.Fprintf(stderr, "Erro: %v\n", err)
				return 1
			}
			fmt.Fprintln(stdout, res.Message)
			return 0
		}
		res, err := c.Shutdown(*delay, *msg)
		if err != nil {
			fmt.Fprintf(stderr, "Erro: %v\n", err)
			return 1
		}
		fmt.Fprintln(stdout, res.Message)
	case "schedule":
		if err := handleSchedule(c, cmdArgs, stdout, stderr); err != nil {
			fmt.Fprintf(stderr, "Erro: %v\n", err)
			return 1
		}
	default:
		fmt.Fprintf(stderr, "Comando desconhecido: %s\n\n", cmd)
		printHelp(stderr)
		return 1
	}

	return 0
}

func handleConfig(args []string, stdout, stderr io.Writer) error {
	if len(args) == 0 {
		return fmt.Errorf("uso: gabiru config <set|show>")
	}

	switch args[0] {
	case "set":
		fs := flag.NewFlagSet("config set", flag.ContinueOnError)
		fs.SetOutput(stderr)
		host := fs.String("host", "", "URL ou IP:porta do agente")
		token := fs.String("token", "", "Bearer token do agente")
		if err := fs.Parse(args[1:]); err != nil {
			return err
		}
		cfg, _ := config.Load()
		if strings.TrimSpace(*host) != "" {
			cfg.Host = config.NormalizeHost(*host)
		}
		if strings.TrimSpace(*token) != "" {
			cfg.Token = strings.TrimSpace(*token)
		}
		if cfg.Host == "" || cfg.Token == "" {
			return fmt.Errorf("informe --host e --token")
		}
		if err := config.Save(cfg); err != nil {
			return err
		}
		path, _ := config.DefaultPath()
		fmt.Fprintf(stdout, "Configuração salva em %s\n", path)
		return nil

	case "show":
		cfg, err := config.Load()
		if err != nil {
			return err
		}
		path, _ := config.DefaultPath()
		masked := "(vazio)"
		if len(cfg.Token) > 6 {
			masked = cfg.Token[:4] + "..." + cfg.Token[len(cfg.Token)-4:]
		} else if cfg.Token != "" {
			masked = "****"
		}
		fmt.Fprintf(stdout, "Arquivo: %s\n", path)
		fmt.Fprintf(stdout, "Host:    %s\n", cfg.Host)
		fmt.Fprintf(stdout, "Token:   %s\n", masked)
		return nil

	default:
		return fmt.Errorf("subcomando de config inválido: %s (use set ou show)", args[0])
	}
}

type multiStringFlag []string

func (m *multiStringFlag) String() string { return strings.Join(*m, ",") }
func (m *multiStringFlag) Set(value string) error {
	*m = append(*m, value)
	return nil
}

func handleSchedule(c *client.Client, args []string, stdout, stderr io.Writer) error {
	if len(args) == 0 {
		return fmt.Errorf("uso: gabiru schedule <show|set|add-time>")
	}

	switch args[0] {
	case "show":
		sched, err := c.GetSchedule()
		if err != nil {
			return err
		}
		printSchedule(stdout, sched)
		return nil

	case "add-time":
		if len(args) < 2 {
			return fmt.Errorf("uso: gabiru schedule add-time <minutos>")
		}
		minutes, err := strconv.Atoi(args[1])
		if err != nil || minutes <= 0 {
			return fmt.Errorf("informe um número positivo de minutos")
		}
		res, err := c.AddTime(minutes)
		if err != nil {
			return err
		}
		fmt.Fprintln(stdout, res.Message)
		return nil

	case "set":
		fs := flag.NewFlagSet("schedule set", flag.ContinueOnError)
		fs.SetOutput(stderr)
		enable := fs.Bool("enable", false, "Habilitar agendamento")
		disable := fs.Bool("disable", false, "Desabilitar agendamento")
		dailyLimit := fs.Int("daily-limit", -1, "Limite diário em minutos (0 = sem limite)")
		day := fs.String("day", "", "Dia da semana (sunday..saturday) para definir janelas")
		clearDay := fs.String("clear-day", "", "Remove todas as janelas do dia informado")
		filePath := fs.String("file", "", "Carrega regras de um arquivo JSON")
		var windows multiStringFlag
		fs.Var(&windows, "window", "Janela no formato HH:mm-HH:mm (pode repetir)")

		if err := fs.Parse(args[1:]); err != nil {
			return err
		}

		if *enable && *disable {
			return fmt.Errorf("não use --enable e --disable juntos")
		}

		var rules client.ScheduleRules
		if strings.TrimSpace(*filePath) != "" {
			raw, err := os.ReadFile(strings.TrimSpace(*filePath))
			if err != nil {
				return fmt.Errorf("erro ao ler arquivo %s: %w", *filePath, err)
			}
			if err := json.Unmarshal(raw, &rules); err != nil {
				return fmt.Errorf("JSON inválido em %s: %w", *filePath, err)
			}
		} else {
			current, err := c.GetSchedule()
			if err != nil {
				return err
			}
			rules = current.Rules
		}

		if rules.Windows == nil {
			rules.Windows = map[string][]client.TimeWindow{}
		}

		if *enable {
			rules.Enabled = true
		}
		if *disable {
			rules.Enabled = false
		}
		if *dailyLimit >= 0 {
			rules.DailyLimitMinutes = *dailyLimit
		}

		if strings.TrimSpace(*clearDay) != "" {
			delete(rules.Windows, strings.ToLower(strings.TrimSpace(*clearDay)))
		}

		if len(windows) > 0 {
			dayKey := strings.ToLower(strings.TrimSpace(*day))
			if dayKey == "" {
				return fmt.Errorf("use --day <sunday..saturday> junto com --window")
			}
			parsed := make([]client.TimeWindow, 0, len(windows))
			for _, w := range windows {
				parts := strings.Split(strings.TrimSpace(w), "-")
				if len(parts) != 2 || strings.TrimSpace(parts[0]) == "" || strings.TrimSpace(parts[1]) == "" {
					return fmt.Errorf("janela inválida '%s': use HH:mm-HH:mm", w)
				}
				parsed = append(parsed, client.TimeWindow{
					Start: strings.TrimSpace(parts[0]),
					End:   strings.TrimSpace(parts[1]),
				})
			}
			rules.Windows[dayKey] = parsed
		} else if strings.TrimSpace(*day) != "" {
			return fmt.Errorf("informe ao menos uma --window HH:mm-HH:mm para o dia %s (ou use --clear-day)", *day)
		}

		res, err := c.SetSchedule(rules)
		if err != nil {
			return err
		}
		fmt.Fprintln(stdout, res.Message)
		return nil

	default:
		return fmt.Errorf("subcomando de schedule inválido: %s (use show, set ou add-time)", args[0])
	}
}

func printStatus(w io.Writer, st client.StatusResponse) {
	user := "(nenhum)"
	if st.ActiveUser != nil && *st.ActiveUser != "" {
		user = *st.ActiveUser
	}
	reason := "-"
	if st.LockReason != nil && *st.LockReason != "" {
		reason = *st.LockReason
	}

	fmt.Fprintf(w, "Plataforma:     %s\n", st.Platform)
	fmt.Fprintf(w, "Bloqueado:      %v (manual=%v, horario=%v)\n", st.Locked, st.ManualLocked, st.ScheduleLocked)
	fmt.Fprintf(w, "Motivo:         %s\n", reason)
	fmt.Fprintf(w, "Sessão travada: %v\n", st.SessionLocked)
	fmt.Fprintf(w, "Usuário ativo:  %s\n", user)
	fmt.Fprintf(w, "Agendador:      %v\n", st.ScheduleEnabled)
	if st.DailyLimitMinutes > 0 && st.RemainingMinutesToday != nil {
		fmt.Fprintf(w, "Uso hoje:       %d min (limite: %d min, bônus: %d min, restante: %d min)\n",
			st.UsedMinutesToday, st.DailyLimitMinutes, st.BonusMinutesToday, *st.RemainingMinutesToday)
	} else {
		fmt.Fprintf(w, "Uso hoje:       %d min (bônus: %d min)\n", st.UsedMinutesToday, st.BonusMinutesToday)
	}
	fmt.Fprintf(w, "Uptime agente:  %ds\n", st.UptimeSeconds)
	if st.PendingShutdownAtUtc != nil {
		fmt.Fprintf(w, "Desligamento:   %s\n", st.PendingShutdownAtUtc.Local().Format(time.RFC1123))
	}
}

func printSchedule(w io.Writer, s client.ScheduleResponse) {
	fmt.Fprintf(w, "Agendador ativo: %v\n", s.Rules.Enabled)
	fmt.Fprintf(w, "Limite diário:   %d min\n", s.Rules.DailyLimitMinutes)
	fmt.Fprintf(w, "Uso hoje:        %d min\n", s.UsedMinutesToday)
	fmt.Fprintf(w, "Bônus hoje:      %d min\n", s.BonusMinutesToday)
	if s.RemainingMinutesToday != nil {
		fmt.Fprintf(w, "Restante hoje:   %d min\n", *s.RemainingMinutesToday)
	}
	fmt.Fprintf(w, "Avisos (min):    %v\n", s.Rules.WarningMinutes)

	if len(s.Rules.Windows) == 0 {
		fmt.Fprintln(w, "Janelas:         (nenhuma configurada)")
		return
	}

	days := make([]string, 0, len(s.Rules.Windows))
	for d := range s.Rules.Windows {
		days = append(days, d)
	}
	sort.Strings(days)

	fmt.Fprintln(w, "Janelas:")
	for _, d := range days {
		wins := s.Rules.Windows[d]
		parts := make([]string, 0, len(wins))
		for _, win := range wins {
			parts = append(parts, win.Start+"-"+win.End)
		}
		fmt.Fprintf(w, "  %-10s %s\n", d+":", strings.Join(parts, ", "))
	}
}

func printHelp(w io.Writer) {
	fmt.Fprint(w, `Gabiru CLI — Controlador remoto

Uso:
  gabiru [--host <url>] [--token <token>] <comando> [opções]

Comandos:
  config set --host <url> --token <token>   Salva configuração padrão
  config show                               Mostra configuração atual
  status                                    Consulta estado e uso diário do PC filho
  lock [--reason "motivo"]                  Ativa bloqueio contínuo (Lock Loop)
  unlock                                    Desativa bloqueio manual
  msg [--title "Aviso"] [--timeout 0] "msg" Envia mensagem para a tela do usuário
  shutdown [--delay 60] [--msg "texto"]     Agenda desligamento do PC
  shutdown --cancel                         Cancela desligamento pendente
  schedule show                             Mostra regras de horário e uso de hoje
  schedule set [opções]                     Atualiza regras (--enable/--disable/--daily-limit/--day/--window/--clear-day/--file)
  schedule add-time <minutos>               Concede minutos extras para hoje
  help                                      Mostra esta ajuda
`)
}
