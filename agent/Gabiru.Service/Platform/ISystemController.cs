namespace Gabiru.Service.Platform;

public interface ISystemController
{
    string? GetActiveUsername();
    bool IsActiveSessionLocked();
    bool LockActiveSession(string? reason = null);
    bool ShowMessage(string title, string message, int timeoutSeconds);
    bool ScheduleShutdown(int delaySeconds, string message);
    bool CancelShutdown();
}
