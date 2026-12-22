using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Gabiru.Service.Models;
using Gabiru.Service.Services;

namespace Gabiru.Service.Platform;

[SupportedOSPlatform("windows")]
public sealed class WindowsSystemController : ISystemController
{
    private const uint InvalidSessionId = 0xFFFFFFFF;
    private const int WtsUserName = 5;
    private const int WtsConnectState = 8;
    private const int WtsActive = 0;

    private const uint MbOk = 0x00000000;
    private const uint MbIconInformation = 0x00000040;
    private const uint MbTopMost = 0x00040000;

    private readonly AgentConfig _config;
    private readonly AgentLogger _logger;

    public WindowsSystemController(AgentConfig config, AgentLogger logger)
    {
        _config = config;
        _logger = logger;
    }

    public string? GetActiveUsername()
    {
        var sessionId = WTSGetActiveConsoleSessionId();
        if (sessionId == InvalidSessionId)
        {
            return null;
        }

        if (!WTSQuerySessionInformationW(IntPtr.Zero, sessionId, WtsUserName, out var buffer, out var bytesReturned))
        {
            return null;
        }

        try
        {
            if (buffer == IntPtr.Zero || bytesReturned <= 2)
            {
                return null;
            }

            var user = Marshal.PtrToStringUni(buffer);
            return string.IsNullOrWhiteSpace(user) ? null : user;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                WTSFreeMemory(buffer);
            }
        }
    }

    public bool IsActiveSessionLocked()
    {
        var sessionId = WTSGetActiveConsoleSessionId();
        if (sessionId == InvalidSessionId)
        {
            return true;
        }

        if (!WTSQuerySessionInformationW(IntPtr.Zero, sessionId, WtsConnectState, out var buffer, out var bytesReturned))
        {
            return false;
        }

        try
        {
            if (buffer == IntPtr.Zero || bytesReturned < sizeof(int))
            {
                return false;
            }

            var connectState = Marshal.ReadInt32(buffer);
            return connectState != WtsActive;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                WTSFreeMemory(buffer);
            }
        }
    }

    public bool LockActiveSession(string? reason = null)
    {
        if (string.Equals(_config.LockMode, "overlay", StringComparison.OrdinalIgnoreCase))
        {
            var uiPath = ResolveUiExecutablePath();
            if (uiPath is not null)
            {
                if (IsUiRunning())
                {
                    return true;
                }

                var stateFile = Path.Combine(_config.DataDir, "state.json");
                var msg = string.IsNullOrWhiteSpace(reason) ? "Este computador está bloqueado no momento." : reason;
                var args = $"--mode lock --reason {QuoteArg(msg)} --state-file {QuoteArg(stateFile)}";
                if (UserSessionLauncher.LaunchInActiveSession(uiPath, args, _logger))
                {
                    return true;
                }
            }
        }

        var sessionId = WTSGetActiveConsoleSessionId();
        if (sessionId == InvalidSessionId)
        {
            return false;
        }

        var result = WTSDisconnectSession(IntPtr.Zero, sessionId, false);
        if (!result)
        {
            var err = Marshal.GetLastWin32Error();
            _logger.Warn($"WTSDisconnectSession failed for session {sessionId} with Win32 error {err}");
        }

        return result;
    }

    public bool ShowMessage(string title, string message, int timeoutSeconds)
    {
        var uiPath = ResolveUiExecutablePath();
        if (uiPath is not null)
        {
            var args = $"--mode message --title {QuoteArg(title)} --message {QuoteArg(message)} --timeout {Math.Max(0, timeoutSeconds)}";
            if (UserSessionLauncher.LaunchInActiveSession(uiPath, args, _logger))
            {
                return true;
            }
        }

        var sessionId = WTSGetActiveConsoleSessionId();
        if (sessionId == InvalidSessionId)
        {
            _logger.Warn("Cannot show message: no active console session.");
            return false;
        }

        var style = MbOk | MbIconInformation | MbTopMost;
        var result = WTSSendMessageW(
            IntPtr.Zero,
            sessionId,
            title,
            title.Length * 2,
            message,
            message.Length * 2,
            style,
            Math.Max(0, timeoutSeconds),
            out _,
            false);

        if (!result)
        {
            var err = Marshal.GetLastWin32Error();
            _logger.Warn($"WTSSendMessageW failed for session {sessionId} with Win32 error {err}");
        }

        return result;
    }

    public bool ScheduleShutdown(int delaySeconds, string message)
    {
        var clampedDelay = Math.Clamp(delaySeconds, 0, 86400);
        var psi = new ProcessStartInfo
        {
            FileName = "shutdown.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };

        psi.ArgumentList.Add("/s");
        psi.ArgumentList.Add("/t");
        psi.ArgumentList.Add(clampedDelay.ToString());
        psi.ArgumentList.Add("/f");

        if (!string.IsNullOrWhiteSpace(message))
        {
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(message);
        }

        return RunShutdownCommand(psi);
    }

    public bool CancelShutdown()
    {
        var psi = new ProcessStartInfo
        {
            FileName = "shutdown.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };

        psi.ArgumentList.Add("/a");
        return RunShutdownCommand(psi);
    }

    private bool RunShutdownCommand(ProcessStartInfo psi)
    {
        try
        {
            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return false;
            }

            proc.WaitForExit(5000);
            if (proc.ExitCode != 0)
            {
                var stderr = proc.StandardError.ReadToEnd();
                _logger.Warn($"shutdown.exe exited with code {proc.ExitCode}: {stderr}");
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            _logger.Error("Failed to invoke shutdown.exe", ex);
            return false;
        }
    }

    private string? ResolveUiExecutablePath()
    {
        var candidate = !string.IsNullOrWhiteSpace(_config.UiExecutablePath)
            ? _config.UiExecutablePath
            : Path.Combine(AppContext.BaseDirectory, "Gabiru.UI.exe");

        return File.Exists(candidate) ? candidate : null;
    }

    private static bool IsUiRunning()
    {
        try
        {
            return Process.GetProcessesByName("Gabiru.UI").Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private static string QuoteArg(string value)
    {
        var escaped = value.Replace("\\", "\\\\").Replace("\"", "\\\"");
        return $"\"{escaped}\"";
    }

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSQuerySessionInformationW(
        IntPtr hServer,
        uint sessionId,
        int wtsInfoClass,
        out IntPtr ppBuffer,
        out uint pBytesReturned);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr pMemory);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSDisconnectSession(IntPtr hServer, uint sessionId, bool bWait);

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSSendMessageW(
        IntPtr hServer,
        uint sessionId,
        string pTitle,
        int titleLength,
        string pMessage,
        int messageLength,
        uint style,
        int timeout,
        out uint pResponse,
        bool bWait);
}
