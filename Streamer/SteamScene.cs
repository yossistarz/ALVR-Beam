using System.Diagnostics;
using Valve.VR;

namespace Avtl;

internal sealed class SteamScene : IDisposable
{
    private bool initialized;
    private uint lastPid;
    private bool game;
    private float? previousWidth;
    private const string Laser = "laserRayWidthScale";

    static float ReadWidth()
    {
        var error = EVRSettingsError.None;
        float width = OpenVR.Settings.GetFloat("dashboard", Laser, ref error);
        if (error != EVRSettingsError.None) throw new InvalidOperationException("Read SteamVR laser: " + error);
        return width;
    }

    static void SetWidth(float width)
    {
        var error = EVRSettingsError.None;
        OpenVR.Settings.SetFloat("dashboard", Laser, width, ref error);
        if (error != EVRSettingsError.None || ReadWidth() != width)
            throw new InvalidOperationException("SteamVR did not apply dashboard laser width: " + error);
    }

    public bool InGame()
    {
        if (!initialized)
        {
            var error = EVRInitError.None;
            initialized = OpenVR.Init(ref error, EVRApplicationType.VRApplication_Background) != null;
            if (!initialized) throw new InvalidOperationException("SteamVR scene detection: " + error);
            var width = ReadWidth();
            if (width > 0)
            {
                previousWidth = width;
                SetWidth(0);
            }
        }
        if (OpenVR.Overlay.IsDashboardVisible()) return false;
        uint pid = OpenVR.Applications.GetCurrentSceneProcessId();
        if (pid == 0) return false;
        if (pid != lastPid)
        {
            try
            {
                using var process = Process.GetProcessById((int)pid);
                game = !process.ProcessName.Equals("steamtours", StringComparison.OrdinalIgnoreCase);
                lastPid = pid;
            }
            catch (ArgumentException) { return false; } // Scene exited between queries.
        }
        return game;
    }

    public void Dispose()
    {
        if (!initialized) return;
        try
        {
            // Don't overwrite a change made by the user while streaming.
            if (previousWidth is float width && ReadWidth() == 0) SetWidth(width);
        }
        finally
        {
            previousWidth = null;
            OpenVR.Shutdown();
            initialized = false;
            lastPid = 0;
        }
    }
}
