using System.Text.Json;
using Gabiru.Service.Http;
using Gabiru.Service.Models;
using Gabiru.Service.Platform;
using Gabiru.Service.Services;

var isServiceMode = args.Any(a => string.Equals(a, "--service", StringComparison.OrdinalIgnoreCase));
var config = LoadAgentConfig();

if (string.IsNullOrWhiteSpace(config.Token))
{
    Console.Error.WriteLine("ERROR: Gabiru agent token is not configured. Set GABIRU_TOKEN or provide token in config.json.");
    Environment.ExitCode = 1;
    return;
}

var logger = new AgentLogger(config.DataDir);
var clock = new SystemClock();
var store = new StateStore(config, logger);
var scheduleStore = new ScheduleStore(config, logger);
ISystemController sys = OperatingSystem.IsWindows()
    ? new WindowsSystemController(config, logger)
    : new SimulatedSystemController(logger);

var lockWorker = new LockEnforcementWorker(store, sys, config, logger);
var scheduleWorker = new ScheduleWorker(store, scheduleStore, sys, lockWorker, clock, config, logger);
var server = new AgentHttpServer(config, store, scheduleStore, sys, lockWorker, scheduleWorker, clock, logger);

Task RunAgentAsync(CancellationToken ct)
{
    logger.Info($"Starting Gabiru.Service (platform={(OperatingSystem.IsWindows() ? "windows" : "simulated")}, dataDir={config.DataDir})");
    return Task.WhenAll(lockWorker.RunAsync(ct), scheduleWorker.RunAsync(ct), server.RunAsync(ct));
}

if (isServiceMode && OperatingSystem.IsWindows())
{
    WindowsServiceHost.Run(RunAgentAsync, () =>
    {
        lockWorker.TriggerCheck();
        scheduleWorker.TriggerCheck();
    });
}
else
{
    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        cts.Cancel();
    };
    await RunAgentAsync(cts.Token);
}

static AgentConfig LoadAgentConfig()
{
    var config = new AgentConfig();
    var envDataDir = Environment.GetEnvironmentVariable("GABIRU_DATA_DIR");
    if (!string.IsNullOrWhiteSpace(envDataDir))
    {
        config.DataDir = envDataDir.Trim();
    }

    var candidates = new[]
    {
        Path.Combine(config.DataDir, "config.json"),
        Path.Combine(AppContext.BaseDirectory, "config.json"),
        Path.Combine(Directory.GetCurrentDirectory(), "config.json")
    };

    foreach (var path in candidates)
    {
        if (!File.Exists(path))
        {
            continue;
        }

        var json = File.ReadAllText(path);
        var loaded = JsonSerializer.Deserialize<AgentConfig>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        });
        if (loaded is not null)
        {
            if (!string.IsNullOrWhiteSpace(loaded.ListenUrl)) config.ListenUrl = loaded.ListenUrl;
            if (!string.IsNullOrWhiteSpace(loaded.Token)) config.Token = loaded.Token;
            if (!string.IsNullOrWhiteSpace(loaded.DataDir) && string.IsNullOrWhiteSpace(envDataDir)) config.DataDir = loaded.DataDir;
            if (loaded.LockPollIntervalMs > 0) config.LockPollIntervalMs = loaded.LockPollIntervalMs;
            if (loaded.SchedulePollIntervalMs > 0) config.SchedulePollIntervalMs = loaded.SchedulePollIntervalMs;
            if (!string.IsNullOrWhiteSpace(loaded.LockMode)) config.LockMode = loaded.LockMode;
            if (!string.IsNullOrWhiteSpace(loaded.UiExecutablePath)) config.UiExecutablePath = loaded.UiExecutablePath;
        }
        break;
    }

    var envToken = Environment.GetEnvironmentVariable("GABIRU_TOKEN");
    if (!string.IsNullOrWhiteSpace(envToken))
    {
        config.Token = envToken.Trim();
    }

    var envListenUrl = Environment.GetEnvironmentVariable("GABIRU_LISTEN_URL");
    if (!string.IsNullOrWhiteSpace(envListenUrl))
    {
        config.ListenUrl = envListenUrl.Trim();
    }

    var envPollMs = Environment.GetEnvironmentVariable("GABIRU_POLL_MS");
    if (int.TryParse(envPollMs, out var pollMs) && pollMs > 0)
    {
        config.LockPollIntervalMs = pollMs;
    }

    var envSchedulePollMs = Environment.GetEnvironmentVariable("GABIRU_SCHEDULE_POLL_MS");
    if (int.TryParse(envSchedulePollMs, out var schedulePollMs) && schedulePollMs > 0)
    {
        config.SchedulePollIntervalMs = schedulePollMs;
    }

    var envLockMode = Environment.GetEnvironmentVariable("GABIRU_LOCK_MODE");
    if (!string.IsNullOrWhiteSpace(envLockMode))
    {
        config.LockMode = envLockMode.Trim();
    }

    var envUiPath = Environment.GetEnvironmentVariable("GABIRU_UI_PATH");
    if (!string.IsNullOrWhiteSpace(envUiPath))
    {
        config.UiExecutablePath = envUiPath.Trim();
    }

    return config;
}
