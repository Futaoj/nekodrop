// SPDX-License-Identifier: GPL-2.0-only
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace NekoDrop;

/// <summary>Windows 11 window chrome: Mica backdrop, dark title bar, rounded corners.</summary>
public static class Native
{
    const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static bool AppsUseDarkTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Margins { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    static bool TransparencyEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("EnableTransparency") is not int v || v != 0;
    }

    /// <summary>
    /// Windows' "Show accent colour on title bars and window borders". With it on, DWM
    /// tints an active window's Mica with the accent colour, and nekodrop's title-bar
    /// buttons and title (drawn for the untinted backdrop) lose their contrast (#298).
    /// Those windows then get the solid backdrop, as with transparency effects off.
    /// </summary>
    static bool AccentOnTitleBars()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
        return key?.GetValue("ColorPrevalence") is int v && v == 1;
    }

    /// <summary>Mica is used on Windows 11 22H2+, with transparency effects on and the accent colour off the title bars.</summary>
    internal static bool MicaAllowed(int build, bool transparency, bool accentOnTitleBars) =>
        build >= 22621 && transparency && !accentOnTitleBars;

    /// <summary>
    /// Dark title bar, rounded corners, and Mica on Windows 11 22H2+ with
    /// transparency effects on (disabled for Manga skins so they always stay
    /// crisp opaque paper without wallpaper colour tinting on focus).
    /// </summary>
    public static bool ApplyMica(Window w)
    {
        var hwnd = new WindowInteropHelper(w).EnsureHandle();
        var theme = Theme.Current;
        int dark = theme.Dark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        int cornerPref = theme.WindowCorners switch
        {
            "square" => 1,      // DWMWCP_DONOTROUND
            "roundSmall" => 3,  // DWMWCP_ROUNDSMALL
            _ => 2,             // DWMWCP_ROUND
        };
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));
        if (!theme.UseMica)
        {
            if (Environment.OSVersion.Version.Build >= 22621)
            {
                int noneBackdrop = 1; // DWMSBT_NONE: crisp solid backdrop without Mica tint
                DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref noneBackdrop, sizeof(int));
            }
            if (HwndSource.FromHwnd(hwnd) is { CompositionTarget: { } solidTarget })
                solidTarget.BackgroundColor = theme.WindowBackdropColor;
            return false;
        }
        if (!MicaAllowed(Environment.OSVersion.Version.Build, TransparencyEnabled(), AccentOnTitleBars())) return false;
        if (HwndSource.FromHwnd(hwnd) is not { CompositionTarget: { } target }) return false;
        var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        if (DwmExtendFrameIntoClientArea(hwnd, ref margins) != 0) return false;
        int backdropType = theme.BackdropMode switch
        {
            "acrylic" => 3, // DWMSBT_TRANSIENTWINDOW (frosted Acrylic blur)
            "tabbed" => 4,  // DWMSBT_TABBEDWINDOW (Mica Alt)
            _ => 2,         // DWMSBT_MAINWINDOW (Mica)
        };
        if (DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdropType, sizeof(int)) != 0)
        {
            var none = new Margins();
            DwmExtendFrameIntoClientArea(hwnd, ref none);
            return false;
        }
        target.BackgroundColor = System.Windows.Media.Colors.Transparent;
        return true;
    }

    /// <summary>
    /// Applies or removes Windows 11 Mica backdrop for <paramref name="w"/> according to the
    /// active theme. Safe to call both on window creation and live when switching themes in Settings.
    /// </summary>
    public static void SyncBackdrop(Window w)
    {
        if (w.AllowsTransparency) return;
        if (new WindowInteropHelper(w).Handle == IntPtr.Zero) return;
        if (ApplyMica(w)) w.Background = System.Windows.Media.Brushes.Transparent;
        else w.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, Theme.Current.WindowBackgroundKey);
    }

    /// <summary>
    /// The design's window: no system title bar (each window draws its own,
    /// 40 px, with its own buttons), Mica where Windows has it, the theme's
    /// solid background elsewhere.
    /// </summary>
    public static void Chrome(Window w, double caption = 40)
    {
        System.Windows.Shell.WindowChrome.SetWindowChrome(w, new System.Windows.Shell.WindowChrome
        {
            CaptionHeight = caption,
            GlassFrameThickness = new Thickness(-1),
            ResizeBorderThickness = new Thickness(6),
            UseAeroCaptionButtons = false,
        });
        w.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, Theme.Current.WindowBackgroundKey);
        w.SourceInitialized += (_, _) =>
        {
            NoSystemButtons(w);
            FitWorkArea(w);
            SyncBackdrop(w);
        };
    }

    const int GWL_STYLE = -16;
    const int WS_SYSMENU = 0x00080000;

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int key);

    /// <summary>The left mouse button is held now, whichever program has the focus (#45).</summary>
    public static bool LeftButtonDown()
    {
        // VK_LBUTTON is the physical left button; with the buttons swapped it is VK_RBUTTON.
        var key = System.Windows.Forms.SystemInformation.MouseButtonsSwapped ? 0x02 : 0x01;
        return (GetAsyncKeyState(key) & 0x8000) != 0;
    }

    /// <summary>Either mouse button used for drag-and-drop (left or right) is currently held.</summary>
    public static bool AnyDragButtonDown() =>
        (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    /// <summary>
    /// With the DWM frame over the whole window (Mica), Windows draws its own
    /// minimize / maximize / close buttons over the design's, a second set in
    /// the corner. Without the system menu style it draws none; the window
    /// still minimizes from the taskbar and closes with Alt+F4.
    /// </summary>
    static void NoSystemButtons(Window w)
    {
        var hwnd = new WindowInteropHelper(w).EnsureHandle();
        SetWindowLong(hwnd, GWL_STYLE, GetWindowLong(hwnd, GWL_STYLE) & ~WS_SYSMENU);
    }

    /// <summary>The work area (no taskbar) of the screen under the mouse, in WPF units.</summary>
    public static Rect WorkArea(Window w)
    {
        var area = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
        var m = PresentationSource.FromVisual(w)?.CompositionTarget?.TransformFromDevice ?? System.Windows.Media.Matrix.Identity;
        var tl = m.Transform(new Point(area.Left, area.Top));
        var br = m.Transform(new Point(area.Right, area.Bottom));
        return new Rect(tl, br);
    }

    /// <summary>
    /// The work area of the screen that actually owns <paramref name="w"/>. A
    /// narrow panel sits against the right edge of one monitor; dialogs centred
    /// on that panel can otherwise cross the monitor seam or leave the work area.
    /// </summary>
    public static Rect WorkAreaOf(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        var area = hwnd != IntPtr.Zero
            ? System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea
            : System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
        var m = PresentationSource.FromVisual(w)?.CompositionTarget?.TransformFromDevice ?? System.Windows.Media.Matrix.Identity;
        var tl = m.Transform(new Point(area.Left, area.Top));
        var br = m.Transform(new Point(area.Right, area.Bottom));
        return new Rect(tl, br);
    }

    /// <summary>
    /// Puts a fixed-size panel in the bottom-right corner of the work area of
    /// the screen under the mouse. Positions in physical pixels so this also
    /// works before the window has a PresentationSource and when the target
    /// screen has a different DPI from the window's current screen.
    /// </summary>
    /// <summary>Which side of a screen the taskbar is on: 0 left, 1 top, 2 right, 3 bottom.</summary>
    public static int TaskbarEdge(System.Windows.Forms.Screen screen)
    {
        var b = screen.Bounds;
        var a = screen.WorkingArea;
        if (a.Top > b.Top) return 1;
        if (a.Left > b.Left) return 0;
        if (a.Right < b.Right) return 2;
        if (a.Bottom < b.Bottom) return 3;
        // Auto-hide: the work area is the whole screen, so ask the shell (#176).
        var data = new APPBARDATA { cbSize = (uint)Marshal.SizeOf<APPBARDATA>() };
        try
        {
            if (SHAppBarMessage(5 /* ABM_GETTASKBARPOS */, ref data) != IntPtr.Zero && data.uEdge <= 3)
                return (int)data.uEdge;
        }
        catch (Exception) { }
        return 3;
    }

    /// <summary>
    /// The work area, less an auto-hidden taskbar. With auto-hide the work area is the
    /// whole screen, so a panel docked to its bottom went under the taskbar as soon as
    /// the taskbar slid up (#255); Windows' own flyouts keep clear of it.
    /// </summary>
    static System.Drawing.Rectangle DockArea(System.Windows.Forms.Screen screen)
    {
        var a = screen.WorkingArea;
        var data = new APPBARDATA { cbSize = (uint)Marshal.SizeOf<APPBARDATA>() };
        try
        {
            if (SHAppBarMessage(5 /* ABM_GETTASKBARPOS */, ref data) == IntPtr.Zero || data.uEdge > 3) return a;
        }
        catch (Exception) { return a; }
        var bar = System.Drawing.Rectangle.FromLTRB(data.rc.Left, data.rc.Top, data.rc.Right, data.rc.Bottom);
        if (!bar.IntersectsWith(screen.Bounds)) return a; // the taskbar is on another monitor
        var thick = data.uEdge is 0 or 2 ? bar.Width : bar.Height;
        if (thick <= 0 || thick > (data.uEdge is 0 or 2 ? a.Width : a.Height) / 3) return a;
        if (a == screen.Bounds)
        {
            // Auto-hidden: Windows reserves nothing, but the bar slides over the panel.
            return data.uEdge switch
            {
                0 => System.Drawing.Rectangle.FromLTRB(a.Left + thick, a.Top, a.Right, a.Bottom),
                1 => System.Drawing.Rectangle.FromLTRB(a.Left, a.Top + thick, a.Right, a.Bottom),
                2 => System.Drawing.Rectangle.FromLTRB(a.Left, a.Top, a.Right - thick, a.Bottom),
                _ => System.Drawing.Rectangle.FromLTRB(a.Left, a.Top, a.Right, a.Bottom - thick),
            };
        }
        // The touch-optimized taskbar of a 2-in-1 in tablet posture reserves only its
        // collapsed height and grows over the work area when expanded (#255): keep
        // clear of the bar as it is now as well.
        return data.uEdge switch
        {
            0 when bar.Right > a.Left => System.Drawing.Rectangle.FromLTRB(bar.Right, a.Top, a.Right, a.Bottom),
            1 when bar.Bottom > a.Top => System.Drawing.Rectangle.FromLTRB(a.Left, bar.Bottom, a.Right, a.Bottom),
            2 when bar.Left < a.Right => System.Drawing.Rectangle.FromLTRB(a.Left, a.Top, bar.Left, a.Bottom),
            3 when bar.Top < a.Bottom => System.Drawing.Rectangle.FromLTRB(a.Left, a.Top, a.Right, bar.Top),
            _ => a,
        };
    }

    /// <summary>The taskbar side of the screen under the mouse.</summary>
    public static int TaskbarEdgeAtCursor() =>
        TaskbarEdge(System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position));

    /// <summary>
    /// Next to the tray of the screen under the mouse, like Windows' own flyouts:
    /// bottom right for a bottom taskbar, top right for a top one, and the bottom
    /// corner beside a left or right one (#176).
    /// </summary>
    public static void DockBottomRight(Window w, double width, double tall, double gap)
    {
        var cursor = System.Windows.Forms.Cursor.Position;
        var screen = System.Windows.Forms.Screen.FromPoint(cursor);
        var scale = DpiScaleAt(cursor, w);
        var widthPx = (int)Math.Round(width * scale);
        var gapPx = (int)Math.Round(gap * scale);
        var area = DockArea(screen);
        var maxHeight = Math.Max(1, (area.Height - 2 * gapPx) / scale);
        var height = Math.Min(tall, maxHeight);
        var heightPx = (int)Math.Round(height * scale);
        var edge = TaskbarEdge(screen);
        var left = edge == 0 ? area.Left + gapPx : area.Right - widthPx - gapPx;
        var top = edge == 1 ? area.Top + gapPx : area.Bottom - heightPx - gapPx;
        w.Width = width;
        w.Height = height;
        SetWindowPos(new WindowInteropHelper(w).Handle, IntPtr.Zero, left, top, widthPx, heightPx,
            SWP_NOZORDER | SWP_NOACTIVATE);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct APPBARDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [DllImport("shell32.dll")]
    static extern IntPtr SHAppBarMessage(uint message, ref APPBARDATA data);

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromPoint(POINT point, uint flags);

    [DllImport("shcore.dll")]
    static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr hwnd);

    static double DpiScaleAt(System.Drawing.Point point, Window w)
    {
        var monitor = MonitorFromPoint(new POINT { X = point.X, Y = point.Y }, 2 /* nearest */);
        if (monitor != IntPtr.Zero && GetDpiForMonitor(monitor, 0 /* effective */, out var dpiX, out _) == 0 && dpiX > 0)
            return dpiX / 96.0;
        var dpi = GetDpiForWindow(new WindowInteropHelper(w).Handle);
        return dpi > 0 ? dpi / 96.0 : 1.0;
    }

    /// <summary>
    /// Shows a native file/folder dialog, then keeps it on the owner's screen.
    /// Windows centres these dialogs on the owner window, but the panel is a
    /// narrow window glued to the right edge; at 125 % the dialog is wider than
    /// the remaining space and is pushed across the monitor seam. Move it to
    /// the centre of the owner's work area after it becomes visible.
    /// </summary>
    public static bool ShowDialog(Window owner, CommonDialog dialog, string title)
    {
        var ownerHwnd = new WindowInteropHelper(owner).Handle;
        var work = System.Windows.Forms.Screen.FromHandle(ownerHwnd).WorkingArea;
        using var stop = new System.Threading.CancellationTokenSource();
        var thread = new System.Threading.Thread(() =>
        {
            for (var attempts = 0; attempts < 100 && !stop.IsCancellationRequested; attempts++)
            {
                System.Threading.Thread.Sleep(40);
                var hwnd = FindDialog((uint)Environment.ProcessId, title);
                if (hwnd == IntPtr.Zero) continue;
                GetWindowRect(hwnd, out var r);
                var width = r.Right - r.Left;
                var height = r.Bottom - r.Top;
                if (width <= 200 || height <= 200) continue;
                var fitWidth = Math.Min(width, work.Width - 16);
                var fitHeight = Math.Min(height, work.Height - 16);
                var x = work.Left + (work.Width - fitWidth) / 2;
                var y = work.Top + (work.Height - fitHeight) / 2;
                SetWindowPos(hwnd, IntPtr.Zero, x, y, fitWidth, fitHeight,
                    SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
                return;
            }
        })
        {
            IsBackground = true,
        };
        thread.Start();
        try { return dialog.ShowDialog(owner) == true; }
        finally
        {
            stop.Cancel();
            thread.Join(200);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetWindowText(IntPtr hwnd, System.Text.StringBuilder text, int max);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    public const int WM_MOVING = 0x0216;

    /// <summary>
    /// Places a transparent size-to-content floating window at either a saved free position
    /// (<paramref name="dock"/> == "custom" with <paramref name="freeX"/>/<paramref name="freeY"/> in 0..1)
    /// or a preset screen edge ("right", "left", "top", "bottom"), always clamped inside the monitor's work area.
    /// </summary>
    public static void DockFloat(
        Window w, System.Drawing.Point anchorPoint, string dock, double anchor,
        double freeX = -1, double freeY = -1, double gap = 14)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return;
        var screen = System.Windows.Forms.Screen.FromPoint(anchorPoint);
        var scale = DpiScaleAt(anchorPoint, w);
        var widthPx = (int)Math.Round(w.ActualWidth * scale);
        var heightPx = (int)Math.Round(w.ActualHeight * scale);
        if (widthPx <= 0 || heightPx <= 0) return;
        var work = DockArea(screen);
        var gapPx = (int)Math.Round(gap * scale);
        var edge = TaskbarEdge(screen);
        var (left, top) = ComputeFloatPosition(dock, anchor, freeX, freeY, edge, widthPx, heightPx,
            work.Left, work.Top, work.Right, work.Bottom, gapPx);
        SetWindowPos(hwnd, IntPtr.Zero, left, top, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    internal static (int Left, int Top) ClampFloatOrigin(
        int left, int top, int widthPx, int heightPx,
        int workLeft, int workTop, int workRight, int workBottom)
    {
        var maxLeft = Math.Max(workLeft, workRight - widthPx);
        var maxTop = Math.Max(workTop, workBottom - heightPx);
        return (Math.Clamp(left, workLeft, maxLeft), Math.Clamp(top, workTop, maxTop));
    }

    internal static (int Left, int Top) ComputeFloatPosition(
        string? dock, double anchor, double freeX, double freeY, int taskbarEdge,
        int widthPx, int heightPx,
        int workLeft, int workTop, int workRight, int workBottom, int gapPx)
    {
        if (string.Equals(dock, "custom", StringComparison.Ordinal) && freeX is >= 0 and <= 1 && freeY is >= 0 and <= 1)
        {
            var freeUsableW = Math.Max(0, (workRight - workLeft) - widthPx);
            var freeUsableH = Math.Max(0, (workBottom - workTop) - heightPx);
            var rawLeft = workLeft + (int)Math.Round(freeUsableW * freeX);
            var rawTop = workTop + (int)Math.Round(freeUsableH * freeY);
            return ClampFloatOrigin(rawLeft, rawTop, widthPx, heightPx, workLeft, workTop, workRight, workBottom);
        }

        var usableW = Math.Max(0, (workRight - workLeft) - 2 * gapPx - widthPx);
        var usableH = Math.Max(0, (workBottom - workTop) - 2 * gapPx - heightPx);
        var hasAnchor = anchor is >= 0 and <= 1;
        int presetLeft, presetTop;
        switch (dock)
        {
            case "left":
                presetLeft = workLeft + gapPx;
                presetTop = workTop + gapPx + (int)Math.Round(usableH * (hasAnchor ? anchor : (taskbarEdge == 1 ? 0.0 : 1.0)));
                break;
            case "top":
                presetLeft = workLeft + gapPx + (int)Math.Round(usableW * (hasAnchor ? anchor : 0.5));
                presetTop = workTop + gapPx;
                break;
            case "bottom":
                presetLeft = workLeft + gapPx + (int)Math.Round(usableW * (hasAnchor ? anchor : 1.0));
                presetTop = workBottom - heightPx - gapPx;
                break;
            default: // "right"
                presetLeft = workRight - widthPx - gapPx;
                presetTop = workTop + gapPx + (int)Math.Round(usableH * (hasAnchor ? anchor : (taskbarEdge == 1 ? 0.0 : 1.0)));
                break;
        }
        return ClampFloatOrigin(presetLeft, presetTop, widthPx, heightPx, workLeft, workTop, workRight, workBottom);
    }

    /// <summary>Clamps a WM_MOVING rectangle in place so the floating window stays inside the cursor monitor's work area while dragging.</summary>
    public static void ClampMovingRect(IntPtr lParam)
    {
        if (lParam == IntPtr.Zero) return;
        var rect = Marshal.PtrToStructure<RECT>(lParam);
        var width = Math.Max(1, rect.Right - rect.Left);
        var height = Math.Max(1, rect.Bottom - rect.Top);
        var work = DockArea(System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position));
        var (left, top) = ClampFloatOrigin(rect.Left, rect.Top, width, height,
            work.Left, work.Top, work.Right, work.Bottom);
        if (left == rect.Left && top == rect.Top) return;
        rect.Left = left;
        rect.Top = top;
        rect.Right = left + width;
        rect.Bottom = top + height;
        Marshal.StructureToPtr(rect, lParam, false);
    }

    /// <summary>Returns the current screen-pixel top-left of <paramref name="w"/>, or null if unavailable.</summary>
    public static (int Left, int Top)? GetWindowOrigin(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        return hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var rect) ? (rect.Left, rect.Top) : null;
    }

    /// <summary>
    /// Clamps the floating window inside its monitor's work area without snapping to any edge,
    /// returning its usable-space normalized (X, Y) ratios in 0..1 so small capsules and taller
    /// expanded cards remain anchored to the same screen region.
    /// </summary>
    public static (double X, double Y, System.Drawing.Point Center) CaptureFreeFloatPosition(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var rect))
            return (-1, -1, System.Windows.Forms.Cursor.Position);
        var widthPx = Math.Max(1, rect.Right - rect.Left);
        var heightPx = Math.Max(1, rect.Bottom - rect.Top);
        var center = new System.Drawing.Point((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);
        var work = DockArea(System.Windows.Forms.Screen.FromPoint(center));
        var (left, top) = ClampFloatOrigin(rect.Left, rect.Top, widthPx, heightPx,
            work.Left, work.Top, work.Right, work.Bottom);
        if (left != rect.Left || top != rect.Top)
            SetWindowPos(hwnd, IntPtr.Zero, left, top, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        var (x, y) = ComputeFreeRatioFromOrigin(left, top, widthPx, heightPx, work.Left, work.Top, work.Right, work.Bottom);
        return (x, y, new System.Drawing.Point(left + widthPx / 2, top + heightPx / 2));
    }

    internal static (double X, double Y) ComputeFreeRatioFromOrigin(
        int left, int top, int widthPx, int heightPx,
        int workLeft, int workTop, int workRight, int workBottom)
    {
        var usableW = Math.Max(0, (workRight - workLeft) - widthPx);
        var usableH = Math.Max(0, (workBottom - workTop) - heightPx);
        var x = usableW > 0 ? Math.Clamp((left - workLeft) / (double)usableW, 0.0, 1.0) : 0.0;
        var y = usableH > 0 ? Math.Clamp((top - workTop) / (double)usableH, 0.0, 1.0) : 0.0;
        return (x, y);
    }

    const int GWL_EXSTYLE = -20;
    const int WS_EX_TOOLWINDOW = 0x00000080;
    const int WS_EX_NOACTIVATE = 0x08000000;

    /// <summary>Keeps a floating window out of Alt+Tab and optionally prevents focus stealing while peeking.</summary>
    public static void SetFloatingExStyle(Window w, bool noActivate)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return;
        var ex = GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW;
        ex = noActivate ? (ex | WS_EX_NOACTIVATE) : (ex & ~WS_EX_NOACTIVATE);
        SetWindowLong(hwnd, GWL_EXSTYLE, ex);
    }

    const uint SWP_NOSIZE = 0x0001;
    const uint SWP_NOZORDER = 0x0004;
    const uint SWP_NOACTIVATE = 0x0010;
    const uint SWP_NOOWNERZORDER = 0x0200;

    static IntPtr FindDialog(uint processId, string title)
    {
        var found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid != processId || !IsWindowVisible(hwnd)) return true;
            var text = new System.Text.StringBuilder(256);
            if (GetWindowText(hwnd, text, text.Capacity) <= 0) return true;
            if (!string.Equals(text.ToString(), title, StringComparison.Ordinal)) return true;
            found = hwnd;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>
    /// A window taller or wider than the screen (a laptop at 150 % has 720
    /// units) is cut off at the bottom: shrink it to the work area, centred.
    /// </summary>
    static void FitWorkArea(Window w)
    {
        if (w.Left < -10000) return; // drawn off screen for a snapshot
        if (w.WindowStartupLocation == WindowStartupLocation.CenterScreen)
        {
            var cursor = System.Windows.Forms.Cursor.Position;
            var screen = System.Windows.Forms.Screen.FromPoint(cursor);
            var scale = DpiScaleAt(cursor, w);
            var maxW = Math.Max(1, (screen.WorkingArea.Width - 16) / scale);
            var maxH = Math.Max(1, (screen.WorkingArea.Height - 16) / scale);
            var width = Math.Min(w.Width, maxW);
            var height = Math.Min(w.Height, maxH);
            if (w.MinWidth > width) w.MinWidth = width;
            if (w.MinHeight > height) w.MinHeight = height;
            w.Width = width;
            w.Height = height;
            var wPx = (int)Math.Round(width * scale);
            var hPx = (int)Math.Round(height * scale);
            var left = screen.WorkingArea.Left + (screen.WorkingArea.Width - wPx) / 2;
            var top = screen.WorkingArea.Top + (screen.WorkingArea.Height - hPx) / 2;
            SetWindowPos(new WindowInteropHelper(w).Handle, IntPtr.Zero, left, top, wPx, hPx,
                SWP_NOZORDER | SWP_NOACTIVATE);
            return;
        }
        var a = WorkArea(w);
        if (w.Height > a.Height - 16) w.Height = a.Height - 16;
        if (w.Width > a.Width - 16) w.Width = a.Width - 16;
        if (w.MinHeight > w.Height) w.MinHeight = w.Height;
        if (w.MinWidth > w.Width) w.MinWidth = w.Width;
    }

    /// <summary>The user's accent color (DWM colorization), opaque.</summary>
    public static System.Windows.Media.Color Accent()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
        if (key?.GetValue("AccentColor") is int abgr)
            return System.Windows.Media.Color.FromRgb((byte)abgr, (byte)(abgr >> 8), (byte)(abgr >> 16));
        return System.Windows.Media.Color.FromRgb(0x00, 0x67, 0xC0);
    }
}
