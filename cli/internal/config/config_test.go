package config

import (
	"os"
	"path/filepath"
	"testing"
)

func TestNormalizeHost(t *testing.T) {
	cases := []struct {
		in   string
		want string
	}{
		{"100.64.0.10:5874", "http://100.64.0.10:5874"},
		{"http://127.0.0.1:5874/", "http://127.0.0.1:5874"},
		{"https://pc-filho.ts.net/", "https://pc-filho.ts.net"},
		{"   ", ""},
	}

	for _, tc := range cases {
		if got := NormalizeHost(tc.in); got != tc.want {
			t.Errorf("NormalizeHost(%q) = %q, want %q", tc.in, got, tc.want)
		}
	}
}

func TestSaveLoadAndEnvOverrides(t *testing.T) {
	tmpDir := t.TempDir()
	t.Setenv("XDG_CONFIG_HOME", tmpDir)
	t.Setenv("GABIRU_HOST", "")
	t.Setenv("GABIRU_TOKEN", "")

	want := Config{
		Host:  "http://100.64.0.12:5874",
		Token: "abc123token",
	}
	if err := Save(want); err != nil {
		t.Fatalf("Save failed: %v", err)
	}

	expectedPath := filepath.Join(tmpDir, "gabiru", "config.json")
	if _, err := os.Stat(expectedPath); err != nil {
		t.Fatalf("expected config file at %s: %v", expectedPath, err)
	}

	got, err := Load()
	if err != nil {
		t.Fatalf("Load failed: %v", err)
	}
	if got != want {
		t.Fatalf("Load() = %+v, want %+v", got, want)
	}

	t.Setenv("GABIRU_HOST", "http://override:5874")
	t.Setenv("GABIRU_TOKEN", "override-token")
	overridden, err := Load()
	if err != nil {
		t.Fatalf("Load with env override failed: %v", err)
	}
	if overridden.Host != "http://override:5874" || overridden.Token != "override-token" {
		t.Fatalf("unexpected override result: %+v", overridden)
	}
}
