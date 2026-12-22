package client

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"strings"
	"time"
)

type StatusResponse struct {
	Locked                bool       `json:"locked"`
	LockReason            *string    `json:"lockReason"`
	LockedAtUtc           *time.Time `json:"lockedAtUtc"`
	PendingShutdownAtUtc  *time.Time `json:"pendingShutdownAtUtc"`
	ActiveUser            *string    `json:"activeUser"`
	SessionLocked         bool       `json:"sessionLocked"`
	UptimeSeconds         int64      `json:"uptimeSeconds"`
	Platform              string     `json:"platform"`
	ManualLocked          bool       `json:"manualLocked"`
	ScheduleLocked        bool       `json:"scheduleLocked"`
	ScheduleEnabled       bool       `json:"scheduleEnabled"`
	UsedMinutesToday      int        `json:"usedMinutesToday"`
	DailyLimitMinutes     int        `json:"dailyLimitMinutes"`
	BonusMinutesToday     int        `json:"bonusMinutesToday"`
	RemainingMinutesToday *int       `json:"remainingMinutesToday"`
}

type TimeWindow struct {
	Start string `json:"start"`
	End   string `json:"end"`
}

type ScheduleRules struct {
	Enabled           bool                    `json:"enabled"`
	DailyLimitMinutes int                     `json:"dailyLimitMinutes"`
	WarningMinutes    []int                   `json:"warningMinutes"`
	Windows           map[string][]TimeWindow `json:"windows"`
}

type ScheduleResponse struct {
	Rules                 ScheduleRules `json:"rules"`
	UsedMinutesToday      int           `json:"usedMinutesToday"`
	BonusMinutesToday     int           `json:"bonusMinutesToday"`
	RemainingMinutesToday *int          `json:"remainingMinutesToday"`
}

type AddTimeRequest struct {
	Minutes int `json:"minutes"`
}

type ActionResponse struct {
	Ok      bool   `json:"ok"`
	Message string `json:"message"`
}

type LockRequest struct {
	Reason string `json:"reason,omitempty"`
}

type MessageRequest struct {
	Message        string `json:"message"`
	Title          string `json:"title,omitempty"`
	TimeoutSeconds int    `json:"timeoutSeconds,omitempty"`
}

type ShutdownRequest struct {
	DelaySeconds int    `json:"delaySeconds"`
	Message      string `json:"message,omitempty"`
}

type Client struct {
	baseURL string
	token   string
	http    *http.Client
}

func New(baseURL, token string) (*Client, error) {
	baseURL = strings.TrimRight(strings.TrimSpace(baseURL), "/")
	token = strings.TrimSpace(token)
	if baseURL == "" {
		return nil, errors.New("host não configurado (use 'gabiru config set --host <url> --token <token>' ou --host)")
	}
	if token == "" {
		return nil, errors.New("token não configurado (use 'gabiru config set --host <url> --token <token>' ou --token)")
	}

	return &Client{
		baseURL: baseURL,
		token:   token,
		http:    &http.Client{Timeout: 10 * time.Second},
	}, nil
}

func (c *Client) Status() (StatusResponse, error) {
	var out StatusResponse
	err := c.doJSON(http.MethodGet, "/api/v1/status", nil, &out)
	return out, err
}

func (c *Client) Lock(reason string) (ActionResponse, error) {
	var out ActionResponse
	err := c.doJSON(http.MethodPost, "/api/v1/lock", LockRequest{Reason: reason}, &out)
	return out, err
}

func (c *Client) Unlock() (ActionResponse, error) {
	var out ActionResponse
	err := c.doJSON(http.MethodPost, "/api/v1/unlock", nil, &out)
	return out, err
}

func (c *Client) SendMessage(title, message string, timeoutSeconds int) (ActionResponse, error) {
	var out ActionResponse
	err := c.doJSON(http.MethodPost, "/api/v1/message", MessageRequest{
		Title:          title,
		Message:        message,
		TimeoutSeconds: timeoutSeconds,
	}, &out)
	return out, err
}

func (c *Client) Shutdown(delaySeconds int, message string) (ActionResponse, error) {
	var out ActionResponse
	err := c.doJSON(http.MethodPost, "/api/v1/shutdown", ShutdownRequest{
		DelaySeconds: delaySeconds,
		Message:      message,
	}, &out)
	return out, err
}

func (c *Client) CancelShutdown() (ActionResponse, error) {
	var out ActionResponse
	err := c.doJSON(http.MethodPost, "/api/v1/shutdown/cancel", nil, &out)
	return out, err
}

func (c *Client) GetSchedule() (ScheduleResponse, error) {
	var out ScheduleResponse
	err := c.doJSON(http.MethodGet, "/api/v1/schedule", nil, &out)
	return out, err
}

func (c *Client) SetSchedule(rules ScheduleRules) (ActionResponse, error) {
	var out ActionResponse
	err := c.doJSON(http.MethodPut, "/api/v1/schedule", rules, &out)
	return out, err
}

func (c *Client) AddTime(minutes int) (ActionResponse, error) {
	var out ActionResponse
	err := c.doJSON(http.MethodPost, "/api/v1/schedule/add-time", AddTimeRequest{Minutes: minutes}, &out)
	return out, err
}

func (c *Client) doJSON(method, path string, body any, target any) error {
	var bodyReader io.Reader
	if body != nil {
		raw, err := json.Marshal(body)
		if err != nil {
			return fmt.Errorf("erro ao serializar requisição: %w", err)
		}
		bodyReader = bytes.NewReader(raw)
	}

	req, err := http.NewRequest(method, c.baseURL+path, bodyReader)
	if err != nil {
		return fmt.Errorf("URL inválida: %w", err)
	}

	req.Header.Set("Authorization", "Bearer "+c.token)
	if body != nil {
		req.Header.Set("Content-Type", "application/json")
	}

	resp, err := c.http.Do(req)
	if err != nil {
		return fmt.Errorf("não foi possível conectar ao agente em %s (PC desligado ou Tailscale/rede inacessível): %w", c.baseURL, err)
	}
	defer resp.Body.Close()

	respBytes, err := io.ReadAll(resp.Body)
	if err != nil {
		return fmt.Errorf("erro ao ler resposta do agente: %w", err)
	}

	if resp.StatusCode == http.StatusUnauthorized {
		return errors.New("autenticação recusada (401): verifique se o token está correto")
	}

	if resp.StatusCode < 200 || resp.StatusCode >= 300 {
		var actionErr ActionResponse
		if json.Unmarshal(respBytes, &actionErr) == nil && actionErr.Message != "" {
			return fmt.Errorf("erro do agente (%d): %s", resp.StatusCode, actionErr.Message)
		}
		return fmt.Errorf("erro inesperado do agente (%d): %s", resp.StatusCode, strings.TrimSpace(string(respBytes)))
	}

	if target != nil && len(respBytes) > 0 {
		if err := json.Unmarshal(respBytes, target); err != nil {
			return fmt.Errorf("resposta JSON inválida do agente: %w", err)
		}
	}

	return nil
}
