using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Gabiru.Service.Services;

namespace Gabiru.Service.Platform;

[SupportedOSPlatform("windows")]
internal static class UserSessionLauncher
{
    private const uint InvalidSessionId = 0xFFFFFFFF;
    private const int SecurityImpersonation = 2;
    private const int TokenPrimary = 1;
    private const uint TokenAllAccess = 0xF01FF;
    private const uint CreateUnicodeEnvironment = 0x00000400;

    public static bool LaunchInActiveSession(string exePath, string arguments, AgentLogger logger)
    {
        var sessionId = WTSGetActiveConsoleSessionId();
        if (sessionId == InvalidSessionId)
        {
            logger.Warn("Cannot launch UI: no active console session.");
            return false;
        }

        if (!WTSQueryUserToken(sessionId, out var userToken))
        {
            logger.Warn($"WTSQueryUserToken failed for session {sessionId} (err={Marshal.GetLastWin32Error()}).");
            return false;
        }

        var duplicatedToken = IntPtr.Zero;
        var envBlock = IntPtr.Zero;

        try
        {
            if (!DuplicateTokenEx(
                    userToken,
                    TokenAllAccess,
                    IntPtr.Zero,
                    SecurityImpersonation,
                    TokenPrimary,
                    out duplicatedToken))
            {
                logger.Warn($"DuplicateTokenEx failed (err={Marshal.GetLastWin32Error()}).");
                return false;
            }

            if (!CreateEnvironmentBlock(out envBlock, duplicatedToken, false))
            {
                envBlock = IntPtr.Zero;
            }

            var si = new StartupInfo
            {
                cb = Marshal.SizeOf<StartupInfo>(),
                lpDesktop = @"winsta0\default"
            };

            var cmdLine = $"\"{exePath}\" {arguments}";
            var flags = CreateUnicodeEnvironment;

            if (!CreateProcessAsUserW(
                    duplicatedToken,
                    null,
                    cmdLine,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    false,
                    flags,
                    envBlock,
                    Path.GetDirectoryName(exePath),
                    ref si,
                    out var pi))
            {
                logger.Warn($"CreateProcessAsUserW failed for {exePath} (err={Marshal.GetLastWin32Error()}).");
                return false;
            }

            CloseHandle(pi.hProcess);
            CloseHandle(pi.hThread);
            return true;
        }
        finally
        {
            if (envBlock != IntPtr.Zero) DestroyEnvironmentBlock(envBlock);
            if (duplicatedToken != IntPtr.Zero) CloseHandle(duplicatedToken);
            CloseHandle(userToken);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr phToken);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(
        IntPtr hExistingToken,
        uint dwDesiredAccess,
        IntPtr lpTokenAttributes,
        int impersonationLevel,
        int tokenType,
        out IntPtr phNewToken);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool CreateEnvironmentBlock(out IntPtr lpEnvironment, IntPtr hToken, bool bInherit);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool DestroyEnvironmentBlock(IntPtr lpEnvironment);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessAsUserW(
        IntPtr hToken,
        string? lpApplicationName,
        string lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref StartupInfo lpStartupInfo,
        out ProcessInformation lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
