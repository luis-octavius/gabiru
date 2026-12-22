package client

import (
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
)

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
			_ = json.NewEncoder(w).Encode(StatusResponse{
				Locked:        false,
				ActiveUser:    &user,
				SessionLocked: false,
				UptimeSeconds: 120,
				Platform:      "windows",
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
	if st.Platform != "windows" || st.ActiveUser == nil || *st.ActiveUser != "filho" {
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
}
