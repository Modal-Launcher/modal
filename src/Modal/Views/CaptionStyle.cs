using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace Modal.Views;

/// <summary>
/// Keeps a window with Modal's own title bar a normal window in Windows' eyes when it's maximized.
/// </summary>
/// <remarks>
/// Avalonia draws only a border (<c>WindowDecorations.BorderOnly</c>), and for that it leaves out the window's caption
/// style. Maximized, a window without a caption that covers the whole monitor is what Windows takes for a full-screen
/// app (a game, a video): with the taskbar set to hide itself, it then never slides back up, so a maximized Modal looked
/// and behaved like full screen. Normal maximized windows keep their caption, so this gives Modal's back, every time
/// Avalonia sets the window's style. Nothing is drawn for it: Modal's own title bar still covers the whole top.
/// </remarks>
internal static class CaptionStyle
{
    private const int GwlStyle = -16;
    private const int WsCaption = 0x00C00000;
    private const uint WmStyleChanging = 0x007C;
    private const uint SwpFrameChanged = 0x0020, SwpNoSize = 0x0001, SwpNoMove = 0x0002, SwpNoZOrder = 0x0004, SwpNoActivate = 0x0010;

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);

    /// <summary>Held for as long as the windows live, so the collector never takes the callback Windows calls.</summary>
    private static readonly SubclassProc Proc = OnMessage;

    /// <summary>Gives the window its caption style now, and keeps it whenever Avalonia changes the style again.</summary>
    public static void Keep(Window window)
    {
        if (!OperatingSystem.IsWindows() || window.TryGetPlatformHandle()?.Handle is not { } hwnd || hwnd == IntPtr.Zero) return;
        try
        {
            if (!SetWindowSubclass(hwnd, Proc, UIntPtr.Zero, UIntPtr.Zero)) return;
            var style = GetWindowLong(hwnd, GwlStyle);
            if ((style & WsCaption) == WsCaption) return;
            SetWindowLong(hwnd, GwlStyle, style | WsCaption);
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SwpFrameChanged | SwpNoSize | SwpNoMove | SwpNoZOrder | SwpNoActivate);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Not a Windows that has these: the window just keeps Avalonia's style
        }
    }

    private static IntPtr OnMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
    {
        // STYLESTRUCT { DWORD styleOld; DWORD styleNew; }: the style being set keeps its caption
        if (msg == WmStyleChanging && (int)(long)wParam == GwlStyle)
            Marshal.WriteInt32(lParam, 4, Marshal.ReadInt32(lParam, 4) | WsCaption);
        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id, UIntPtr data);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hWnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hWnd, int index, int value);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
