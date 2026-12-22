using Gabiru.Service.Models;
using Gabiru.Service.Platform;

namespace Gabiru.Service.Services;

public sealed class ScheduleWorker
{
    private readonly StateStore _stateStore;
    private readonly ScheduleStore _scheduleStore;
    private readonly ISystemController _sys;
    private readonly LockEnforcementWorker _lockWorker;
    private readonly IClock _clock;
    private readonly AgentConfig _config;
    private readonly AgentLogger _logger;
    private readonly SemaphoreSlim _signal = new(0, 1);

    private DateTimeOffset? _lastTickUtc;

    public ScheduleWorker(
        StateStore stateStore,
        ScheduleStore scheduleStore,
        ISystemController sys,
        LockEnforcementWorker lockWorker,
        IClock clock,
        AgentConfig config,
        AgentLogger logger)
    {
        _stateStore = stateStore;
        _scheduleStore = scheduleStore;
        _sys = sys;
        _lockWorker = lockWorker;
        _clock = clock;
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

    public void EvaluateOnce()
    {
        var utcNow = _clock.UtcNow;
        var localNow = _clock.LocalNow;
        var elapsedSeconds = 0;

        if (_lastTickUtc.HasValue)
        {
            elapsedSeconds = Math.Max(0, (int)(utcNow - _lastTickUtc.Value).TotalSeconds);
        }
        _lastTickUtc = utcNow;

        var rules = _scheduleStore.GetSnapshot();
        var sessionActive = !_sys.IsActiveSessionLocked();

        ScheduleEvaluationResult? result = null;
        _stateStore.Update(state =>
        {
            result = ScheduleEvaluator.Evaluate(rules, state, localNow, elapsedSeconds, sessionActive);
        });

        if (result is null)
        {
            return;
        }

        foreach (var warning in result.Warnings)
        {
            _logger.Info($"Schedule warning: {warning}");
            _sys.ShowMessage("Aviso de Tempo", warning, 30);
        }

        if (result.ShouldLock)
        {
            _lockWorker.TriggerCheck();
        }
    }

    public async Task RunAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMilliseconds(Math.Clamp(_config.SchedulePollIntervalMs, 250, 60000));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                EvaluateOnce();
            }
            catch (Exception ex)
            {
                _logger.Error("Error in schedule worker loop.", ex);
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
}
