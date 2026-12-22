using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Gabiru.Service.Http;
using Gabiru.Service.Models;
using Gabiru.Service.Services;
using Gabiru.Service.Tests;
using Gabiru.UI;

var passed = 0;
var failed = 0;

void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new Exception($"Assertion failed: {message}");
    }
}

async Task RunTestAsync(string name, Func<Task> test)
{
    try
    {
        await test();
        passed++;
        Console.WriteLine($"[PASS] {name}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.Error.WriteLine($"[FAIL] {name}: {ex.Message}");
    }
}

void RunSyncTest(string name, Action test) => RunTestAsync(name, () =>
{
    test();
    return Task.CompletedTask;
}).GetAwaiter().GetResult();

string CreateTempDir()
{
    var path = Path.Combine(Path.GetTempPath(), "gabiru-tests-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(path);
    return path;
}

RunSyncTest("ScheduleStore_ValidatesRulesAndPersists", () =>
{
    var invalidStartAfterEnd = new ScheduleRules
    {
        Enabled = true,
        Windows = new Dictionary<string, List<TimeWindow>>
        {
            ["monday"] = new() { new TimeWindow("18:00", "14:00") }
        }
    };
    Assert(!ScheduleStore.Validate(invalidStartAfterEnd, out var err1) && err1.Contains("earlier"), "start >= end should fail");

    var invalidDay = new ScheduleRules
    {
        Windows = new Dictionary<string, List<TimeWindow>>
        {
            ["funday"] = new() { new TimeWindow("10:00", "12:00") }
        }
    };
    Assert(!ScheduleStore.Validate(invalidDay, out var err2) && err2.Contains("Invalid day"), "invalid day should fail");

    var dir = CreateTempDir();
    try
    {
        var cfg = new AgentConfig { DataDir = dir, Token = "t" };
        var logger = new AgentLogger(dir);
        var store1 = new ScheduleStore(cfg, logger);

        var valid = new ScheduleRules
        {
            Enabled = true,
            DailyLimitMinutes = 90,
            WarningMinutes = new() { 10, 5, 1 },
            Windows = new Dictionary<string, List<TimeWindow>>
            {
                ["monday"] = new() { new TimeWindow("14:00", "18:00") }
            }
        };
        Assert(ScheduleStore.Validate(valid, out _), "valid rules should pass");
        store1.Save(valid);

        var store2 = new ScheduleStore(cfg, logger);
        var loaded = store2.GetSnapshot();
        Assert(loaded.Enabled && loaded.DailyLimitMinutes == 90, "reloaded rules should match");
        Assert(loaded.Windows.ContainsKey("monday") && loaded.Windows["monday"].Count == 1, "reloaded window should match");
    }
    finally
    {
        Directory.Delete(dir, true);
    }
});

RunSyncTest("ScheduleEvaluator_DisabledDoesNotLock", () =>
{
    var rules = new ScheduleRules { Enabled = false, DailyLimitMinutes = 1 };
    var state = new AgentState { UsageDate = "2026-12-22", UsedSecondsToday = 600 };
    var now = new DateTimeOffset(2026, 12, 22, 23, 0, 0, TimeSpan.FromHours(-3));

    var res = ScheduleEvaluator.Evaluate(rules, state, now, 60, sessionActive: true);
    Assert(!res.ShouldLock && !state.IsScheduleLocked, "disabled schedule should not lock");
    Assert(state.UsedSecondsToday == 660, $"active session still tracks usage (got {state.UsedSecondsToday})");
});

RunSyncTest("ScheduleEvaluator_TracksUsageOnlyWhenSessionActive", () =>
{
    var rules = new ScheduleRules { Enabled = true, DailyLimitMinutes = 60 };
    var state = new AgentState();
    var now = new DateTimeOffset(2026, 12, 22, 15, 0, 0, TimeSpan.FromHours(-3));

    ScheduleEvaluator.Evaluate(rules, state, now, 30, sessionActive: true);
    ScheduleEvaluator.Evaluate(rules, state, now.AddSeconds(30), 30, sessionActive: false);
    Assert(state.UsedSecondsToday == 30, $"expected 30s, got {state.UsedSecondsToday}s");
});

RunSyncTest("ScheduleEvaluator_WindowLockAndAutoUnlock", () =>
{
    var rules = new ScheduleRules
    {
        Enabled = true,
        Windows = new Dictionary<string, List<TimeWindow>>
        {
            ["tuesday"] = new() { new TimeWindow("14:00", "18:00") }
        }
    };
    var state = new AgentState();

    // Tuesday 13:30 -> outside window
    var t1 = new DateTimeOffset(2026, 12, 22, 13, 30, 0, TimeSpan.FromHours(-3));
    var r1 = ScheduleEvaluator.Evaluate(rules, state, t1, 0, sessionActive: true);
    Assert(r1.ShouldLock && state.IsScheduleLocked, "13:30 should be locked");

    // Tuesday 14:15 -> inside window -> unlocks automatically
    var t2 = new DateTimeOffset(2026, 12, 22, 14, 15, 0, TimeSpan.FromHours(-3));
    var r2 = ScheduleEvaluator.Evaluate(rules, state, t2, 0, sessionActive: false);
    Assert(!r2.ShouldLock && !state.IsScheduleLocked, "14:15 should unlock");

    // Tuesday 18:00 -> end exclusive -> locks again
    var t3 = new DateTimeOffset(2026, 12, 22, 18, 0, 0, TimeSpan.FromHours(-3));
    var r3 = ScheduleEvaluator.Evaluate(rules, state, t3, 60, sessionActive: true);
    Assert(r3.ShouldLock && state.IsScheduleLocked, "18:00 should lock");
});

RunSyncTest("ScheduleEvaluator_DailyLimitAndBonusTime", () =>
{
    var rules = new ScheduleRules { Enabled = true, DailyLimitMinutes = 30 };
    var state = new AgentState { UsageDate = "2026-12-22", UsedSecondsToday = 29 * 60 };
    var now = new DateTimeOffset(2026, 12, 22, 15, 0, 0, TimeSpan.FromHours(-3));

    var r1 = ScheduleEvaluator.Evaluate(rules, state, now, 60, sessionActive: true);
    Assert(r1.ShouldLock && state.IsScheduleLocked, "30 min reached should lock");

    // Grant 15 bonus minutes -> should unlock
    state.BonusMinutesToday += 15;
    var r2 = ScheduleEvaluator.Evaluate(rules, state, now.AddSeconds(5), 0, sessionActive: false);
    Assert(!r2.ShouldLock && !state.IsScheduleLocked, "bonus time should unlock");
});

RunSyncTest("ScheduleEvaluator_WarningsFireOncePerMilestone", () =>
{
    var rules = new ScheduleRules
    {
        Enabled = true,
        DailyLimitMinutes = 30,
        WarningMinutes = new() { 10, 5, 1 }
    };
    var now = new DateTimeOffset(2026, 12, 22, 15, 0, 0, TimeSpan.FromHours(-3));
    var state = new AgentState { UsageDate = "2026-12-22", UsedSecondsToday = 20 * 60 };

    // 10 min remaining -> fires 10 min warning
    var r1 = ScheduleEvaluator.Evaluate(rules, state, now, 0, sessionActive: true);
    Assert(r1.Warnings.Count == 1 && r1.Warnings[0].Contains("10 minutos"), "10 min warning expected");

    // Same milestone on next tick -> should not repeat
    var r2 = ScheduleEvaluator.Evaluate(rules, state, now.AddSeconds(10), 10, sessionActive: true);
    Assert(r2.Warnings.Count == 0, "10 min warning should not repeat");

    // Jump to 1 min remaining -> fires 5 and 1 min warnings
    state.UsedSecondsToday = 29 * 60;
    var r3 = ScheduleEvaluator.Evaluate(rules, state, now.AddMinutes(9), 0, sessionActive: true);
    Assert(r3.Warnings.Count == 2, $"expected 2 warnings (1 and 5), got {r3.Warnings.Count}");
});

RunSyncTest("ScheduleEvaluator_ResetsOnDayRolloverAndRespectsManualLock", () =>
{
    var rules = new ScheduleRules { Enabled = true, DailyLimitMinutes = 30 };
    var state = new AgentState
    {
        UsageDate = "2026-12-22",
        UsedSecondsToday = 1800,
        BonusMinutesToday = 15,
        SentWarningsToday = new() { "limit:10" },
        IsLocked = true,
        LockReason = "Manual"
    };

    var nextDay = new DateTimeOffset(2026, 12, 23, 0, 1, 0, TimeSpan.FromHours(-3));
    var res = ScheduleEvaluator.Evaluate(rules, state, nextDay, 60, sessionActive: false);
    Assert(state.UsageDate == "2026-12-23", "usage date updated");
    Assert(state.UsedSecondsToday == 0 && state.BonusMinutesToday == 0 && state.SentWarningsToday.Count == 0, "counters reset");
    Assert(res.ShouldLock && state.IsLocked, "manual lock remains active");
});

RunSyncTest("LockEnforcementWorker_ReLocksWhenSessionUnlocked", () =>
{
    var dir = CreateTempDir();
    try
    {
        var cfg = new AgentConfig { DataDir = dir, Token = "t" };
        var logger = new AgentLogger(dir);
        var store = new StateStore(cfg, logger);
        var sys = new FakeSystemController { SessionLocked = false };
        var worker = new LockEnforcementWorker(store, sys, cfg, logger);

        store.Update(s => s.IsLocked = true);
        worker.EnforceIfNeeded();
        Assert(sys.LockCalls == 1 && sys.SessionLocked, "first enforce locks session");

        // Simulate user unlocking with password
        sys.SessionLocked = false;
        worker.EnforceIfNeeded();
        Assert(sys.LockCalls == 2 && sys.SessionLocked, "lock loop re-locks session");
    }
    finally
    {
        Directory.Delete(dir, true);
    }
});

await RunTestAsync("AgentHttpServer_EndToEndWithMocks", async () =>
{
    var dir = CreateTempDir();
    using var tcp = new TcpListener(IPAddress.Loopback, 0);
    tcp.Start();
    var port = ((IPEndPoint)tcp.LocalEndpoint).Port;
    tcp.Stop();

    using var cts = new CancellationTokenSource();
    try
    {
        const string token = "unit-test-token";
        var cfg = new AgentConfig
        {
            DataDir = dir,
            Token = token,
            ListenUrl = $"http://127.0.0.1:{port}/"
        };
        var logger = new AgentLogger(dir);
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 22, 15, 0, 0, TimeSpan.FromHours(-3)));
        var store = new StateStore(cfg, logger);
        var schedStore = new ScheduleStore(cfg, logger);
        var sys = new FakeSystemController();
        var lockWorker = new LockEnforcementWorker(store, sys, cfg, logger);
        var schedWorker = new ScheduleWorker(store, schedStore, sys, lockWorker, clock, cfg, logger);
        var server = new AgentHttpServer(cfg, store, schedStore, sys, lockWorker, schedWorker, clock, logger);

        var boundTcs = new TaskCompletionSource<int>();
        var serverTask = server.RunAsync(cts.Token, boundTcs);
        await boundTcs.Task;

        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };

        // 1. Unauthorized without token
        var unauth = await http.GetAsync("/api/v1/status");
        Assert(unauth.StatusCode == HttpStatusCode.Unauthorized, "missing token should return 401");

        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // 2. Status
        var statusResp = await http.GetAsync("/api/v1/status");
        statusResp.EnsureSuccessStatusCode();
        var statusJson = await statusResp.Content.ReadAsStringAsync();
        Assert(statusJson.Contains("\"locked\":false"), $"unexpected status: {statusJson}");

        // 3. Lock & Unlock
        var lockResp = await http.PostAsync("/api/v1/lock",
            new StringContent("{\"reason\":\"Estudar\"}", Encoding.UTF8, "application/json"));
        lockResp.EnsureSuccessStatusCode();
        Assert(sys.LockCalls == 1, "lock endpoint should call LockActiveSession");

        var unlockResp = await http.PostAsync("/api/v1/unlock", null);
        unlockResp.EnsureSuccessStatusCode();
        Assert(!store.GetSnapshot().IsLocked, "unlock should clear IsLocked");

        // 4. Message
        var msgResp = await http.PostAsync("/api/v1/message",
            new StringContent("{\"title\":\"Pai\",\"message\":\"Oi\",\"timeoutSeconds\":5}", Encoding.UTF8, "application/json"));
        msgResp.EnsureSuccessStatusCode();
        Assert(sys.Messages.Count == 1 && sys.Messages[0].Message == "Oi", "message should be recorded");

        // 5. Shutdown & Cancel
        var shutResp = await http.PostAsync("/api/v1/shutdown",
            new StringContent("{\"delaySeconds\":45,\"message\":\"Tchau\"}", Encoding.UTF8, "application/json"));
        shutResp.EnsureSuccessStatusCode();
        Assert(sys.ScheduledShutdowns.Count == 1 && sys.ScheduledShutdowns[0].DelaySeconds == 45, "shutdown scheduled");

        var cancelResp = await http.PostAsync("/api/v1/shutdown/cancel", null);
        cancelResp.EnsureSuccessStatusCode();
        Assert(sys.CancelShutdownCalls == 1, "shutdown cancelled");

        // 6. Schedule PUT, GET & add-time
        var rulesPayload = JsonSerializer.Serialize(new
        {
            enabled = true,
            dailyLimitMinutes = 60,
            warningMinutes = new[] { 10, 5, 1 },
            windows = new Dictionary<string, object>
            {
                ["tuesday"] = new[] { new { start = "14:00", end = "18:00" } }
            }
        });
        var putSched = await http.PutAsync("/api/v1/schedule",
            new StringContent(rulesPayload, Encoding.UTF8, "application/json"));
        putSched.EnsureSuccessStatusCode();

        var addTime = await http.PostAsync("/api/v1/schedule/add-time",
            new StringContent("{\"minutes\":20}", Encoding.UTF8, "application/json"));
        addTime.EnsureSuccessStatusCode();

        var getSched = await http.GetAsync("/api/v1/schedule");
        getSched.EnsureSuccessStatusCode();
        var schedBody = await getSched.Content.ReadAsStringAsync();
        Assert(schedBody.Contains("\"bonusMinutesToday\":20"), $"expected bonus 20 in {schedBody}");

        cts.Cancel();
        await serverTask;
    }
    finally
    {
        cts.Cancel();
        Directory.Delete(dir, true);
    }
});

