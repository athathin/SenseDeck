using System.Runtime.InteropServices;

namespace SenseDeck;

/// <summary>The Windows calls for window looks (dark title bar, rounded corners), the click-through overlay and tray icons.</summary>
internal static class Native
{
    private const int DarkMode = 20, CornerPreference = 33, BorderColor = 34;

    /// <summary>Windows' dark title bar for a window.</summary>
    public static void DarkTitleBar(IntPtr window) => Set(window, DarkMode, DeckUpdates.Theme.TitleBarDark);

    /// <summary>Small rounded corners (Windows 11) and a border color (0x00BBGGRR).</summary>
    public static void RoundSmall(IntPtr window, int border)
    {
        Set(window, CornerPreference, 3);   // DWMWCP_ROUNDSMALL
        Set(window, BorderColor, border);
    }

    private static void Set(IntPtr window, int attribute, int value)
    {
        try { DwmSetWindowAttribute(window, attribute, ref value, sizeof(int)); }
        catch { }
    }

    private const int ExStyle = -20;
    private const long Transparent = 0x20, ToolWindow = 0x80, NoActivate = 0x08000000, Layered = 0x80000;

    /// <summary>Mouse clicks go through the window to what's under it; never activated, not in Alt+Tab.</summary>
    public static void ClickThrough(IntPtr window)
    {
        var style = GetWindowLongPtrW(window, ExStyle).ToInt64();
        SetWindowLongPtrW(window, ExStyle, new IntPtr(style | Transparent | ToolWindow | NoActivate | Layered));
    }

    /// <summary>Puts a topmost window back on top (a game or another topmost window may have covered it).</summary>
    public static void BringToTop(IntPtr window) =>
        SetWindowPos(window, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);   // HWND_TOPMOST, NOSIZE | NOMOVE | NOACTIVATE

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowLongPtrW(IntPtr window, int index);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWindowLongPtrW(IntPtr window, int index, IntPtr value);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    public static extern bool DestroyIcon(IntPtr icon);
}
