using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Avtl;

public partial class StreamerWindow : Window
{
    private readonly CancellationTokenSource stop = new();
    private static readonly string ManualVideo = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AVTL","manual-video");
    private readonly Host host = new(!File.Exists(ManualVideo));
    private readonly SteamScene scene = new();
    private readonly InputServer input;
    private Task? inputTask;
    private readonly System.Windows.Threading.DispatcherTimer sceneTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    [STAThread]
    public static void Main() => new Application().Run(new StreamerWindow());

    public StreamerWindow()
    {
        InitializeComponent();
        Compatibility.IsChecked = host.AutomaticCompatibility;
        host.VideoStatus += message => VideoInfo.Text = message;
        input = new InputServer(host.IsStreaming, PcIdentity.Load, PcIdentity.PairingFile, WindowsInput.Send);
        input.Status += (message, pending) => Dispatcher.InvokeAsync(() => InputStatus(message, pending));
        input.MouseStats += text => Dispatcher.InvokeAsync(() =>
        {
            MouseStats.Text = text;
            MouseStats.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        });
        InputStatus(input.Paired ? "PC input paired · idle" : "Pair keyboard and mouse from the Beam while streaming", false);
        sceneTimer.Tick += (_, _) => PollScene();
        host.Clients += Refresh;
        host.Metrics += input.SetTiming;
        host.Metrics += m => Statistics.Text = $"{m.Fps} fps     /     {m.Latency:F1} ms total latency     /     {m.Mbps:F1} Mbps";
        Loaded += Start;
        Closing += async (_, args) =>
        {
            if (stop.IsCancellationRequested) return;
            args.Cancel = true;
            StopSession();
            stop.Cancel();
            host.Dispose();
            if (inputTask != null) await inputTask;
            await Dispatcher.InvokeAsync(Close);
        };
    }

