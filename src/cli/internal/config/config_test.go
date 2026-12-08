package config_test

import (
	"errors"
	"os"
	"path/filepath"
	"testing"

	"altinn.studio/studioctl/internal/config"
)

// newTestFlags creates Flags with only home specified, other fields use defaults.
func newTestFlags(home string) config.Flags {
	return config.Flags{Home: home, SocketDir: "", Verbose: false}
}

// newTestFlagsWithVerbose creates Flags with home and verbose level.
func newTestFlagsWithVerbose(home string, verbose bool) config.Flags {
	return config.Flags{Home: home, SocketDir: "", Verbose: verbose}
}

func TestIsTruthyEnv(t *testing.T) {
	t.Parallel()

	tests := []struct {
		value string
		want  bool
	}{
		{value: "", want: false},
		{value: "0", want: false},
		{value: "false", want: false},
		{value: "1", want: true},
		{value: "true", want: true},
		{value: "TRUE", want: true},
	}

	for _, tt := range tests {
		t.Run(tt.value, func(t *testing.T) {
			t.Parallel()
			got := config.IsTruthyEnv(tt.value)
			if got != tt.want {
				t.Fatalf("IsTruthyEnv(%q) = %v, want %v", tt.value, got, tt.want)
			}
		})
	}
}

func TestIsCI(t *testing.T) {
	t.Setenv(config.EnvCI, "true")

	if !config.IsCI() {
		t.Fatalf("IsCI() = false, want true")
	}
}

func TestNew(t *testing.T) {
	t.Parallel()

	t.Run("default home", func(t *testing.T) {
		t.Parallel()
		tempDir := t.TempDir()

		cfg, err := config.New(newTestFlags(tempDir), "test-version")
		if err != nil {
			t.Fatalf("New() error = %v", err)
		}

		if cfg.Home != tempDir {
			t.Errorf("Home = %q, want %q", cfg.Home, tempDir)
		}
	})

	t.Run("socket dir defaults to home", func(t *testing.T) {
		t.Parallel()
		tempDir := t.TempDir()

		cfg, err := config.New(newTestFlags(tempDir), "test-version")
		if err != nil {
			t.Fatalf("New() error = %v", err)
		}

		if cfg.SocketDir != cfg.Home {
			t.Errorf("SocketDir = %q, want %q (same as Home)", cfg.SocketDir, cfg.Home)
		}
	})

	t.Run("verbose flag", func(t *testing.T) {
		t.Parallel()
		tempDir := t.TempDir()

		cfg, err := config.New(newTestFlagsWithVerbose(tempDir, true), "test-version")
		if err != nil {
			t.Fatalf("New() error = %v", err)
		}

		if !cfg.Verbose {
			t.Error("Verbose should be true when flag is set")
		}
	})
}

func TestUpdateCheckCachePath(t *testing.T) {
	t.Parallel()

	cfg := &config.Config{Home: filepath.Join("some", "home")}
	want := filepath.Join("some", "home", "update-check.yaml")
	if got := cfg.UpdateCheckCachePath(); got != want {
		t.Errorf("UpdateCheckCachePath() = %q, want %q", got, want)
	}
}

func TestAgentSkillsDir(t *testing.T) {
	t.Parallel()

	cfg := &config.Config{Home: filepath.Join("some", "home")}
	want := filepath.Join("some", "home", "agent", "skills")
	if got := cfg.AgentSkillsDir(); got != want {
		t.Errorf("AgentSkillsDir() = %q, want %q", got, want)
	}
}

func TestNewWithCustomHome(t *testing.T) {
	t.Parallel()

	tempDir := t.TempDir()
	customHome := filepath.Join(tempDir, "custom-home")

	cfg, err := config.New(newTestFlags(customHome), "1.0.0")
	if err != nil {
		t.Fatalf("New() error = %v", err)
	}

	if cfg.Home != customHome {
		t.Errorf("Home = %q, want %q", cfg.Home, customHome)
	}

	// Verify directories were created
	dirs := []string{cfg.Home, cfg.SocketDir, cfg.LogDir, cfg.DataDir, cfg.BinDir}
	for _, dir := range dirs {
		if _, err := os.Stat(dir); os.IsNotExist(err) {
			t.Errorf("Directory %q was not created", dir)
		}
	}
}

