using System.Text.Json;
using Gabiru.Service.Models;

namespace Gabiru.Service.Services;

public sealed class StateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _statePath;
    private readonly object _sync = new();
    private AgentState _state;

    public StateStore(AgentConfig config, AgentLogger logger)
    {
        Directory.CreateDirectory(config.DataDir);
        _statePath = Path.Combine(config.DataDir, "state.json");
        _state = LoadInitialState(logger);
    }

    public AgentState GetSnapshot()
    {
        lock (_sync)
        {
            return new AgentState
            {
                IsLocked = _state.IsLocked,
                LockReason = _state.LockReason,
                LockedAtUtc = _state.LockedAtUtc,
                PendingShutdownAtUtc = _state.PendingShutdownAtUtc,
                IsScheduleLocked = _state.IsScheduleLocked,
                ScheduleLockReason = _state.ScheduleLockReason,
                UsageDate = _state.UsageDate,
                UsedSecondsToday = _state.UsedSecondsToday,
                BonusMinutesToday = _state.BonusMinutesToday,
                SentWarningsToday = new List<string>(_state.SentWarningsToday ?? new List<string>())
            };
        }
    }

    public void Update(Action<AgentState> mutator)
    {
        lock (_sync)
        {
            mutator(_state);
            PersistLocked();
        }
    }

    private AgentState LoadInitialState(AgentLogger logger)
    {
        if (!File.Exists(_statePath))
        {
            return new AgentState();
        }

        try
        {
            var json = File.ReadAllText(_statePath);
            return JsonSerializer.Deserialize<AgentState>(json, JsonOptions) ?? new AgentState();
        }
        catch (Exception ex)
        {
            logger.Error($"Failed to read persisted state from {_statePath}; starting with clean state.", ex);
            return new AgentState();
        }
    }

    private void PersistLocked()
    {
        var tempPath = _statePath + ".tmp";
        var json = JsonSerializer.Serialize(_state, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _statePath, overwrite: true);
    }
}