RunSyncTest("UiOptions_ParsesMessageAndLockModes", () =>
{
    Assert(UiOptions.TryParse(new[] { "--mode", "message", "--title", "Pai", "--message", "Oi", "--timeout", "15" }, out var msgOpts, out _)
        && msgOpts is { Mode: UiMode.Message, Title: "Pai", Message: "Oi", TimeoutSeconds: 15 },
        "message mode should parse");

    Assert(UiOptions.TryParse(new[] { "--mode", "lock", "--reason", "Estudar", "--state-file", "state.json" }, out var lockOpts, out _)
        && lockOpts is { Mode: UiMode.Lock, Title: "Computador Bloqueado", Message: "Estudar", StateFilePath: "state.json" },
        "lock mode should parse with --reason alias");

    Assert(!UiOptions.TryParse(new[] { "--mode", "message" }, out _, out _), "message mode without text should fail");
    Assert(!UiOptions.TryParse(new[] { "--mode", "unknown" }, out _, out _), "unknown mode should fail");
});

RunSyncTest("AgentConfig_DefaultsToSessionLockMode", () =>
{
    var cfg = new AgentConfig();
    Assert(cfg.LockMode == "session", $"expected default lockMode 'session', got '{cfg.LockMode}'");
});

Console.WriteLine($"\nSummary: {passed} passed, {failed} failed.");
Environment.ExitCode = failed == 0 ? 0 : 1;
