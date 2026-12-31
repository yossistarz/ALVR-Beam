using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Avtl;

internal static class DashboardWindow
{
    internal enum Result { NotRunning, Focused, Unavailable }
    private const int Restore = 9;
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetLastActivePopup(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    private delegate bool EnumWindow(nint window,nint state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindow callback,nint state);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window,out uint pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    private static extern int GetWindowText(nint window,StringBuilder text,int length);

    // Winit also owns a visible, untitled event window. Process.MainWindowHandle
    // can return that helper instead of the dashboard after minimization.
    private static nint FindWindow(int pid)
    {
        var text = new StringBuilder(160);
        nint result = 0;
        EnumWindows((window,_) => {
            GetWindowThreadProcessId(window,out uint owner);
            if (owner!=pid || GetWindowText(window,text,text.Capacity)==0) return true;
            if (!text.ToString().StartsWith("ALVR Dashboard",StringComparison.OrdinalIgnoreCase)) return true;
            result = window;
            return false;
        },0);
        return result;
    }

    private static bool SameInstallation(Process app,string path)
    {
        try { return string.Equals(app.MainModule?.FileName,path,StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { return false; }
    }

    internal static async Task<Result> FocusExisting(string path,CancellationToken stop)
    {
        using var owner = Process.GetCurrentProcess();
        var candidates = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path));
        try
        {
            // A second click can arrive before the new dashboard creates its top-level window.
            for (int i=0;i<30;i++)
            {
                stop.ThrowIfCancellationRequested();
                bool running = false;
                foreach (var app in candidates.OrderByDescending(p=>SameInstallation(p,path)))
                {
                    try
                    {
                        app.Refresh();
                        if (app.HasExited || app.SessionId != owner.SessionId) continue;
                        running = true;
                        nint window = FindWindow(app.Id);
                        if (window == 0) continue;
                        if (IsIconic(window) || !IsWindowVisible(window))
                        {
                            ShowWindowAsync(window,Restore);
                            await Task.Delay(80,stop);
                            if (app.HasExited) continue;
                        }
                        nint popup = GetLastActivePopup(window);
                        if (popup == 0 || !IsWindowVisible(popup)) popup = window;
                        if (GetForegroundWindow()!=popup) SetForegroundWindow(popup);
                        if (GetForegroundWindow()==popup && !IsIconic(window)) return Result.Focused;
                    }
                    catch (InvalidOperationException) when (app.HasExited) { }
                }
                if (!running) return Result.NotRunning;
                await Task.Delay(100,stop);
            }
            return Result.Unavailable;
        }
        finally { foreach (var app in candidates) app.Dispose(); }
    }
}