func TestInstallationsWithDifferentHomesShareTheEnvironmentLeases(t *testing.T) {
	t.Parallel()

	tempDir := t.TempDir()
	user, err := config.New(newTestFlags(filepath.Join(tempDir, "user")), "1.0.0")
	if err != nil {
		t.Fatalf("New() error = %v", err)
	}
	dev, err := config.New(newTestFlags(filepath.Join(tempDir, "dev-home")), "1.0.0")
	if err != nil {
		t.Fatalf("New() error = %v", err)
	}

	if user.EnvLeasesDir() != dev.EnvLeasesDir() || user.EnvLockPath() != dev.EnvLockPath() {
		t.Fatalf("leases %q and %q, locks %q and %q; want each shared", user.EnvLeasesDir(), dev.EnvLeasesDir(),
			user.EnvLockPath(), dev.EnvLockPath())
	}
}

func TestNewWithAHomeFlagWorksWithoutAUserConfigDirectory(t *testing.T) {
	t.Setenv("HOME", "")
	t.Setenv("XDG_CONFIG_HOME", "")
	t.Setenv("APPDATA", "")
	home := filepath.Join(t.TempDir(), "home")

	cfg, err := config.New(newTestFlags(home), "1.0.0")
	if err != nil {
		t.Fatalf("New() error = %v", err)
	}
	if want := filepath.Join(home, "env", "leases"); cfg.EnvLeasesDir() != want {
		t.Fatalf("EnvLeasesDir() = %q, want %q", cfg.EnvLeasesDir(), want)
	}
	if _, err := config.NewDoctorFallback(newTestFlags(home), "1.0.0"); err != nil {
		t.Fatalf("NewDoctorFallback() error = %v", err)
	}
}

// Tests that use t.Setenv cannot use t.Parallel.
func TestNewWithEnvHome(t *testing.T) {
	tempDir := t.TempDir()
	envHome := filepath.Join(tempDir, "env-home")
	t.Setenv(config.EnvHome, envHome)

	cfg, err := config.New(newTestFlags(""), "1.0.0")
	if err != nil {
		t.Fatalf("New() error = %v", err)
	}

	if cfg.Home != envHome {
		t.Errorf("Home = %q, want %q", cfg.Home, envHome)
	}
}

func TestNewWithEnvSocketDir(t *testing.T) {
	tempDir := t.TempDir()
	home := filepath.Join(tempDir, "home")
	socketDir := filepath.Join(tempDir, "sockets")
	t.Setenv(config.EnvSocketDir, socketDir)

	cfg, err := config.New(newTestFlags(home), "1.0.0")
	if err != nil {
		t.Fatalf("New() error = %v", err)
	}

	if cfg.SocketDir != socketDir {
		t.Errorf("SocketDir = %q, want %q", cfg.SocketDir, socketDir)
	}
	if cfg.StudioctlServerLockPath() != filepath.Join(socketDir, config.StudioctlServerName+".lock") {
		t.Errorf("StudioctlServerLockPath() = %q, want lock in socket dir", cfg.StudioctlServerLockPath())
	}
	if cfg.BoundTopologyConfigDir() != filepath.Join(cfg.DataDir, "generated", "topology") {
		t.Errorf("BoundTopologyConfigDir() = %q, want generated topology dir in data dir", cfg.BoundTopologyConfigDir())
	}
	if cfg.BoundTopologyConfigPath() != filepath.Join(cfg.DataDir, "generated", "topology", "result.json") {
		t.Errorf(
			"BoundTopologyConfigPath() = %q, want generated topology config in data dir",
			cfg.BoundTopologyConfigPath(),
		)
	}
	if cfg.BoundTopologyBaseConfigPath() != filepath.Join(
		cfg.DataDir,
		"generated",
		"topology",
		"env.json",
	) {
		t.Errorf(
			"BoundTopologyBaseConfigPath() = %q, want generated base topology config in data dir",
			cfg.BoundTopologyBaseConfigPath(),
		)
	}
}

