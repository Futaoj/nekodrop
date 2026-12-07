// SPDX-License-Identifier: GPL-2.0-only
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace NekoDrop;

/// <summary>
/// Watches for external file/OLE drags across Windows without DLL injection or a
/// global WH_MOUSE_LL hook. Uses out-of-context WinEvent hooks to detect Shell's
/// SysDragImage window and OLE DoDragDrop capture while suppressing window moves,
/// full-screen games/presentations, and drags when nekodrop already has a panel open.
/// </summary>
public sealed class DragWatcher : IDisposable
{
    const uint EVENT_SYSTEM_CAPTURESTART = 0x0008;
    const uint EVENT_SYSTEM_CAPTUREEND = 0x0009;
    const uint EVENT_SYSTEM_MOVESIZESTART = 0x000A;
    const uint EVENT_SYSTEM_MOVESIZEEND = 0x000B;
    const uint EVENT_SYSTEM_DRAGDROPSTART = 0x000E;
    const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

    const int CandidateMovePx = 24;
    const long CandidateDelayMs = 80;

    delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
                                   int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

    [DllImport("user32.dll")]
    static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
                                         WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindow(string? className, string? windowName);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);

    [DllImport("shell32.dll")]
    static extern int SHQueryUserNotificationState(out int state);

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct GUITHREADINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hwndActive;
        public IntPtr hwndFocus;
        public IntPtr hwndCapture;
        public IntPtr hwndMenuOwner;
        public IntPtr hwndMoveSize;
        public IntPtr hwndCaret;
        public RECT rcCaret;
    }

    readonly Func<bool> _shouldSuppress;
    readonly Action<string>? _log;
    readonly WinEventDelegate _callback;
    readonly IntPtr[] _hooks;
    readonly DispatcherTimer _watchTimer;
    bool _movingWindow;
    bool _candidate;
    bool _active;
    bool _disposed;
    System.Drawing.Point _candidateOrigin;
    uint _candidateThread;
    long _candidateAt;
    long _suppressLoggedAt = long.MinValue / 2;
    long _movingAt;

    /// <summary>Raised on the UI thread when an external file/OLE drag starts.</summary>
    public event Action? DragStarted;

    /// <summary>Raised on the UI thread when the dragged mouse button is released.</summary>
    public event Action? DragEnded;

    public DragWatcher(Func<bool> shouldSuppress, Action<string>? log = null)
    {
        _shouldSuppress = shouldSuppress;
        _log = log;
        _callback = OnWinEvent;
        _watchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        _watchTimer.Tick += OnWatchTick;

        const uint flags = WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS;
        _hooks =
        [
            SetWinEventHook(EVENT_SYSTEM_CAPTURESTART, EVENT_SYSTEM_CAPTUREEND, IntPtr.Zero, _callback, 0, 0, flags),
            SetWinEventHook(EVENT_SYSTEM_MOVESIZESTART, EVENT_SYSTEM_MOVESIZEEND, IntPtr.Zero, _callback, 0, 0, flags),
            SetWinEventHook(EVENT_SYSTEM_DRAGDROPSTART, EVENT_SYSTEM_DRAGDROPSTART, IntPtr.Zero, _callback, 0, 0, flags),
        ];
    }

    void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (_disposed) return;

        switch (eventType)
        {
            case EVENT_SYSTEM_MOVESIZESTART:
                _movingWindow = true;
                _movingAt = Environment.TickCount64;
                CancelPending();
                break;

            case EVENT_SYSTEM_MOVESIZEEND:
                _movingWindow = false;
                break;

            case EVENT_SYSTEM_DRAGDROPSTART:
                if (MovingWindow() || _active || !Native.AnyDragButtonDown() || IsSuppressed()) return;
                ActivateDrag();
                break;

            case EVENT_SYSTEM_CAPTURESTART:
                if (MovingWindow() || _active || !Native.AnyDragButtonDown() || IsSuppressed()) return;
                if (HasVisibleSysDragImage())
                {
                    ActivateDrag();
                    return;
                }
                // Watch while the drag button stays held: browsers (Chrome/Edge/Firefox) first capture on
                // their main window and then hand capture off to ole32's CLIPBRDWNDCLASS inside DoDragDrop.
                BeginCandidate(thread);
                break;

            case EVENT_SYSTEM_CAPTUREEND:
                if (_candidate && !_active && !Native.AnyDragButtonDown())
                    CancelPending();
                break;
        }
    }

    // A move/size loop whose end event never arrived must not block drags for good.
    bool MovingWindow()
    {
        if (_movingWindow && Environment.TickCount64 - _movingAt > 30_000) _movingWindow = false;
        return _movingWindow;
    }

    void BeginCandidate(uint thread)
    {
        _candidate = true;
        _candidateThread = thread;
        _candidateOrigin = Forms.Cursor.Position;
        _candidateAt = Environment.TickCount64;
        if (!_watchTimer.IsEnabled) _watchTimer.Start();
    }

    void ActivateDrag()
    {
        if (_active) return;
        _candidate = false;
        _active = true;
        if (!_watchTimer.IsEnabled) _watchTimer.Start();
        DragStarted?.Invoke();
    }

    void CancelPending()
    {
        _candidate = false;
        if (!_active) _watchTimer.Stop();
    }

    void OnWatchTick(object? sender, EventArgs e)
    {
        if (_disposed) return;

        if (!Native.AnyDragButtonDown())
        {
            _watchTimer.Stop();
            _candidate = false;
            if (_active)
            {
                _active = false;
                DragEnded?.Invoke();
            }
            return;
        }

        if (MovingWindow() || IsSuppressed())
        {
            CancelPending();
            return;
        }

        if (_candidate && !_active)
        {
            if (HasVisibleSysDragImage())
            {
                ActivateDrag();
                return;
            }
            var now = Environment.TickCount64;
            var pos = Forms.Cursor.Position;
            var dx = pos.X - _candidateOrigin.X;
            var dy = pos.Y - _candidateOrigin.Y;
            if (now - _candidateAt >= CandidateDelayMs
                && dx * dx + dy * dy >= CandidateMovePx * CandidateMovePx
                && IsOleCaptureActive(_candidateThread))
            {
                ActivateDrag();
            }
        }
    }

    bool IsSuppressed()
    {
        try
        {
            if (_shouldSuppress()) return true;
            if (SHQueryUserNotificationState(out var state) == 0 && IsSuppressedNotificationState(state)
                && !(state == 2 && IsShellWindowClass(ClassNameOf(GetForegroundWindow()))))
            {
                if (Environment.TickCount64 - _suppressLoggedAt > 10_000)
                {
                    _suppressLoggedAt = Environment.TickCount64;
                    _log?.Invoke($"drag-watch: not shown, Windows reports a full-screen state ({state})");
                }
                return true;
            }
        }
        catch (Exception e)
        {
            _log?.Invoke($"drag-watch: suppress check failed: {e.Message}");
        }
        return false;
    }

    static bool HasVisibleSysDragImage()
    {
        var hwnd = FindWindow("SysDragImage", null);
        return hwnd != IntPtr.Zero && IsWindowVisible(hwnd);
    }

    static bool IsOleCaptureActive(uint candidateThread)
    {
        if (candidateThread != 0 && HasOleCaptureOnThread(candidateThread)) return true;
        // idThread == 0 queries the active foreground GUI thread directly (covers Chromium/Firefox URL drags).
        if (HasOleCaptureOnThread(0)) return true;
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        var tid = GetWindowThreadProcessId(fg, out _);
        return tid != 0 && tid != candidateThread && HasOleCaptureOnThread(tid);
    }

    static bool HasOleCaptureOnThread(uint tid)
    {
        var info = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
        return GetGUIThreadInfo(tid, ref info)
            && info.hwndCapture != IntPtr.Zero
            && IsOleCaptureClass(ClassNameOf(info.hwndCapture));
    }

    static string ClassNameOf(IntPtr hwnd)
    {
        var sb = new StringBuilder(64);
        var len = GetClassName(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString(0, len) : "";
    }

    internal static bool IsDragImageClass(string name) =>
        name is "SysDragImage" or "DragWindow";

    internal static bool IsOleCaptureClass(string name) =>
        name is "CLIPBRDWNDCLASS" or "OleMainThreadWndClass";

    // Suppress during full-screen games (QUNS_RUNNING_D3D_FULL_SCREEN=3), presentation mode (4),
    // busy full-screen (2), or full-screen Store apps (QUNS_APP=7). Quiet time (6) is not full-screen.
    internal static bool IsSuppressedNotificationState(int state) =>
        state is 2 or 3 or 4 or 7;

    // Windows reports QUNS_BUSY (2) while the desktop itself is in the foreground, because the
    // desktop window covers the screen: dragging a desktop icon must still show the window.
    internal static bool IsShellWindowClass(string name) =>
        name is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _watchTimer.Stop();
        foreach (var h in _hooks)
            if (h != IntPtr.Zero) UnhookWinEvent(h);
    }
}
