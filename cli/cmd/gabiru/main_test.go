package main

import (
	"bytes"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"

	"gabiru-cli/internal/client"
)

func newMockAgentServer(t *testing.T, expectedToken string, capturedRules *client.ScheduleRules) *httptest.Server {
	t.Helper()
	return httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Header.Get("Authorization") != "Bearer "+expectedToken {
			w.WriteHeader(http.StatusUnauthorized)
			_ = json.NewEncoder(w).Encode(client.ActionResponse{Ok: false, Message: "Unauthorized"})
			return
		}

		w.Header().Set("Content-Type", "application/json")
		switch {
		case r.Method == http.MethodGet && r.URL.Path == "/api/v1/status":
			user := "filho"
			rem := 40
			_ = json.NewEncoder(w).Encode(client.StatusResponse{
				Locked:                false,
				ActiveUser:            &user,
				Platform:              "windows",
				ScheduleEnabled:       capturedRules.Enabled,
				UsedMinutesToday:      20,
				DailyLimitMinutes:     capturedRules.DailyLimitMinutes,
				BonusMinutesToday:     10,
				RemainingMinutesToday: &rem,
			})
		case r.Method == http.MethodPost && r.URL.Path == "/api/v1/lock":
			var req client.LockRequest
			_ = json.NewDecoder(r.Body).Decode(&req)
			_ = json.NewEncoder(w).Encode(client.ActionResponse{Ok: true, Message: "Locked: " + req.Reason})
		case r.Method == http.MethodPost && r.URL.Path == "/api/v1/unlock":
			_ = json.NewEncoder(w).Encode(client.ActionResponse{Ok: true, Message: "Unlocked."})
		case r.Method == http.MethodPost && r.URL.Path == "/api/v1/message":
			_ = json.NewEncoder(w).Encode(client.ActionResponse{Ok: true, Message: "Message sent."})
		case r.Method == http.MethodPost && r.URL.Path == "/api/v1/shutdown":
			_ = json.NewEncoder(w).Encode(client.ActionResponse{Ok: true, Message: "Shutdown scheduled in 60 seconds."})
		case r.Method == http.MethodPost && r.URL.Path == "/api/v1/shutdown/cancel":
			_ = json.NewEncoder(w).Encode(client.ActionResponse{Ok: true, Message: "Shutdown cancelled."})
		case r.Method == http.MethodGet && r.URL.Path == "/api/v1/schedule":
			rem := 40
			_ = json.NewEncoder(w).Encode(client.ScheduleResponse{
				Rules:                 *capturedRules,
				UsedMinutesToday:      20,
				BonusMinutesToday:     10,
				RemainingMinutesToday: &rem,
			})
		case r.Method == http.MethodPut && r.URL.Path == "/api/v1/schedule":
			var next client.ScheduleRules
			_ = json.NewDecoder(r.Body).Decode(&next)
			*capturedRules = next
			_ = json.NewEncoder(w).Encode(client.ActionResponse{Ok: true, Message: "Schedule updated."})
		case r.Method == http.MethodPost && r.URL.Path == "/api/v1/schedule/add-time":
			var req client.AddTimeRequest
			_ = json.NewDecoder(r.Body).Decode(&req)
			_ = json.NewEncoder(w).Encode(client.ActionResponse{Ok: true, Message: "Added 30 minutes."})
		default:
			w.WriteHeader(http.StatusNotFound)
		}
	}))
}

func TestCLIHelpAndUnknownCommand(t *testing.T) {
	var out, errBuf bytes.Buffer
	if code := run([]string{"help"}, &out, &errBuf); code != 0 || !strings.Contains(out.String(), "Gabiru CLI") {
		t.Fatalf("help failed: code=%d, out=%s, err=%s", code, out.String(), errBuf.String())
	}

	out.Reset()
	errBuf.Reset()
	if code := run([]string{"--host", "http://localhost:5874", "--token", "t", "naoexiste"}, &out, &errBuf); code != 1 || !strings.Contains(errBuf.String(), "Comando desconhecido") {
		t.Fatalf("expected unknown command error, got code=%d err=%s", code, errBuf.String())
	}
}

