namespace Gabiru.Service.Models;

public sealed class AgentConfig
{
    public string ListenUrl { get; set; } = "http://0.0.0.0:5874";
    public string Token { get; set; } = string.Empty;
    public string DataDir { get; set; } = GetDefaultDataDir();
    public int LockPollIntervalMs { get; set; } = 1500;
    public int SchedulePollIntervalMs { get; set; } = 10000;
    public string LockMode { get; set; } = "session";
    public string? UiExecutablePath { get; set; }

    public static string GetDefaultDataDir()
    {
        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Gabiru");
        }

        return Path.Combine(AppContext.BaseDirectory, "data");
    }
}

public sealed class AgentState
{
    public bool IsLocked { get; set; }
    public string? LockReason { get; set; }
    public DateTimeOffset? LockedAtUtc { get; set; }
    public DateTimeOffset? PendingShutdownAtUtc { get; set; }

    public bool IsScheduleLocked { get; set; }
    public string? ScheduleLockReason { get; set; }
    public string? UsageDate { get; set; }
    public int UsedSecondsToday { get; set; }
    public int BonusMinutesToday { get; set; }
    public List<string> SentWarningsToday { get; set; } = new();
}

public sealed record TimeWindow(string Start, string End);

public sealed class ScheduleRules
{
    public bool Enabled { get; set; }
    public int DailyLimitMinutes { get; set; }
    public List<int> WarningMinutes { get; set; } = new() { 10, 5, 1 };
    public Dictionary<string, List<TimeWindow>> Windows { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record ScheduleResponse(
    ScheduleRules Rules,
    int UsedMinutesToday,
    int BonusMinutesToday,
    int? RemainingMinutesToday);

public sealed record AddTimeRequest(int Minutes);

public sealed record StatusResponse(
    bool Locked,
    string? LockReason,
    DateTimeOffset? LockedAtUtc,
    DateTimeOffset? PendingShutdownAtUtc,
    string? ActiveUser,
    bool SessionLocked,
    long UptimeSeconds,
    string Platform,
    bool ManualLocked,
    bool ScheduleLocked,
    bool ScheduleEnabled,
    int UsedMinutesToday,
    int DailyLimitMinutes,
    int BonusMinutesToday,
    int? RemainingMinutesToday);

public sealed record LockRequest(string? Reason);

public sealed record MessageRequest(string Message, string? Title, int? TimeoutSeconds);

public sealed record ShutdownRequest(int? DelaySeconds, string? Message);

public sealed record ActionResponse(bool Ok, string Message);
