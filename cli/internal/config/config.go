package config

import (
	"encoding/json"
	"errors"
	"os"
	"path/filepath"
	"strings"
)

type Config struct {
	Host  string `json:"host"`
	Token string `json:"token"`
}

func DefaultPath() (string, error) {
	dir, err := os.UserConfigDir()
	if err != nil {
		return "", err
	}
	return filepath.Join(dir, "gabiru", "config.json"), nil
}

func Load() (Config, error) {
	var cfg Config

	path, err := DefaultPath()
	if err == nil {
		data, readErr := os.ReadFile(path)
		if readErr == nil {
			if unmarshalErr := json.Unmarshal(data, &cfg); unmarshalErr != nil {
				return cfg, unmarshalErr
			}
		} else if !errors.Is(readErr, os.ErrNotExist) {
			return cfg, readErr
		}
	}

	if envHost := strings.TrimSpace(os.Getenv("GABIRU_HOST")); envHost != "" {
		cfg.Host = envHost
	}
	if envToken := strings.TrimSpace(os.Getenv("GABIRU_TOKEN")); envToken != "" {
		cfg.Token = envToken
	}

	return cfg, nil
}

func Save(cfg Config) error {
	path, err := DefaultPath()
	if err != nil {
		return err
	}

	if err := os.MkdirAll(filepath.Dir(path), 0o700); err != nil {
		return err
	}

	data, err := json.MarshalIndent(cfg, "", "  ")
	if err != nil {
		return err
	}

	return os.WriteFile(path, data, 0o600)
}

func NormalizeHost(host string) string {
	host = strings.TrimSpace(host)
	host = strings.TrimRight(host, "/")
	if host == "" {
		return ""
	}
	if !strings.HasPrefix(host, "http://") && !strings.HasPrefix(host, "https://") {
		host = "http://" + host
	}
	return host
}
