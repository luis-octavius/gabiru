using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;

namespace Gabiru.UI;

[SupportedOSPlatform("windows")]
internal static class NativeWindow
{
    private const int WsOverlapped = 0x00000000;
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsChild = 0x40000000;
    private const int WsVisible = 0x10000000;
    private const int WsCaption = 0x00C00000;
    private const int WsSysMenu = 0x00080000;

    private const int WsExTopMost = 0x00000008;
    private const int WsExToolWindow = 0x00000080;

    private const uint WmCreate = 0x0001;
    private const uint WmDestroy = 0x0002;
    private const uint WmPaint = 0x000F;
    private const uint WmClose = 0x0010;
    private const uint WmCommand = 0x0111;
    private const uint WmTimer = 0x0113;

    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;
    private const int SmCxScreen = 0;
    private const int SmCyScreen = 1;

    private const int TransparentBkMode = 1;
    private const uint DtCenter = 0x00000001;
    private const uint DtWordBreak = 0x00000010;

    private const uint TimerIdAutoClose = 1;
    private const uint TimerIdStatePoll = 2;
    private const int OkButtonId = 1001;

    private static UiOptions? _options;
    private static WndProcDelegate? _wndProcDelegate;
    private static IntPtr _bgBrush;
    private static IntPtr _titleFont;
    private static IntPtr _bodyFont;
    private static IntPtr _subFont;

