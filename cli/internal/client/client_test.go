package client

import (
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
)

func TestClientValidationErrors(t *testing.T) {
	if _, err := New("", "token"); err == nil {
		t.Fatal("expected error when host is empty")
	}
	if _, err := New("http://127.0.0.1:5874", ""); err == nil {
		t.Fatal("expected error when token is empty")
	}

	c, err := New("http://127.0.0.1:1", "tok")
	if err != nil {
		t.Fatalf("New failed: %v", err)
	}
	if _, err := c.Status(); err == nil || !strings.Contains(err.Error(), "não foi possível conectar") {
		t.Fatalf("expected connection error, got %v", err)
	}
}

func TestClientAuthAndCommands(t *testing.T) {
	const validToken = "super-secret-token"

	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Header.Get("Authorization") != "Bearer "+validToken {
			w.WriteHeader(http.StatusUnauthorized)
			_ = json.NewEncoder(w).Encode(ActionResponse{Ok: false, Message: "Unauthorized"})
			return
		}

		w.Header().Set("Content-Type", "application/json")
		switch {
		case r.Method == http.MethodGet && r.URL.Path == "/api/v1/status":
			user := "filho"
			rem := 45
			_ = json.NewEncoder(w).Encode(StatusResponse{
				Locked:                false,
				ActiveUser:            &user,
				SessionLocked:         false,
				UptimeSeconds:         120,
				Platform:              "windows",
				ScheduleEnabled:       true,
				UsedMinutesToday:      15,
				DailyLimitMinutes:     60,
				RemainingMinutesToday: &rem,
			})
		case r.Method == http.MethodPost && r.URL.Path == "/api/v1/lock":
			var req LockRequest
			_ = json.NewDecoder(r.Body).Decode(&req)
			_ = json.NewEncoder(w).Encode(ActionResponse{Ok: true, Message: "Locked: " + req.Reason})
		case r.Method == http.MethodPost && r.URL.Path == "/api/v1/unlock":
			_ = json.NewEncoder(w).Encode(ActionResponse{Ok: true, Message: "Unlocked."})
		case r.Method == http.MethodPost && r.URL.Path == "/api/v1/message":
			var req MessageRequest
			_ = json.NewDecoder(r.Body).Decode(&req)
			_ = json.NewEncoder(w).Encode(ActionResponse{Ok: true, Message: req.Title + ": " + req.Message})
		case r.Method == http.MethodPost && r.URL.Path == "/api/v1/shutdown":
			var req ShutdownRequest
			_ = json.NewDecoder(r.Body).Decode(&req)
			_ = json.NewEncoder(w).Encode(ActionResponse{Ok: true, Message: "Shutdown scheduled"})
		case r.Method == http.MethodPost && r.URL.Path == "/api/v1/shutdown/cancel":
			_ = json.NewEncoder(w).Encode(ActionResponse{Ok: true, Message: "Shutdown cancelled."})
		case r.Method == http.MethodGet && r.URL.Path == "/api/v1/schedule":
			rem := 45
			_ = json.NewEncoder(w).Encode(ScheduleResponse{
				Rules: ScheduleRules{
					Enabled:           true,
					DailyLimitMinutes: 60,
					WarningMinutes:    []int{10, 5, 1},
					Windows: map[string][]TimeWindow{
						"monday": {{Start: "14:00", End: "18:00"}},
					},
				},
				UsedMinutesToday:      15,
				BonusMinutesToday:     0,
				RemainingMinutesToday: &rem,
			})
		case r.Method == http.MethodPut && r.URL.Path == "/api/v1/schedule":
			var rules ScheduleRules
			if err := json.NewDecoder(r.Body).Decode(&rules); err != nil || rules.DailyLimitMinutes < 0 {
				w.WriteHeader(http.StatusBadRequest)
				_ = json.NewEncoder(w).Encode(ActionResponse{Ok: false, Message: "Invalid rules"})
				return
			}
			_ = json.NewEncoder(w).Encode(ActionResponse{Ok: true, Message: "Schedule updated."})
		case r.Method == http.MethodPost && r.URL.Path == "/api/v1/schedule/add-time":
			var req AddTimeRequest
			_ = json.NewDecoder(r.Body).Decode(&req)
			if req.Minutes <= 0 {
				w.WriteHeader(http.StatusBadRequest)
				_ = json.NewEncoder(w).Encode(ActionResponse{Ok: false, Message: "Minutes must be positive."})
				return
			}
			_ = json.NewEncoder(w).Encode(ActionResponse{Ok: true, Message: "Added minutes."})
		default:
			w.WriteHeader(http.StatusNotFound)
		}
	}))
	defer srv.Close()

	badClient, err := New(srv.URL, "wrong-token")
	if err != nil {
		t.Fatalf("New failed: %v", err)
	}
	if _, err := badClient.Status(); err == nil || !strings.Contains(err.Error(), "401") {
		t.Fatalf("expected 401 error, got %v", err)
	}

	c, err := New(srv.URL, validToken)
	if err != nil {
		t.Fatalf("New failed: %v", err)
	}

	st, err := c.Status()
	if err != nil {
		t.Fatalf("Status failed: %v", err)
	}
	if st.Platform != "windows" || st.ActiveUser == nil || *st.ActiveUser != "filho" || !st.ScheduleEnabled {
		t.Fatalf("unexpected status: %+v", st)
	}

	lockRes, err := c.Lock("Hora de dormir")
	if err != nil || !lockRes.Ok || !strings.Contains(lockRes.Message, "Hora de dormir") {
		t.Fatalf("unexpected lock result: %+v, err=%v", lockRes, err)
	}

	msgRes, err := c.SendMessage("Pai", "Desligando em 5 min", 10)
	if err != nil || !msgRes.Ok || !strings.Contains(msgRes.Message, "Pai: Desligando em 5 min") {
		t.Fatalf("unexpected msg result: %+v, err=%v", msgRes, err)
	}

	shutRes, err := c.Shutdown(60, "Boa noite")
	if err != nil || !shutRes.Ok {
		t.Fatalf("unexpected shutdown result: %+v, err=%v", shutRes, err)
	}

	cancelRes, err := c.CancelShutdown()
	if err != nil || !cancelRes.Ok {
		t.Fatalf("unexpected cancel shutdown result: %+v, err=%v", cancelRes, err)
	}

	unlockRes, err := c.Unlock()
	if err != nil || !unlockRes.Ok {
		t.Fatalf("unexpected unlock result: %+v, err=%v", unlockRes, err)
	}

	sched, err := c.GetSchedule()
	if err != nil || !sched.Rules.Enabled || sched.Rules.DailyLimitMinutes != 60 {
		t.Fatalf("unexpected schedule: %+v, err=%v", sched, err)
	}

	if res, err := c.SetSchedule(ScheduleRules{Enabled: true, DailyLimitMinutes: 90}); err != nil || !res.Ok {
		t.Fatalf("SetSchedule failed: %+v, err=%v", res, err)
	}

	if _, err := c.SetSchedule(ScheduleRules{DailyLimitMinutes: -1}); err == nil || !strings.Contains(err.Error(), "400") {
		t.Fatalf("expected 400 error for invalid schedule, got %v", err)
	}

	if res, err := c.AddTime(30); err != nil || !res.Ok {
		t.Fatalf("AddTime failed: %+v, err=%v", res, err)
	}
}
