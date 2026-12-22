using Gabiru.Service.Platform;

namespace Gabiru.Service.Tests;

internal sealed class FakeClock : IClock
{
    public DateTimeOffset LocalNow { get; set; }
    public DateTimeOffset UtcNow => LocalNow.ToUniversalTime();

    public FakeClock(DateTimeOffset initialLocal)
    {
        LocalNow = initialLocal;
    }

    public void Advance(TimeSpan delta)
    {
        LocalNow = LocalNow.Add(delta);
    }
}

internal sealed class FakeSystemController : ISystemController
{
    public string? ActiveUsername { get; set; } = "filho";
    public bool SessionLocked { get; set; }
    public int LockCalls { get; private set; }
    public List<(string Title, string Message, int Timeout)> Messages { get; } = new();
    public List<(int DelaySeconds, string Message)> ScheduledShutdowns { get; } = new();
    public int CancelShutdownCalls { get; private set; }

    public string? GetActiveUsername() => ActiveUsername;

    public bool IsActiveSessionLocked() => SessionLocked;

    public bool LockActiveSession(string? reason = null)
    {
        LockCalls++;
        SessionLocked = true;
        return true;
    }

    public bool ShowMessage(string title, string message, int timeoutSeconds)
    {
        Messages.Add((title, message, timeoutSeconds));
        return true;
    }

    public bool ScheduleShutdown(int delaySeconds, string message)
    {
        ScheduledShutdowns.Add((delaySeconds, message));
        return true;
    }

    public bool CancelShutdown()
    {
        CancelShutdownCalls++;
        return true;
    }
}