    public static void Run(UiOptions options)
    {
        _options = options;
        _bgBrush = CreateSolidBrush(0x001B1818); // #18181B in BGR
        _titleFont = CreateFontW(-34, 0, 0, 0, 700, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        _bodyFont = CreateFontW(-22, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        _subFont = CreateFontW(-15, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");

        var hInstance = GetModuleHandleW(null);
        var className = "GabiruUiWindowClass";
        _wndProcDelegate = WndProc;

        var wc = new WndClassExW
        {
            cbSize = (uint)Marshal.SizeOf<WndClassExW>(),
            style = 0x0003,
            lpfnWndProc = _wndProcDelegate,
            hInstance = hInstance,
            hbrBackground = _bgBrush,
            lpszClassName = className
        };

        RegisterClassExW(ref wc);

        int x, y, width, height, style, exStyle;
        if (options.Mode == UiMode.Lock)
        {
            x = GetSystemMetrics(SmXVirtualScreen);
            y = GetSystemMetrics(SmYVirtualScreen);
            width = GetSystemMetrics(SmCxVirtualScreen);
            height = GetSystemMetrics(SmCyVirtualScreen);
            if (width <= 0 || height <= 0)
            {
                x = 0;
                y = 0;
                width = GetSystemMetrics(SmCxScreen);
                height = GetSystemMetrics(SmCyScreen);
            }
            style = WsPopup | WsVisible;
            exStyle = WsExTopMost | WsExToolWindow;
        }
        else
        {
            width = 600;
            height = 320;
            var screenW = GetSystemMetrics(SmCxScreen);
            var screenH = GetSystemMetrics(SmCyScreen);
            x = Math.Max(0, (screenW - width) / 2);
            y = Math.Max(0, (screenH - height) / 2);
            style = WsOverlapped | WsCaption | WsSysMenu | WsVisible;
            exStyle = WsExTopMost | WsExToolWindow;
        }

        var hwnd = CreateWindowExW(
            exStyle,
            className,
            options.Title,
            style,
            x, y, width, height,
            IntPtr.Zero,
            IntPtr.Zero,
            hInstance,
            IntPtr.Zero);

        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        ShowWindow(hwnd, 5);
        UpdateWindow(hwnd);
        SetForegroundWindow(hwnd);

        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }

        DeleteObject(_bgBrush);
        DeleteObject(_titleFont);
        DeleteObject(_bodyFont);
        DeleteObject(_subFont);
    }

    private static IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        var opts = _options;
        switch (msg)
        {
            case WmCreate:
                if (opts is not null)
                {
                    if (opts.Mode == UiMode.Message)
                    {
                        var btn = CreateWindowExW(
                            0,
                            "BUTTON",
                            "Entendi (OK)",
                            WsChild | WsVisible | 0x00000001,
                            210, 225, 180, 42,
                            hwnd,
                            new IntPtr(OkButtonId),
                            GetModuleHandleW(null),
                            IntPtr.Zero);
                        SendMessageW(btn, 0x0030, _subFont, new IntPtr(1));

                        if (opts.TimeoutSeconds > 0)
                        {
                            SetTimer(hwnd, TimerIdAutoClose, (uint)opts.TimeoutSeconds * 1000u, IntPtr.Zero);
                        }
                    }
                    else
                    {
                        SetTimer(hwnd, TimerIdStatePoll, 1000u, IntPtr.Zero);
                    }
                }
                return IntPtr.Zero;

            case WmCommand:
                if ((wParam.ToInt64() & 0xFFFF) == OkButtonId)
                {
                    DestroyWindow(hwnd);
                    return IntPtr.Zero;
                }
                break;

            case WmTimer:
                var timerId = (uint)wParam.ToInt64();
                if (timerId == TimerIdAutoClose)
                {
                    DestroyWindow(hwnd);
                    return IntPtr.Zero;
                }
                if (timerId == TimerIdStatePoll)
                {
                    if (ShouldCloseLockOverlay(opts?.StateFilePath))
                    {
                        DestroyWindow(hwnd);
                        return IntPtr.Zero;
                    }
                    SetForegroundWindow(hwnd);
                    InvalidateRect(hwnd, IntPtr.Zero, false);
                    return IntPtr.Zero;
                }
                break;

            case WmClose:
                if (opts?.Mode == UiMode.Lock || opts?.Mode == UiMode.Message)
                {
                    return IntPtr.Zero;
                }
                break;

            case WmPaint:
                PaintWindow(hwnd, opts);
                return IntPtr.Zero;

            case WmDestroy:
                PostQuitMessage(0);
                return IntPtr.Zero;
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private static void PaintWindow(IntPtr hwnd, UiOptions? opts)
    {
        var hdc = BeginPaint(hwnd, out var ps);
        try
        {
            GetClientRect(hwnd, out var rect);
            FillRect(hdc, ref rect, _bgBrush);
            SetBkMode(hdc, TransparentBkMode);

            if (opts is null) return;

            var width = rect.Right - rect.Left;
            var height = rect.Bottom - rect.Top;

            if (opts.Mode == UiMode.Lock)
            {
                var titleRect = new Rect { Left = 60, Top = height / 2 - 140, Right = width - 60, Bottom = height / 2 - 70 };
                SelectObject(hdc, _titleFont);
                SetTextColor(hdc, 0x006B6BFF); // soft red in BGR
                DrawTextW(hdc, opts.Title, opts.Title.Length, ref titleRect, DtCenter | DtWordBreak);

                var msgRect = new Rect { Left = 80, Top = height / 2 - 40, Right = width - 80, Bottom = height / 2 + 80 };
                SelectObject(hdc, _bodyFont);
                SetTextColor(hdc, 0x00F4F4F5);
                DrawTextW(hdc, opts.Message, opts.Message.Length, ref msgRect, DtCenter | DtWordBreak);

                var timeText = $"Horário atual: {DateTime.Now:HH:mm:ss}";
                var timeRect = new Rect { Left = 80, Top = height / 2 + 110, Right = width - 80, Bottom = height / 2 + 150 };
                SelectObject(hdc, _subFont);
                SetTextColor(hdc, 0x00A1A1AA);
                DrawTextW(hdc, timeText, timeText.Length, ref timeRect, DtCenter);
            }
            else
            {
                var titleRect = new Rect { Left = 30, Top = 28, Right = width - 30, Bottom = 80 };
                SelectObject(hdc, _titleFont);
                SetTextColor(hdc, 0x00FAD060); // soft amber/blue accent in BGR
                DrawTextW(hdc, opts.Title, opts.Title.Length, ref titleRect, DtCenter | DtWordBreak);

                var msgRect = new Rect { Left = 40, Top = 95, Right = width - 40, Bottom = 205 };
                SelectObject(hdc, _bodyFont);
                SetTextColor(hdc, 0x00F4F4F5);
                DrawTextW(hdc, opts.Message, opts.Message.Length, ref msgRect, DtCenter | DtWordBreak);
            }
        }
        finally
        {
            EndPaint(hwnd, ref ps);
        }
    }

    private static bool ShouldCloseLockOverlay(string? stateFilePath)
    {
        if (string.IsNullOrWhiteSpace(stateFilePath) || !File.Exists(stateFilePath))
        {
            return false;
        }

        try
        {
            var json = File.ReadAllText(stateFilePath);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var isLocked = root.TryGetProperty("isLocked", out var l) && l.GetBoolean();
            var isSchedLocked = root.TryGetProperty("isScheduleLocked", out var sl) && sl.GetBoolean();
            return !isLocked && !isSchedLocked;
        }
        catch
        {
            return false;
        }
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassExW
    {
        public uint cbSize;
        public uint style;
        public WndProcDelegate lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PaintStruct
    {
        public IntPtr hdc;
        public bool fErase;
        public Rect rcPaint;
        public bool fRestore;
        public bool fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] rgbReserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WndClassExW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(
        int dwExStyle, string lpClassName, string lpWindowName, int dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool UpdateWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out Msg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll")]
    private static extern UIntPtr SetTimer(IntPtr hWnd, uint nIDEvent, uint uElapse, IntPtr lpTimerFunc);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out Rect lpRect);

    [DllImport("user32.dll")]
    private static extern IntPtr BeginPaint(IntPtr hWnd, out PaintStruct lpPaint);

    [DllImport("user32.dll")]
    private static extern bool EndPaint(IntPtr hWnd, ref PaintStruct lpPaint);

    [DllImport("user32.dll")]
    private static extern int FillRect(IntPtr hDC, ref Rect lprc, IntPtr hbr);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DrawTextW(IntPtr hdc, string lpchText, int cchText, ref Rect lprc, uint format);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(uint color);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFontW(
        int nHeight, int nWidth, int nEscapement, int nOrientation, int fnWeight,
        uint fdwItalic, uint fdwUnderline, uint fdwStrikeOut, uint fdwCharSet,
        uint fdwOutputPrecision, uint fdwClipPrecision, uint fdwQuality, uint fdwPitchAndFamily,
        string lpszFace);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern int SetBkMode(IntPtr hdc, int iBkMode);

    [DllImport("gdi32.dll")]
    private static extern uint SetTextColor(IntPtr hdc, uint crColor);
}
