using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gabiru.Service.Platform;

[SupportedOSPlatform("windows")]
public static class WindowsServiceHost
{
    private const string ServiceName = "GabiruAgent";

    private const uint ServiceWin32OwnProcess = 0x00000010;
    private const uint ServiceStopped = 0x00000001;
    private const uint ServiceStartPending = 0x00000002;
    private const uint ServiceStopPending = 0x00000003;
    private const uint ServiceRunning = 0x00000004;

    private const uint ServiceAcceptStop = 0x00000001;
    private const uint ServiceAcceptShutdown = 0x00000004;
    private const uint ServiceAcceptSessionChange = 0x00000080;

    private const uint ServiceControlStop = 0x00000001;
    private const uint ServiceControlInterrogate = 0x00000004;
    private const uint ServiceControlShutdown = 0x00000005;
    private const uint ServiceControlSessionChange = 0x0000000E;

    private const uint NoError = 0;

    private static Func<CancellationToken, Task>? _runHostAsync;
    private static Action? _onSessionChange;
    private static CancellationTokenSource? _cts;
    private static IntPtr _statusHandle;
    private static ServiceStatus _serviceStatus;

    // Keep delegates alive for the lifetime of the service dispatcher.
    private static ServiceMainProc? _serviceMainDelegate;
    private static HandlerExProc? _handlerExDelegate;

    public static void Run(Func<CancellationToken, Task> runHostAsync, Action onSessionChange)
    {
        _runHostAsync = runHostAsync;
        _onSessionChange = onSessionChange;
        _serviceMainDelegate = ServiceMain;

        var serviceNamePtr = Marshal.StringToHGlobalUni(ServiceName);
        try
        {
            var table = new ServiceTableEntry[]
            {
                new() { lpServiceName = serviceNamePtr, lpServiceProc = _serviceMainDelegate },
                new() { lpServiceName = IntPtr.Zero, lpServiceProc = null }
            };

            if (!StartServiceCtrlDispatcherW(table))
            {
                var err = Marshal.GetLastWin32Error();
                throw new InvalidOperationException($"StartServiceCtrlDispatcherW failed with Win32 error {err}.");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(serviceNamePtr);
        }
    }

    private static void ServiceMain(uint argc, IntPtr argv)
    {
        _handlerExDelegate = HandlerEx;
        _statusHandle = RegisterServiceCtrlHandlerExW(ServiceName, _handlerExDelegate, IntPtr.Zero);
        if (_statusHandle == IntPtr.Zero)
        {
            return;
        }

        _serviceStatus = new ServiceStatus
        {
            dwServiceType = ServiceWin32OwnProcess,
            dwCurrentState = ServiceStartPending,
            dwControlsAccepted = 0,
            dwWin32ExitCode = NoError,
            dwCheckPoint = 1,
            dwWaitHint = 5000
        };
        SetServiceStatus(_statusHandle, ref _serviceStatus);

        _cts = new CancellationTokenSource();

        _serviceStatus.dwCurrentState = ServiceRunning;
        _serviceStatus.dwControlsAccepted = ServiceAcceptStop | ServiceAcceptShutdown | ServiceAcceptSessionChange;
        _serviceStatus.dwCheckPoint = 0;
        _serviceStatus.dwWaitHint = 0;
        SetServiceStatus(_statusHandle, ref _serviceStatus);

        try
        {
            _runHostAsync?.Invoke(_cts.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch
        {
            _serviceStatus.dwWin32ExitCode = 1;
        }
        finally
        {
            _serviceStatus.dwCurrentState = ServiceStopped;
            _serviceStatus.dwControlsAccepted = 0;
            _serviceStatus.dwCheckPoint = 0;
            _serviceStatus.dwWaitHint = 0;
            SetServiceStatus(_statusHandle, ref _serviceStatus);
        }
    }

    private static uint HandlerEx(uint dwControl, uint dwEventType, IntPtr lpEventData, IntPtr lpContext)
    {
        switch (dwControl)
        {
            case ServiceControlStop:
            case ServiceControlShutdown:
                _serviceStatus.dwCurrentState = ServiceStopPending;
                _serviceStatus.dwWaitHint = 5000;
                SetServiceStatus(_statusHandle, ref _serviceStatus);
                _cts?.Cancel();
                return NoError;

            case ServiceControlSessionChange:
                _onSessionChange?.Invoke();
                return NoError;

            case ServiceControlInterrogate:
                SetServiceStatus(_statusHandle, ref _serviceStatus);
                return NoError;

            default:
                return NoError;
        }
    }

    private delegate void ServiceMainProc(uint argc, IntPtr argv);
    private delegate uint HandlerExProc(uint dwControl, uint dwEventType, IntPtr lpEventData, IntPtr lpContext);

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceTableEntry
    {
        public IntPtr lpServiceName;
        public ServiceMainProc? lpServiceProc;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool StartServiceCtrlDispatcherW(ServiceTableEntry[] lpServiceStartTable);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr RegisterServiceCtrlHandlerExW(
        string lpServiceName,
        HandlerExProc lpHandlerProc,
        IntPtr lpContext);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetServiceStatus(IntPtr hServiceStatus, ref ServiceStatus lpServiceStatus);
}
