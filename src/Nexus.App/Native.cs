using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Nexus.App;

static class Native
{
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);

    public const uint MOD_ALT = 1, MOD_CONTROL = 2;
    public const int WM_HOTKEY = 0x0312;

    public static (string App, string Title)? Foreground()
    {
        var h = GetForegroundWindow();
        if (h == IntPtr.Zero) return null;
        var sb = new StringBuilder(512);
        GetWindowText(h, sb, sb.Capacity);
        GetWindowThreadProcessId(h, out uint pid);
        try { return (Process.GetProcessById((int)pid).ProcessName, sb.ToString()); }
        catch { return null; }
    }
}
