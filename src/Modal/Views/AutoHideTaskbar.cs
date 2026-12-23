using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace Modal.Views;

/// <summary>
/// Keeps an auto-hiding taskbar reachable over a maximized Modal.
/// </summary>
/// <remarks>
/// Modal draws its own title bar, so its window has no caption. A captionless window whose outer edges cover the whole
/// monitor is what Windows takes for a full-screen app (a game, a video): Windows then reports it as busy, and an
/// auto-hiding taskbar never slides back up. With the taskbar hidden, a maximized window covers the whole monitor.
/// So while Modal is maximized, the window itself stops 1 px short of each monitor edge that has an auto-hiding
/// taskbar (WM_WINDOWPOSCHANGING, as Windows places it: the maximized size it asks for, WM_GETMINMAXINFO, gets
/// overridden), and its content reaches that edge (WM_NCCALCSIZE), so nothing else moves.
/// 1.2.0 to 1.3.1 added the caption style to the window instead. Once a window has been maximized with a caption,
/// Windows no longer draws its resize border as invisible, which left a white, then black, band around the window.
/// An early 2.0 build pulled in only the content, which Windows doesn't look at: it still took the window for full screen.
/// </remarks>
internal static class AutoHideTaskbar
{
    private const uint WmWindowPosChanging = 0x0046, SwpNoSize = 0x0001, SwpNoMove = 0x0002;
    private const uint WmNcCalcSize = 0x0083, AbmGetAutoHideBarEx = 0x0000000B;
    private const uint MonitorDefaultToNearest = 2;
    private const uint SwpNoZOrder = 0x0004, SwpNoActivate = 0x0010, SwpFrameChanged = 0x0020;

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);

    /// <summary>Held for as long as the windows live, so the collector never takes the callback Windows calls.</summary>
    private static readonly SubclassProc Proc = OnMessage;

    public static void Keep(Window window)
    {
        if (!OperatingSystem.IsWindows() || window.TryGetPlatformHandle()?.Handle is not { } hwnd || hwnd == IntPtr.Zero) return;
        try
        {
            SetWindowSubclass(hwnd, Proc, UIntPtr.Zero, UIntPtr.Zero);
            // Opened maximized, it was maximized before this was here: shorten it once now
            if (IsZoomed(hwnd) && AutoHideEdges(hwnd, out var monitor) is { } edges && GetWindowRect(hwnd, out var rect))
            {
                if (edges[0]) rect.Left = monitor.Left + 1;
                if (edges[1]) rect.Top = monitor.Top + 1;
                if (edges[2]) rect.Right = monitor.Right - 1;
                if (edges[3]) rect.Bottom = monitor.Bottom - 1;
                SetWindowPos(hwnd, IntPtr.Zero, rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top,
                    SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Not a Windows that has these: maximized stays as Avalonia makes it
        }
    }

    private static IntPtr OnMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
    {
        if (msg == WmWindowPosChanging)
        {
            var result = DefSubclassProc(hWnd, msg, wParam, lParam);
            if (IsZoomed(hWnd)) ShortenPlacement(hWnd, lParam);
            return result;
        }
        if (msg == WmNcCalcSize && wParam != IntPtr.Zero)
        {
            // NCCALCSIZE_PARAMS starts with a RECT: the proposed window rectangle going in, the client area coming out
            var window = Marshal.PtrToStructure<Rect>(lParam);
            var result = DefSubclassProc(hWnd, msg, wParam, lParam);
            if (IsZoomed(hWnd)) ReachShortenedEdges(hWnd, lParam, window);
            return result;
        }
        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    /// <summary>The monitor edges (left, top, right, bottom) that have an auto-hiding taskbar.</summary>
    private static bool[]? AutoHideEdges(IntPtr hWnd, out Rect monitor)
    {
        monitor = default;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(MonitorFromWindow(hWnd, MonitorDefaultToNearest), ref info)) return null;
        monitor = info.Monitor;
        var edges = new bool[4];
        var any = false;
        for (uint edge = 0; edge < 4; edge++)
        {
            var bar = new AppBarData { Size = Marshal.SizeOf<AppBarData>(), Edge = edge, Rect = info.Monitor };
            any |= edges[edge] = SHAppBarMessage(AbmGetAutoHideBarEx, ref bar) != IntPtr.Zero;
        }
        return any ? edges : null;
    }

    /// <summary>The maximized window as it's placed (WINDOWPOS: x, y, cx, cy at 16 to 28, flags at 32): 1 px inside the
    /// monitor on each auto-hide edge.</summary>
    private static void ShortenPlacement(IntPtr hWnd, IntPtr lParam)
    {
        var flags = (uint)Marshal.ReadInt32(lParam, 32);
        if ((flags & (SwpNoSize | SwpNoMove)) != 0 || AutoHideEdges(hWnd, out var monitor) is not { } edges) return;
        int x = Marshal.ReadInt32(lParam, 16), y = Marshal.ReadInt32(lParam, 20), cx = Marshal.ReadInt32(lParam, 24), cy = Marshal.ReadInt32(lParam, 28);
        int right = x + cx, bottom = y + cy;
        if (edges[0] && x < monitor.Left + 1) x = monitor.Left + 1;
        if (edges[1] && y < monitor.Top + 1) y = monitor.Top + 1;
        if (edges[2] && right > monitor.Right - 1) right = monitor.Right - 1;
        if (edges[3] && bottom > monitor.Bottom - 1) bottom = monitor.Bottom - 1;
        Marshal.WriteInt32(lParam, 16, x);
        Marshal.WriteInt32(lParam, 20, y);
        Marshal.WriteInt32(lParam, 24, right - x);
        Marshal.WriteInt32(lParam, 28, bottom - y);
    }

    /// <summary>
    /// On those edges, the content reaches the window's own edge (Avalonia would leave a resize border's width there,
    /// which a maximized window doesn't have), so the only thing not covered is the 1 px the taskbar slides up from.
    /// </summary>
    private static void ReachShortenedEdges(IntPtr hWnd, IntPtr lParam, Rect window)
    {
        if (AutoHideEdges(hWnd, out var monitor) is not { } edges) return;
        var client = Marshal.PtrToStructure<Rect>(lParam);
        if (edges[0]) client.Left = Math.Max(window.Left, monitor.Left + 1);
        if (edges[1]) client.Top = Math.Max(window.Top, monitor.Top + 1);
        if (edges[2]) client.Right = Math.Min(window.Right, monitor.Right - 1);
        if (edges[3]) client.Bottom = Math.Min(window.Bottom, monitor.Bottom - 1);
        Marshal.StructureToPtr(client, lParam, false);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData { public int Size; public IntPtr Window; public uint CallbackMessage; public uint Edge; public Rect Rect; public IntPtr Param; }

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id, UIntPtr data);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);

    [DllImport("shell32.dll")]
    private static extern IntPtr SHAppBarMessage(uint message, ref AppBarData data);
}
