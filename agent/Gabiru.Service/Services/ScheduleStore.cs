using System.Globalization;
using System.Text.Json;
using Gabiru.Service.Models;

namespace Gabiru.Service.Services;

public sealed class ScheduleStore
{
    private static readonly HashSet<string> ValidDays = new(StringComparer.OrdinalIgnoreCase)
    {
        "sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _rulesPath;
    private readonly object _sync = new();
    private ScheduleRules _rules;

    public ScheduleStore(AgentConfig config, AgentLogger logger)
    {
        Directory.CreateDirectory(config.DataDir);
        _rulesPath = Path.Combine(config.DataDir, "rules.json");
        _rules = LoadInitialRules(logger);
    }

    public ScheduleRules GetSnapshot()
    {
        lock (_sync)
        {
            return Clone(_rules);
        }
    }

    public void Save(ScheduleRules rules)
    {
        lock (_sync)
        {
            _rules = Normalize(rules);
            PersistLocked();
        }
    }

    public static bool Validate(ScheduleRules? rules, out string error)
    {
        if (rules is null)
        {
            error = "Schedule rules payload is required.";
            return false;
        }

        if (rules.DailyLimitMinutes < 0)
        {
            error = "DailyLimitMinutes cannot be negative.";
            return false;
        }

        if (rules.WarningMinutes is not null && rules.WarningMinutes.Any(w => w <= 0))
        {
            error = "WarningMinutes values must be positive.";
            return false;
        }

        if (rules.Windows is not null)
        {
            foreach (var (day, list) in rules.Windows)
            {
                if (!ValidDays.Contains(day))
                {
                    error = $"Invalid day name '{day}'. Use sunday..saturday.";
                    return false;
                }

                if (list is null) continue;

                foreach (var win in list)
                {
                    if (!TryParseTime(win.Start, out var start))
                    {
                        error = $"Invalid start time '{win.Start}' for '{day}'. Use HH:mm.";
                        return false;
                    }
                    if (!TryParseTime(win.End, out var end))
                    {
                        error = $"Invalid end time '{win.End}' for '{day}'. Use HH:mm.";
                        return false;
                    }
                    if (start >= end)
                    {
                        error = $"Window start '{win.Start}' must be earlier than end '{win.End}' for '{day}'.";
                        return false;
                    }
                }
            }
        }

        error = string.Empty;
        return true;
    }

    public static bool TryParseTime(string? value, out TimeSpan time)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            time = default;
            return false;
        }

        return TimeSpan.TryParseExact(value.Trim(), @"hh\:mm", CultureInfo.InvariantCulture, out time)
            || TimeSpan.TryParseExact(value.Trim(), @"h\:mm", CultureInfo.InvariantCulture, out time);
    }

    private static ScheduleRules Normalize(ScheduleRules rules)
    {
        var normalizedWindows = new Dictionary<string, List<TimeWindow>>(StringComparer.OrdinalIgnoreCase);
        if (rules.Windows is not null)
        {
            foreach (var (day, list) in rules.Windows)
            {
                if (list is null) continue;
                normalizedWindows[day.ToLowerInvariant()] = list
                    .Select(w => new TimeWindow(w.Start.Trim(), w.End.Trim()))
                    .ToList();
            }
        }

        var warnings = rules.WarningMinutes is { Count: > 0 }
            ? rules.WarningMinutes.Distinct().OrderByDescending(x => x).ToList()
            : new List<int> { 10, 5, 1 };

        return new ScheduleRules
        {
            Enabled = rules.Enabled,
            DailyLimitMinutes = rules.DailyLimitMinutes,
            WarningMinutes = warnings,
            Windows = normalizedWindows
        };
    }

    private static ScheduleRules Clone(ScheduleRules src)
    {
        return new ScheduleRules
        {
            Enabled = src.Enabled,
            DailyLimitMinutes = src.DailyLimitMinutes,
            WarningMinutes = new List<int>(src.WarningMinutes),
            Windows = src.Windows.ToDictionary(
                kv => kv.Key,
                kv => kv.Value.Select(w => new TimeWindow(w.Start, w.End)).ToList(),
                StringComparer.OrdinalIgnoreCase)
        };
    }

    private ScheduleRules LoadInitialRules(AgentLogger logger)
    {
        if (!File.Exists(_rulesPath))
        {
            return new ScheduleRules();
        }

        try
        {
            var json = File.ReadAllText(_rulesPath);
            var loaded = JsonSerializer.Deserialize<ScheduleRules>(json, JsonOptions);
            return loaded is not null ? Normalize(loaded) : new ScheduleRules();
        }
        catch (Exception ex)
        {
            logger.Error($"Failed to read schedule rules from {_rulesPath}; using defaults.", ex);
            return new ScheduleRules();
        }
    }

    private void PersistLocked()
    {
        var tempPath = _rulesPath + ".tmp";
        var json = JsonSerializer.Serialize(_rules, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _rulesPath, overwrite: true);
    }
}