func TestNewDoctorFallback(t *testing.T) {
	t.Run("does not create directories", func(t *testing.T) {
		tempDir := t.TempDir()
		home := filepath.Join(tempDir, "fallback-home")

		cfg, err := config.NewDoctorFallback(newTestFlags(home), "1.0.0")
		if err != nil {
			t.Fatalf("NewDoctorFallback() error = %v", err)
		}

		if cfg.Home != home {
			t.Errorf("Home = %q, want %q", cfg.Home, home)
		}
		if cfg.SocketDir != home {
			t.Errorf("SocketDir = %q, want %q (same as Home)", cfg.SocketDir, home)
		}
		if _, err := os.Stat(home); !os.IsNotExist(err) {
			t.Errorf("home directory should not be created in fallback mode, stat err = %v", err)
		}
	})

	t.Run("resolves env overrides", func(t *testing.T) {
		tempDir := t.TempDir()
		envHome := filepath.Join(tempDir, "env-home")
		envSocket := filepath.Join(tempDir, "env-socket")
		t.Setenv(config.EnvHome, envHome)
		t.Setenv(config.EnvSocketDir, envSocket)

		cfg, err := config.NewDoctorFallback(newTestFlags(""), "1.0.0")
		if err != nil {
			t.Fatalf("NewDoctorFallback() error = %v", err)
		}

		if cfg.Home != envHome {
			t.Errorf("Home = %q, want %q", cfg.Home, envHome)
		}
		if cfg.SocketDir != envSocket {
			t.Errorf("SocketDir = %q, want %q", cfg.SocketDir, envSocket)
		}
	})
}

func TestNew_RelativeSocketDirFlagIsResolvedToAbsolute(t *testing.T) {
	tempDir := t.TempDir()
	t.Chdir(tempDir)

	home := filepath.Join(tempDir, "home")
	cfg, err := config.NewDoctorFallback(config.Flags{
		Home:      home,
		SocketDir: "sockets",
	}, "1.0.0")
	if err != nil {
		t.Fatalf("NewDoctorFallback() error = %v", err)
	}

	want := filepath.Join(tempDir, "sockets")
	if cfg.SocketDir != want {
		t.Errorf("SocketDir = %q, want %q", cfg.SocketDir, want)
	}
}

func TestNew_EnvRelativeSocketDirIsResolvedToAbsolute(t *testing.T) {
	tempDir := t.TempDir()
	t.Chdir(tempDir)
	t.Setenv(config.EnvSocketDir, "env-socket")

	home := filepath.Join(tempDir, "home")
	cfg, err := config.NewDoctorFallback(newTestFlags(home), "1.0.0")
	if err != nil {
		t.Fatalf("NewDoctorFallback() error = %v", err)
	}

	want := filepath.Join(tempDir, "env-socket")
	if cfg.SocketDir != want {
		t.Errorf("SocketDir = %q, want %q", cfg.SocketDir, want)
	}
}

func TestAppSecretsDir(t *testing.T) {
	t.Parallel()

	cfg := &config.Config{Home: filepath.Join(string(filepath.Separator), "home")}

	got, err := cfg.AppSecretsDir("ttd/my-app")
	if err != nil {
		t.Fatalf("AppSecretsDir() error = %v", err)
	}
	want := filepath.Join(string(filepath.Separator), "home", "apps", "ttd", "my-app", "secrets")
	if got != want {
		t.Fatalf("AppSecretsDir() = %q, want %q", got, want)
	}

	keys, err := cfg.AppKeysDir("ttd/my-app")
	if err != nil {
		t.Fatalf("AppKeysDir() error = %v", err)
	}
	if keys != filepath.Join(filepath.Dir(want), "keys") {
		t.Fatalf("AppKeysDir() = %q, want the keys directory beside secrets", keys)
	}

	// Two segments, so ids that a separator would flatten to the same name stay apart.
	other, err := cfg.AppSecretsDir("ttd-my/app")
	if err != nil {
		t.Fatalf("AppSecretsDir() error = %v", err)
	}
	if other == got {
		t.Fatalf("AppSecretsDir() gave the same directory for two different app ids: %q", got)
	}

	for _, bad := range []string{"noslash", "/app", "org/", "../x", "org/..", `org/a\b`, "a/b/c"} {
		if _, err := cfg.AppSecretsDir(bad); !errors.Is(err, config.ErrInvalidAppID) {
			t.Errorf("AppSecretsDir(%q) error = %v, want ErrInvalidAppID", bad, err)
		}
	}
}
