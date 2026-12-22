package main

import (
	"flag"
	"fmt"
	"os"
	"strings"
	"time"

	"gabiru-cli/internal/client"
	"gabiru-cli/internal/config"
)

func main() {
	if len(os.Args) < 2 {
		printHelp()
		os.Exit(1)
	}

	globalFlags := flag.NewFlagSet("gabiru", flag.ContinueOnError)
	globalFlags.SetOutput(os.Stderr)
	hostOverride := globalFlags.String("host", "", "URL do agente (ex: http://100.x.y.z:5874)")
	tokenOverride := globalFlags.String("token", "", "Bearer token do agente")

	if err := globalFlags.Parse(os.Args[1:]); err != nil {
		os.Exit(2)
	}

	rest := globalFlags.Args()
	if len(rest) == 0 {
		printHelp()
		os.Exit(1)
	}

	cmd := rest[0]
	cmdArgs := rest[1:]

	switch cmd {
	case "help", "-h", "--help":
		printHelp()
		return
	case "config":
		if err := handleConfig(cmdArgs); err != nil {
			exitWithError(err)
		}
		return
	}

	cfg, err := config.Load()
	if err != nil {
		exitWithError(err)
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
		exitWithError(err)
	}

	switch cmd {
	case "status":
		st, err := c.Status()
		if err != nil {
			exitWithError(err)
		}
		printStatus(st)
	case "lock":
		fs := flag.NewFlagSet("lock", flag.ContinueOnError)
		reason := fs.String("reason", "", "Motivo do bloqueio")
		if err := fs.Parse(cmdArgs); err != nil {
			os.Exit(2)
		}
		res, err := c.Lock(*reason)
		if err != nil {
			exitWithError(err)
		}
		fmt.Println(res.Message)
	case "unlock":
		res, err := c.Unlock()
		if err != nil {
			exitWithError(err)
		}
		fmt.Println(res.Message)
	case "msg":
		fs := flag.NewFlagSet("msg", flag.ContinueOnError)
		title := fs.String("title", "Aviso", "Título da janela")
		timeout := fs.Int("timeout", 0, "Tempo em segundos (0 = aguarda OK)")
		if err := fs.Parse(cmdArgs); err != nil {
			os.Exit(2)
		}
		msgText := strings.TrimSpace(strings.Join(fs.Args(), " "))
		if msgText == "" {
			exitWithError(fmt.Errorf("uso: gabiru msg [--title \"Aviso\"] [--timeout 0] \"<mensagem>\""))
		}
		res, err := c.SendMessage(*title, msgText, *timeout)
		if err != nil {
			exitWithError(err)
		}
		fmt.Println(res.Message)
	case "shutdown":
		fs := flag.NewFlagSet("shutdown", flag.ContinueOnError)
		delay := fs.Int("delay", 60, "Atraso em segundos antes de desligar")
		msg := fs.String("msg", "", "Mensagem exibida antes do desligamento")
		cancel := fs.Bool("cancel", false, "Cancelar desligamento pendente")
		if err := fs.Parse(cmdArgs); err != nil {
			os.Exit(2)
		}
		if *cancel {
			res, err := c.CancelShutdown()
			if err != nil {
				exitWithError(err)
			}
			fmt.Println(res.Message)
			return
		}
		res, err := c.Shutdown(*delay, *msg)
		if err != nil {
			exitWithError(err)
		}
		fmt.Println(res.Message)
	default:
		fmt.Fprintf(os.Stderr, "Comando desconhecido: %s\n\n", cmd)
		printHelp()
		os.Exit(1)
	}
}

func handleConfig(args []string) error {
	if len(args) == 0 {
		return fmt.Errorf("uso: gabiru config <set|show>")
	}

	switch args[0] {
	case "set":
		fs := flag.NewFlagSet("config set", flag.ContinueOnError)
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
		fmt.Printf("Configuração salva em %s\n", path)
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
		fmt.Printf("Arquivo: %s\n", path)
		fmt.Printf("Host:    %s\n", cfg.Host)
		fmt.Printf("Token:   %s\n", masked)
		return nil

	default:
		return fmt.Errorf("subcomando de config inválido: %s (use set ou show)", args[0])
	}
}

func printStatus(st client.StatusResponse) {
	user := "(nenhum)"
	if st.ActiveUser != nil && *st.ActiveUser != "" {
		user = *st.ActiveUser
	}
	reason := "-"
	if st.LockReason != nil && *st.LockReason != "" {
		reason = *st.LockReason
	}

	fmt.Printf("Plataforma:     %s\n", st.Platform)
	fmt.Printf("Bloqueado:      %v\n", st.Locked)
	fmt.Printf("Motivo:         %s\n", reason)
	fmt.Printf("Sessão travada: %v\n", st.SessionLocked)
	fmt.Printf("Usuário ativo:  %s\n", user)
	fmt.Printf("Uptime agente:  %ds\n", st.UptimeSeconds)
	if st.PendingShutdownAtUtc != nil {
		fmt.Printf("Desligamento:   %s\n", st.PendingShutdownAtUtc.Local().Format(time.RFC1123))
	}
}

func printHelp() {
	fmt.Print(`Gabiru CLI — Controlador remoto

Uso:
  gabiru [--host <url>] [--token <token>] <comando> [opções]

Comandos:
  config set --host <url> --token <token>   Salva configuração padrão
  config show                               Mostra configuração atual
  status                                    Consulta estado do PC filho
  lock [--reason "motivo"]                  Ativa bloqueio contínuo (Lock Loop)
  unlock                                    Desativa bloqueio manual
  msg [--title "Aviso"] [--timeout 0] "msg" Envia mensagem para a tela do usuário
  shutdown [--delay 60] [--msg "texto"]     Agenda desligamento do PC
  shutdown --cancel                         Cancela desligamento pendente
  help                                      Mostra esta ajuda
`)
}

func exitWithError(err error) {
	fmt.Fprintf(os.Stderr, "Erro: %v\n", err)
	os.Exit(1)
}
