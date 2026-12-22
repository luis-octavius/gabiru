using Gabiru.Service.Models;
using Gabiru.Service.Platform;

namespace Gabiru.Service.Services;

public sealed class LockEnforcementWorker
{
    private readonly StateStore _stateStore;
    private readonly ISystemController _systemController;
    private readonly AgentConfig _config;
    private readonly AgentLogger _logger;
    private readonly SemaphoreSlim _signal = new(0, 1);

    public LockEnforcementWorker(
        StateStore stateStore,
        ISystemController systemController,
        AgentConfig config,
        AgentLogger logger)
    {
        _stateStore = stateStore;
        _systemController = systemController;
        _config = config;
        _logger = logger;
    }

    public void TriggerCheck()
    {
        try
        {
            if (_signal.CurrentCount == 0)
            {
                _signal.Release();
            }
        }
        catch (SemaphoreFullException)
        {
            // Already signaled.
        }
    }

    public async Task RunAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMilliseconds(Math.Clamp(_config.LockPollIntervalMs, 250, 10000));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                EnforceIfNeeded();
            }
            catch (Exception ex)
            {
                _logger.Error("Error in lock enforcement loop.", ex);
            }

            try
            {
                await _signal.WaitAsync(interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public void EnforceIfNeeded()
    {
        var state = _stateStore.GetSnapshot();
        if (!state.IsLocked && !state.IsScheduleLocked)
        {
            return;
        }

        if (!_systemController.IsActiveSessionLocked())
        {
            var reason = state.IsLocked ? state.LockReason : state.ScheduleLockReason;
            _logger.Info("Active session unlocked while lock is enforced; locking session.");
            _systemController.LockActiveSession(reason);
        }
    }
}