    private async void Start(object sender, RoutedEventArgs args)
    {
        if (DashboardCount() > 1) Notice.Text = "Multiple ALVR Dashboards are running. Keep only one open before connecting.";
        var ips = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Select(a => a.Address);
        Details.Text = $"{Environment.MachineName}     /     {string.Join("     ", ips)}";
        inputTask = ServeInput();
        try { await Task.WhenAll(Discover(), Watch(), inputTask); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private async void ChangeCompatibility(object sender, RoutedEventArgs e)
    {
        bool enabled = Compatibility.IsChecked == true;
        Compatibility.IsEnabled = false;
        try
        {
            if (enabled) File.Delete(ManualVideo);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ManualVideo)!);
                File.WriteAllText(ManualVideo,"");
            }
            await host.SetAutomaticCompatibility(enabled,stop.Token);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or TaskCanceledException)
        {
            Compatibility.IsChecked = host.AutomaticCompatibility;
            VideoInfo.Text = "Cannot confirm video settings: " + ex.Message;
        }
        finally { Compatibility.IsEnabled = true; }
    }

    private async Task ServeInput()
    {
        try { await Task.Run(() => input.Listen(stop.Token)); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (SocketException e) { InputStatus("PC input unavailable: " + e.Message, false); }
    }

    private void InputStatus(string text, bool pending)
    {
        InputInfo.Text = text;
        bool accepted = pending && text.Contains("PC confirmed.");
        ApprovePairing.IsEnabled = !accepted;
        ApprovePairing.Content = accepted ? "PC confirmed" : "Codes match · Allow";
        DeclinePairing.Content = accepted ? "Cancel" : "Decline";
        Confirm.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
        Forget.Visibility = input.Paired ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AllowInput(object sender, RoutedEventArgs e)
    {
        if (!input.Decide(true)) return;
        ApprovePairing.IsEnabled = false;
        ApprovePairing.Content = "PC confirmed";
        DeclinePairing.Content = "Cancel";
    }
    private void RejectInput(object sender, RoutedEventArgs e)
    {
        if (!input.Decide(false)) input.Disconnect();
    }
    private void ForgetInput(object sender, RoutedEventArgs e)
    {
        try { input.Forget(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Notice.Text = ex.Message; }
    }

    private void PollScene()
    {
        try { host.GameActive = scene.InGame(); }
        catch (Exception e) when (e is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            host.GameActive = false;
            sceneTimer.Stop();
            Notice.Text = "Auto-hide unavailable: " + e.Message;
        }
    }

    private void StopSession()
    {
        sceneTimer.Stop();
        try { scene.Dispose(); }
        catch (InvalidOperationException ex) { Notice.Text = "Could not restore SteamVR laser: " + ex.Message; }
        host.GameActive = false;
        input.Disconnect();
    }

    private async Task Discover()
    {
        try { await host.Advertise(stop.Token); }
        catch (SocketException e) { Notice.Text = "Discovery unavailable. Use manual IP on Beam Pro. " + e.Message; }
    }

    private async Task Watch()
    {
        while (!stop.IsCancellationRequested)
        {
            try { await host.Watch(stop.Token); }
            catch (Exception ex) when (ex is HttpRequestException or WebSocketException or InvalidOperationException
                or JsonException or KeyNotFoundException or InvalidDataException or TaskCanceledException)
            {
                Detail.Text = ex is HttpRequestException
                    ? "Open ALVR, start SteamVR, then check the ALVR driver. Retrying automatically."
                    : ex.Message;
            }
            Service.Text = "ALVR 20.14.1  /  Offline";
            StopSession();
            Heading.Text = "Waiting for SteamVR";
            Devices.Children.Clear();
            Statistics.Text = "";
            await Task.Delay(2000, stop.Token);
        }
    }

    private void Refresh(Client[] clients)
    {
        bool live = clients.Any(c => c.Trusted && c.State == "Streaming");
        if (clients.Any(c => c.Trusted && c.State == "Streaming" && c.Name is "ALVR Beam" or "AVTL Beam Pro")) sceneTimer.Start();
        else StopSession();
        bool waiting = clients.Any(c => !c.Trusted);
        Service.Text = "ALVR 20.14.1  /  Online";
        Heading.Text = live ? "Streaming" : waiting ? "Review client requests" : "Ready to connect";
        Detail.Text = waiting ? "Match the client ID on your Beam Pro before granting access. Use a trusted LAN only."
            : live ? "Use your Beam Pro to recenter, mute audio or disconnect." : "Open ALVR Beam on your Beam Pro and select this PC.";
        if (!live) Statistics.Text = "";
        Devices.Children.Clear();
        foreach (var client in clients.OrderBy(c => c.Trusted))
        {
            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
            void ActionButton(string text, Func<Task> onClick, bool primary = false)
            {
                var button = new Button { Content = text, Margin = new Thickness(8,0,0,0) };
                if (primary) button.Background = new SolidColorBrush(Color.FromRgb(234, 75, 29));
                button.Click += async (_, _) =>
                {
                    row.IsEnabled = false;
                    try { await onClick(); }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or SocketException)
                    {
                        Notice.Text = ex.Message;
                        row.IsEnabled = true;
                    }
                };
                DockPanel.SetDock(button, Dock.Right);
                row.Children.Add(button);
            }
            if (client.Trusted) ActionButton("Forget & disconnect", () => host.UpdateClient(client, false, stop.Token));
            else
            {
                ActionButton("Decline", () => host.Decline(client, stop.Token));
                ActionButton("Trust & connect", () => host.UpdateClient(client, true, stop.Token), true);
            }
            row.Children.Add(new TextBlock { Text = $"{client.Id}   {client.Address}\n{(client.Trusted ? client.State : "Not trusted")}",
                FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
            Devices.Children.Add(row);
        }
    }

    private static int DashboardCount()
    {
        var dashboards = Process.GetProcessesByName("ALVR Dashboard");
        foreach (var dashboard in dashboards) dashboard.Dispose();
        return dashboards.Length;
    }

    private void Steam(object sender, RoutedEventArgs e) => Launch("steam://rungameid/250820");
    private void Dashboard(object sender, RoutedEventArgs e)
    {
        if (DashboardCount() != 0)
        {
            Notice.Text = "ALVR Dashboard is already running. Use the open window instead of launching another copy.";
            return;
        }
        var file = Path.Combine(AppContext.BaseDirectory, "ALVR", "ALVR Dashboard.exe");
        var paths = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "openvr","openvrpaths.vrpath");
        try
        {
            if (File.Exists(paths))
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(paths));
                if (doc.RootElement.TryGetProperty("external_drivers",out var drivers) &&
                    drivers.ValueKind == JsonValueKind.Array)
                {
                    foreach (var driver in drivers.EnumerateArray())
                    {
                        string? dir = driver.GetString();
                        if (string.IsNullOrEmpty(dir) || !Path.IsPathFullyQualified(dir)) continue;
                        if (Path.GetFullPath(Path.Combine(dir,"ALVR Dashboard.exe")).Equals(file,StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (File.Exists(Path.Combine(dir,"bin","win64","driver_alvr_server.dll")))
                        {
                            Notice.Text = $"Another ALVR installation is registered. Open its Dashboard in {dir} to keep that profile.";
                            return;
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
        {
            Notice.Text = "Cannot verify the registered ALVR installation: " + ex.Message;
            return;
        }
        if (File.Exists(file)) Launch(file);
        else Notice.Text = "Place the extracted ALVR 20.14.1 Windows streamer in the ALVR folder beside this application.";
    }

    private void Launch(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Win32Exception ex) { Notice.Text = ex.Message; }
    }
}
