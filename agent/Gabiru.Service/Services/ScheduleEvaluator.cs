using Gabiru.Service.Models;

namespace Gabiru.Service.Services;

public sealed record ScheduleEvaluationResult(bool ShouldLock, List<string> Warnings);

public static class ScheduleEvaluator
{
    public static ScheduleEvaluationResult Evaluate(
        ScheduleRules rules,
        AgentState state,
        DateTimeOffset localNow,
        int elapsedSeconds,
        bool sessionActive)
    {
        var today = localNow.ToString("yyyy-MM-dd");
        if (!string.Equals(state.UsageDate, today, StringComparison.Ordinal))
        {
            state.UsageDate = today;
            state.UsedSecondsToday = 0;
            state.BonusMinutesToday = 0;
            state.SentWarningsToday = new List<string>();
        }

        state.SentWarningsToday ??= new List<string>();

        if (sessionActive && elapsedSeconds > 0 && !state.IsLocked && !state.IsScheduleLocked)
        {
            state.UsedSecondsToday += elapsedSeconds;
        }

        if (!rules.Enabled)
        {
            state.IsScheduleLocked = false;
            state.ScheduleLockReason = null;
            return new ScheduleEvaluationResult(state.IsLocked, new List<string>());
        }

        double? minutesUntilWindowEnd = null;
        string? activeWindowEndStr = null;

        if (rules.Windows.Count > 0)
        {
            var dayKey = localNow.DayOfWeek.ToString().ToLowerInvariant();
            if (!rules.Windows.TryGetValue(dayKey, out var dayWindows) || dayWindows.Count == 0)
            {
                state.IsScheduleLocked = true;
                state.ScheduleLockReason = "Fora do horario permitido.";
                return new ScheduleEvaluationResult(true, new List<string>());
            }

            var currentTod = localNow.TimeOfDay;
            TimeWindow? matched = null;
            TimeSpan matchedEnd = default;

            foreach (var w in dayWindows)
            {
                if (!ScheduleStore.TryParseTime(w.Start, out var start) ||
                    !ScheduleStore.TryParseTime(w.End, out var end))
                {
                    continue;
                }

                if (currentTod >= start && currentTod < end)
                {
                    matched = w;
                    matchedEnd = end;
                    break;
                }
            }

            if (matched is null)
            {
                state.IsScheduleLocked = true;
                state.ScheduleLockReason = "Fora do horario permitido.";
                return new ScheduleEvaluationResult(true, new List<string>());
            }

            minutesUntilWindowEnd = (matchedEnd - currentTod).TotalMinutes;
            activeWindowEndStr = matched.End;
        }

        double? remainingLimitMinutes = null;
        if (rules.DailyLimitMinutes > 0)
        {
            var effectiveLimitMinutes = Math.Max(0, rules.DailyLimitMinutes + state.BonusMinutesToday);
            remainingLimitMinutes = effectiveLimitMinutes - (state.UsedSecondsToday / 60.0);

            if (remainingLimitMinutes <= 0)
            {
                state.IsScheduleLocked = true;
                state.ScheduleLockReason = $"Limite diario de {effectiveLimitMinutes} min atingido.";
                return new ScheduleEvaluationResult(true, new List<string>());
            }
        }

        // Inside allowed window (or no windows configured) and within daily limit.
        state.IsScheduleLocked = false;
        state.ScheduleLockReason = null;

        var warnings = new List<string>();
        if (!state.IsLocked && rules.WarningMinutes.Count > 0)
        {
            foreach (var w in rules.WarningMinutes.OrderBy(x => x))
            {
                if (remainingLimitMinutes.HasValue && remainingLimitMinutes.Value <= w)
                {
                    var key = $"limit:{w}";
                    if (!state.SentWarningsToday.Contains(key))
                    {
                        state.SentWarningsToday.Add(key);
                        warnings.Add(w == 1
                            ? "Falta 1 minuto para atingir o limite diario."
                            : $"Faltam {w} minutos para atingir o limite diario.");
                    }
                }

                if (minutesUntilWindowEnd.HasValue && activeWindowEndStr is not null && minutesUntilWindowEnd.Value <= w)
                {
                    var key = $"window:{activeWindowEndStr}:{w}";
                    if (!state.SentWarningsToday.Contains(key))
                    {
                        state.SentWarningsToday.Add(key);
                        warnings.Add(w == 1
                            ? "Falta 1 minuto para o encerramento do horario permitido."
                            : $"Faltam {w} minutos para o encerramento do horario permitido.");
                    }
                }
            }
        }

        return new ScheduleEvaluationResult(state.IsLocked, warnings);
    }

    public static int? ComputeRemainingMinutes(ScheduleRules rules, AgentState state, DateTimeOffset localNow)
    {
        if (rules.DailyLimitMinutes <= 0)
        {
            return null;
        }

        var today = localNow.ToString("yyyy-MM-dd");
        var usedSeconds = string.Equals(state.UsageDate, today, StringComparison.Ordinal) ? state.UsedSecondsToday : 0;
        var bonusMinutes = string.Equals(state.UsageDate, today, StringComparison.Ordinal) ? state.BonusMinutesToday : 0;
        var effectiveLimit = Math.Max(0, rules.DailyLimitMinutes + bonusMinutes);
        var remaining = effectiveLimit - (usedSeconds / 60);
        return Math.Max(0, remaining);
    }
}
