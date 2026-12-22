namespace Gabiru.Service.Models;

public sealed class AgentConfig
{
    public string ListenUrl { get; set; } = "http://0.0.0.0:5874";
    public string Token { get; set; } = string.Empty;
    public string DataDir { get; set; } = GetDefaultDataDir();
    public int LockPollIntervalMs { get; set; } = 1500;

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
}

public sealed record StatusResponse(
    bool Locked,
    string? LockReason,
    DateTimeOffset? LockedAtUtc,
    DateTimeOffset? PendingShutdownAtUtc,
    string? ActiveUser,
    bool SessionLocked,
    long UptimeSeconds,
    string Platform);

public sealed record LockRequest(string? Reason);

public sealed record MessageRequest(string Message, string? Title, int? TimeoutSeconds);

public sealed record ShutdownRequest(int? DelaySeconds, string? Message);

public sealed record ActionResponse(bool Ok, string Message);
