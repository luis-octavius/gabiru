using Gabiru.Service.Services;

namespace Gabiru.Service.Platform;

public sealed class SimulatedSystemController : ISystemController
{
    private readonly AgentLogger _logger;
    private bool _sessionLocked;

    public SimulatedSystemController(AgentLogger logger)
    {
        _logger = logger;
    }

    public string? GetActiveUsername() => Environment.UserName;

    public bool IsActiveSessionLocked() => _sessionLocked;

    public bool LockActiveSession(string? reason = null)
    {
        _sessionLocked = true;
        _logger.Info($"[SIMULATED] Active session locked. Reason={reason ?? "-"}");
        return true;
    }

    public bool ShowMessage(string title, string message, int timeoutSeconds)
    {
        _logger.Info($"[SIMULATED] Message ({timeoutSeconds}s) [{title}]: {message}");
        return true;
    }

    public bool ScheduleShutdown(int delaySeconds, string message)
    {
        _logger.Info($"[SIMULATED] Shutdown scheduled in {delaySeconds}s: {message}");
        return true;
    }

    public bool CancelShutdown()
    {
        _logger.Info("[SIMULATED] Pending shutdown cancelled.");
        return true;
    }
}
