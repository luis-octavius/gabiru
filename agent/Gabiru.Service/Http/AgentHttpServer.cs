using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Gabiru.Service.Models;
using Gabiru.Service.Platform;
using Gabiru.Service.Services;

namespace Gabiru.Service.Http;

public sealed class AgentHttpServer
{
    private static readonly JsonSerializerOptions ReadJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly JsonSerializerOptions WriteJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly AgentConfig _config;
    private readonly StateStore _store;
    private readonly ScheduleStore _scheduleStore;
    private readonly ISystemController _sys;
    private readonly LockEnforcementWorker _lockWorker;
    private readonly ScheduleWorker _scheduleWorker;
    private readonly IClock _clock;
    private readonly AgentLogger _logger;
    private readonly byte[] _expectedTokenBytes;
    private readonly DateTimeOffset _startedAtUtc;

    public AgentHttpServer(
        AgentConfig config,
        StateStore store,
        ScheduleStore scheduleStore,
        ISystemController sys,
        LockEnforcementWorker lockWorker,
        ScheduleWorker scheduleWorker,
        IClock clock,
        AgentLogger logger)
    {
        _config = config;
        _store = store;
        _scheduleStore = scheduleStore;
        _sys = sys;
        _lockWorker = lockWorker;
        _scheduleWorker = scheduleWorker;
        _clock = clock;
        _logger = logger;
        _expectedTokenBytes = Encoding.UTF8.GetBytes(config.Token);
        _startedAtUtc = clock.UtcNow;
    }