func TestCLIConfigSetAndShow(t *testing.T) {
	t.Setenv("XDG_CONFIG_HOME", t.TempDir())
	t.Setenv("GABIRU_HOST", "")
	t.Setenv("GABIRU_TOKEN", "")

	var out, errBuf bytes.Buffer
	if code := run([]string{"config", "set", "--host", "100.64.0.5:5874", "--token", "secret123456"}, &out, &errBuf); code != 0 {
		t.Fatalf("config set failed: %s", errBuf.String())
	}

	out.Reset()
	errBuf.Reset()
	if code := run([]string{"config", "show"}, &out, &errBuf); code != 0 {
		t.Fatalf("config show failed: %s", errBuf.String())
	}
	if !strings.Contains(out.String(), "http://100.64.0.5:5874") || !strings.Contains(out.String(), "secr...3456") {
		t.Fatalf("unexpected config show output: %s", out.String())
	}
}

func TestCLICommandsAgainstMockServer(t *testing.T) {
	const tok = "cli-mock-token"
	rules := client.ScheduleRules{
		Enabled:           false,
		DailyLimitMinutes: 60,
		WarningMinutes:    []int{10, 5, 1},
		Windows:           map[string][]client.TimeWindow{},
	}
	srv := newMockAgentServer(t, tok, &rules)
	defer srv.Close()

	runCmd := func(args ...string) (int, string, string) {
		var out, errBuf bytes.Buffer
		full := append([]string{"--host", srv.URL, "--token", tok}, args...)
		code := run(full, &out, &errBuf)
		return code, out.String(), errBuf.String()
	}

	// Wrong token
	var out, errBuf bytes.Buffer
	if code := run([]string{"--host", srv.URL, "--token", "bad", "status"}, &out, &errBuf); code != 1 || !strings.Contains(errBuf.String(), "401") {
		t.Fatalf("expected 401 failure, got code=%d err=%s", code, errBuf.String())
	}

	if code, s, e := runCmd("status"); code != 0 || !strings.Contains(s, "Uso hoje:") {
		t.Fatalf("status failed: code=%d out=%s err=%s", code, s, e)
	}
	if code, s, e := runCmd("lock", "--reason", "Estudar"); code != 0 || !strings.Contains(s, "Locked: Estudar") {
		t.Fatalf("lock failed: code=%d out=%s err=%s", code, s, e)
	}
	if code, s, e := runCmd("unlock"); code != 0 || !strings.Contains(s, "Unlocked.") {
		t.Fatalf("unlock failed: code=%d out=%s err=%s", code, s, e)
	}
	if code, s, e := runCmd("msg", "--title", "Pai", "Hora do jantar"); code != 0 || !strings.Contains(s, "Message sent.") {
		t.Fatalf("msg failed: code=%d out=%s err=%s", code, s, e)
	}
	if code, s, e := runCmd("shutdown", "--delay", "60", "--msg", "Desligando"); code != 0 || !strings.Contains(s, "Shutdown scheduled") {
		t.Fatalf("shutdown failed: code=%d out=%s err=%s", code, s, e)
	}
	if code, s, e := runCmd("shutdown", "--cancel"); code != 0 || !strings.Contains(s, "Shutdown cancelled.") {
		t.Fatalf("shutdown cancel failed: code=%d out=%s err=%s", code, s, e)
	}

	// Schedule commands
	if code, s, e := runCmd("schedule", "set", "--enable", "--daily-limit", "90", "--day", "monday", "--window", "14:00-18:00"); code != 0 || !strings.Contains(s, "Schedule updated.") {
		t.Fatalf("schedule set failed: code=%d out=%s err=%s", code, s, e)
	}
	if !rules.Enabled || rules.DailyLimitMinutes != 90 || len(rules.Windows["monday"]) != 1 {
		t.Fatalf("captured rules mismatch: %+v", rules)
	}

	if code, s, e := runCmd("schedule", "show"); code != 0 || !strings.Contains(s, "14:00-18:00") {
		t.Fatalf("schedule show failed: code=%d out=%s err=%s", code, s, e)
	}

	if code, s, e := runCmd("schedule", "add-time", "30"); code != 0 || !strings.Contains(s, "Added 30 minutes") {
		t.Fatalf("schedule add-time failed: code=%d out=%s err=%s", code, s, e)
	}

	if code, _, e := runCmd("schedule", "set", "--day", "monday", "--window", "invalido"); code != 1 || !strings.Contains(e, "janela inválida") {
		t.Fatalf("expected invalid window error, got code=%d err=%s", code, e)
	}
}