    public async Task RunAsync(CancellationToken stoppingToken, TaskCompletionSource<int>? boundPortTcs = null)
    {
        var prefix = NormalizeListenerPrefix(_config.ListenUrl);
        using var listener = new HttpListener();
        listener.Prefixes.Add(prefix);
        listener.Start();
        _logger.Info($"HTTP server listening on {prefix}");
        boundPortTcs?.TrySetResult(GetPortFromPrefix(prefix));

        using var reg = stoppingToken.Register(() =>
        {
            try { listener.Stop(); } catch { /* ignore on shutdown */ }
        });

        while (!stoppingToken.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await listener.GetContextAsync();
            }
            catch (HttpListenerException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.Error("HttpListener accept error", ex);
                continue;
            }

            _ = Task.Run(() => HandleContextAsync(ctx), CancellationToken.None);
        }
    }

    private async Task HandleContextAsync(HttpListenerContext ctx)
    {
        try
        {
            var path = (ctx.Request.Url?.AbsolutePath ?? "/").TrimEnd('/');
            if (path.Length == 0) path = "/";

            if (path.StartsWith("/api", StringComparison.OrdinalIgnoreCase) && !IsAuthorized(ctx.Request))
            {
                await WriteJsonAsync(ctx.Response, 401, new ActionResponse(false, "Unauthorized: invalid or missing bearer token."));
                return;
            }

            var method = ctx.Request.HttpMethod.ToUpperInvariant();

            switch ((method, path))
            {
                case ("GET", "/api/v1/status"):
                    await HandleStatusAsync(ctx.Response);
                    break;
                case ("POST", "/api/v1/lock"):
                    await HandleLockAsync(ctx.Request, ctx.Response);
                    break;
                case ("POST", "/api/v1/unlock"):
                    await HandleUnlockAsync(ctx.Response);
                    break;
                case ("POST", "/api/v1/message"):
                    await HandleMessageAsync(ctx.Request, ctx.Response);
                    break;
                case ("POST", "/api/v1/shutdown"):
                    await HandleShutdownAsync(ctx.Request, ctx.Response);
                    break;
                case ("POST", "/api/v1/shutdown/cancel"):
                    await HandleCancelShutdownAsync(ctx.Response);
                    break;
                case ("GET", "/api/v1/schedule"):
                    await HandleGetScheduleAsync(ctx.Response);
                    break;
                case ("PUT", "/api/v1/schedule"):
                    await HandlePutScheduleAsync(ctx.Request, ctx.Response);
                    break;
                case ("POST", "/api/v1/schedule/add-time"):
                    await HandleAddTimeAsync(ctx.Request, ctx.Response);
                    break;
                default:
                    await WriteJsonAsync(ctx.Response, 404, new ActionResponse(false, "Not found."));
                    break;
            }
        }
        catch (JsonException)
        {
            await WriteJsonAsync(ctx.Response, 400, new ActionResponse(false, "Invalid JSON payload."));
        }
        catch (Exception ex)
        {
            _logger.Error("Unhandled HTTP request error", ex);
            await WriteJsonAsync(ctx.Response, 500, new ActionResponse(false, "Internal server error."));
        }
        finally
        {
            try { ctx.Response.Close(); } catch { /* ignore */ }
        }
    }

    private Task HandleStatusAsync(HttpListenerResponse response)
    {
        var state = _store.GetSnapshot();
        var rules = _scheduleStore.GetSnapshot();
        var localNow = _clock.LocalNow;
        var today = localNow.ToString("yyyy-MM-dd");
        var isToday = string.Equals(state.UsageDate, today, StringComparison.Ordinal);

        var usedMinutes = isToday ? state.UsedSecondsToday / 60 : 0;
        var bonusMinutes = isToday ? state.BonusMinutesToday : 0;
        var remainingMinutes = ScheduleEvaluator.ComputeRemainingMinutes(rules, state, localNow);

        var locked = state.IsLocked || state.IsScheduleLocked;
        var reason = state.IsLocked
            ? state.LockReason
            : (state.IsScheduleLocked ? state.ScheduleLockReason : null);

        var uptime = (long)(_clock.UtcNow - _startedAtUtc).TotalSeconds;
        var platform = OperatingSystem.IsWindows() ? "windows" : "simulated";

        return WriteJsonAsync(response, 200, new StatusResponse(
            Locked: locked,
            LockReason: reason,
            LockedAtUtc: state.LockedAtUtc,
            PendingShutdownAtUtc: state.PendingShutdownAtUtc,
            ActiveUser: _sys.GetActiveUsername(),
            SessionLocked: _sys.IsActiveSessionLocked(),
            UptimeSeconds: uptime,
            Platform: platform,
            ManualLocked: state.IsLocked,
            ScheduleLocked: state.IsScheduleLocked,
            ScheduleEnabled: rules.Enabled,
            UsedMinutesToday: usedMinutes,
            DailyLimitMinutes: rules.DailyLimitMinutes,
            BonusMinutesToday: bonusMinutes,
            RemainingMinutesToday: remainingMinutes));
    }

    private async Task HandleLockAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        var req = await ReadJsonAsync<LockRequest>(request);
        var reason = string.IsNullOrWhiteSpace(req?.Reason) ? "Bloqueado remotamente." : req.Reason.Trim();

        _store.Update(s =>
        {
            s.IsLocked = true;
            s.LockReason = reason;
            s.LockedAtUtc = _clock.UtcNow;
        });

        _sys.LockActiveSession(reason);
        _lockWorker.TriggerCheck();

        await WriteJsonAsync(response, 200, new ActionResponse(true, $"Locked: {reason}"));
    }

    private Task HandleUnlockAsync(HttpListenerResponse response)
    {
        _store.Update(s =>
        {
            s.IsLocked = false;
            s.LockReason = null;
            s.LockedAtUtc = null;
        });

        return WriteJsonAsync(response, 200, new ActionResponse(true, "Unlocked."));
    }

    private async Task HandleMessageAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        var req = await ReadJsonAsync<MessageRequest>(request);
        if (req is null || string.IsNullOrWhiteSpace(req.Message))
        {
            await WriteJsonAsync(response, 400, new ActionResponse(false, "Message text is required."));
            return;
        }

        var title = string.IsNullOrWhiteSpace(req.Title) ? "Aviso" : req.Title.Trim();
        var timeout = req.TimeoutSeconds ?? 0;
        var ok = _sys.ShowMessage(title, req.Message.Trim(), timeout);

        if (ok)
        {
            await WriteJsonAsync(response, 200, new ActionResponse(true, "Message sent."));
        }
        else
        {
            await WriteJsonAsync(response, 500, new ActionResponse(false, "Failed to display message."));
        }
    }

    private async Task HandleShutdownAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        var req = await ReadJsonAsync<ShutdownRequest>(request);
        var delay = Math.Clamp(req?.DelaySeconds ?? 60, 0, 86400);
        var message = string.IsNullOrWhiteSpace(req?.Message)
            ? $"O computador sera desligado em {delay} segundos."
            : req.Message.Trim();

        var ok = _sys.ScheduleShutdown(delay, message);
        if (!ok)
        {
            await WriteJsonAsync(response, 500, new ActionResponse(false, "Failed to schedule shutdown."));
            return;
        }

        _store.Update(s => s.PendingShutdownAtUtc = _clock.UtcNow.AddSeconds(delay));
        await WriteJsonAsync(response, 200, new ActionResponse(true, $"Shutdown scheduled in {delay} seconds."));
    }

    private Task HandleCancelShutdownAsync(HttpListenerResponse response)
    {
        var ok = _sys.CancelShutdown();
        _store.Update(s => s.PendingShutdownAtUtc = null);

        var msg = ok ? "Shutdown cancelled." : "No pending shutdown or cancel failed.";
        return WriteJsonAsync(response, 200, new ActionResponse(ok, msg));
    }

    private Task HandleGetScheduleAsync(HttpListenerResponse response)
    {
        var rules = _scheduleStore.GetSnapshot();
        var state = _store.GetSnapshot();
        var localNow = _clock.LocalNow;
        var today = localNow.ToString("yyyy-MM-dd");
        var isToday = string.Equals(state.UsageDate, today, StringComparison.Ordinal);

        var usedMinutes = isToday ? state.UsedSecondsToday / 60 : 0;
        var bonusMinutes = isToday ? state.BonusMinutesToday : 0;
        var remaining = ScheduleEvaluator.ComputeRemainingMinutes(rules, state, localNow);

        return WriteJsonAsync(response, 200, new ScheduleResponse(rules, usedMinutes, bonusMinutes, remaining));
    }

    private async Task HandlePutScheduleAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        var rules = await ReadJsonAsync<ScheduleRules>(request);
        if (!ScheduleStore.Validate(rules, out var error))
        {
            await WriteJsonAsync(response, 400, new ActionResponse(false, error));
            return;
        }

        _scheduleStore.Save(rules!);
        _scheduleWorker.EvaluateOnce();
        _scheduleWorker.TriggerCheck();

        await WriteJsonAsync(response, 200, new ActionResponse(true, "Schedule updated."));
    }

    private async Task HandleAddTimeAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        var req = await ReadJsonAsync<AddTimeRequest>(request);
        if (req is null || req.Minutes <= 0)
        {
            await WriteJsonAsync(response, 400, new ActionResponse(false, "Minutes must be positive."));
            return;
        }

        var today = _clock.LocalNow.ToString("yyyy-MM-dd");
        var totalBonus = 0;

        _store.Update(s =>
        {
            if (!string.Equals(s.UsageDate, today, StringComparison.Ordinal))
            {
                s.UsageDate = today;
                s.UsedSecondsToday = 0;
                s.BonusMinutesToday = 0;
                s.SentWarningsToday = new List<string>();
            }

            s.BonusMinutesToday += req.Minutes;
            totalBonus = s.BonusMinutesToday;
        });

        _scheduleWorker.EvaluateOnce();
        _scheduleWorker.TriggerCheck();

        await WriteJsonAsync(response, 200, new ActionResponse(true, $"Added {req.Minutes} minutes (bonus today: {totalBonus} min)."));
    }

    private bool IsAuthorized(HttpListenerRequest request)
    {
        var authHeader = request.Headers["Authorization"] ?? string.Empty;
        const string prefix = "Bearer ";
        if (!authHeader.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var providedToken = authHeader[prefix.Length..].Trim();
        var providedBytes = Encoding.UTF8.GetBytes(providedToken);

        return providedBytes.Length == _expectedTokenBytes.Length &&
               CryptographicOperations.FixedTimeEquals(providedBytes, _expectedTokenBytes);
    }

    private static async Task<T?> ReadJsonAsync<T>(HttpListenerRequest request)
    {
        if (!request.HasEntityBody)
        {
            return default;
        }

        using var reader = new StreamReader(request.InputStream, request.ContentEncoding ?? Encoding.UTF8);
        var body = await reader.ReadToEndAsync();
        if (string.IsNullOrWhiteSpace(body))
        {
            return default;
        }

        return JsonSerializer.Deserialize<T>(body, ReadJsonOptions);
    }

    private static async Task WriteJsonAsync<T>(HttpListenerResponse response, int statusCode, T payload)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, WriteJsonOptions);
        response.StatusCode = statusCode;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes);
    }

    private static string NormalizeListenerPrefix(string listenUrl)
    {
        var url = listenUrl.Trim();
        url = url.Replace("://0.0.0.0:", "://+:", StringComparison.OrdinalIgnoreCase);
        url = url.Replace("://*:", "://+:", StringComparison.OrdinalIgnoreCase);
        if (!url.EndsWith('/'))
        {
            url += "/";
        }
        return url;
    }

    private static int GetPortFromPrefix(string prefix)
    {
        if (Uri.TryCreate(prefix.Replace("://+:", "://localhost:"), UriKind.Absolute, out var uri))
        {
            return uri.Port;
        }
        return 0;
    }
}
