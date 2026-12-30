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
    private readonly Host host;
    private readonly BeamExchange exchange;
    private readonly bool direct;
    private static readonly string LaunchFile = Path.Combine(Path.GetDirectoryName(ManualVideo)!,"direct-app.json");
    private static readonly string ManualPackets = Path.Combine(Path.GetDirectoryName(ManualVideo)!,"Direct","manual-packets");
    private DirectAppSettings app = new();
    private ProcessStartInfo? restart;
    private bool live, launching;
    private Task? directTask;
    private readonly System.Windows.Threading.DispatcherTimer heartbeat = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly SteamScene scene = new();
    private readonly InputServer input;
    private Task? inputTask;
    private readonly System.Windows.Threading.DispatcherTimer sceneTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    [STAThread]
    public static void Main(string[] args)
    {
        using var instance = new Mutex(true,@"Local\ALVRBeam.Streamer",out bool owner);
        bool direct = args.Contains("--direct");
        if (!owner || IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(p => p.Port == Discovery.Port))
        {
            MessageBox.Show("Close the other Streamer before switching modes.","ALVR Beam");
            return;
        }
        if (direct && DirectBlocked())
        {
            MessageBox.Show("Exit SteamVR and any other ALVR server before starting Direct.","ALVR Beam");
            return;
        }
        var application = new Application();
        var window = new StreamerWindow(direct);
        application.Run(window);
        instance.ReleaseMutex();
        instance.Dispose();
        if (window.restart != null)
        {
            try { Process.Start(window.restart)?.Dispose(); }
            catch (Win32Exception ex) { MessageBox.Show(ex.Message,"ALVR Beam"); }
        }
    }

    private static bool DirectBlocked() => Process.GetProcessesByName("vrserver").Length != 0 ||
        IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(p => p.Port is 8082 or 18082);

    private void SwitchMode(object sender, RoutedEventArgs e)
    {
        if (!direct && DirectBlocked())
        {
            Notice.Text = "Exit SteamVR and the ALVR server before switching to Direct.";
            return;
        }
        var folder = AppContext.BaseDirectory;
        string required = direct ? Path.Combine("ALVR","ALVR Dashboard.exe") : "beam_server_core.dll";
        if (!File.Exists(Path.Combine(folder,required)))
        {
            string sibling = Path.GetFullPath(Path.Combine(folder,"..",direct ? "Windows" : "Direct"));
            if (File.Exists(Path.Combine(sibling,required)) && File.Exists(Path.Combine(sibling,"AVTL.Streamer.exe")))
                folder = sibling;
            else if (!direct)
            {
                Notice.Text = "Build Direct beside the Windows build before switching.";
                return;
            }
        }
        if (live && MessageBox.Show(this,"Switching modes disconnects the active stream. Continue?",
            "ALVR Beam",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes) return;
        restart = new ProcessStartInfo(Path.Combine(folder,"AVTL.Streamer.exe"),direct ? "" : "--direct") {
            WorkingDirectory = folder, UseShellExecute = false
        };
        SwitchButton.IsEnabled = false;
        Close();
    }

    public StreamerWindow(bool direct)
    {
        InitializeComponent();
        this.direct = direct;
        exchange = new BeamExchange(direct);
        host = new Host(direct || !File.Exists(ManualVideo),direct);
        if (direct)
        {
            SteamButton.Visibility = Visibility.Collapsed;
            Compatibility.Visibility = Visibility.Collapsed;
            SwitchButton.Content = "Switch to SteamVR";
            DirectApp.Visibility = Visibility.Visible;
            PacketOptions.Visibility = Visibility.Visible;
            host.Packets.Automatic = !File.Exists(ManualPackets);
            AutoPackets.IsChecked = host.Packets.Automatic;
            try { app = DirectAppSettings.Load(LaunchFile); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            { Notice.Text = "Cannot read Direct app preference. Choose the app again."; }
            ShowApp();
            Heading.Text = "Starting Direct";
        }
        heartbeat.Tick += (_,_) =>
        {
            PublishStatus();
            if (!direct || !host.BeamLive || !app.Enabled || launching) return;
            long waiting = exchange.Fallback.Claim(Environment.TickCount64);
            if (waiting != 0) StartDirectApp(waiting);
        };
        heartbeat.Start();
        Compatibility.IsChecked = host.AutomaticCompatibility;
        host.VideoStatus += message => VideoInfo.Text = message;
        var windows = new WindowsInput(message => Dispatcher.InvokeAsync(() => Notice.Text = message));
        input = new InputServer(host.IsStreaming, PcIdentity.Load, PcIdentity.PairingFile, windows.Send);
        input.Wearing += exchange.SetWearing;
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
        NetworkChange.NetworkAddressChanged += AddressChanged;
        Closing += async (_, args) =>
        {
            if (stop.IsCancellationRequested) return;
            args.Cancel = true;
            NetworkChange.NetworkAddressChanged -= AddressChanged;
            heartbeat.Stop();
            StopSession();
            stop.Cancel();
            host.Dispose();
            if (inputTask != null) await inputTask;
            if (directTask != null) await directTask;
            exchange.Dispose();
            await Dispatcher.InvokeAsync(Close);
        };
    }

    private void AddressChanged(object? sender, EventArgs args) => Dispatcher.InvokeAsync(ShowHost);

    private void ShowHost()
    {
        Details.Text = $"Host: {Environment.MachineName}";
        if (host.ServerId != null) Details.Text += $"    /    Server ID: {host.ServerId[..8]}";
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
            {
                var ips = adapter.GetIPProperties().UnicastAddresses
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Select(a => a.Address.ToString()).ToArray();
                if (ips.Length != 0) Details.Text += $"\n{adapter.Name}: {string.Join(", ", ips)}";
            }
        }
        catch (NetworkInformationException) { Details.Text += "\nNetwork addresses unavailable"; }
    }

    private async void Start(object sender, RoutedEventArgs args)
    {
        try
        {
            using var certificate = PcIdentity.Load();
            host.ServerId = Host.Identity(certificate.RawData);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            Notice.Text = "Cannot load the PC identity. Input pairing is unavailable.";
        }
        ShowHost();
        var discovery = Discover();
        if (direct)
        {
            var configured = Environment.GetEnvironmentVariable("ALVR_BEAM_FFMPEG");
            var binary = DirectEncoder.FindFFmpeg(AppContext.BaseDirectory, configured, Environment.GetEnvironmentVariable("PATH"));
            bool missingCore = !File.Exists(Path.Combine(AppContext.BaseDirectory,"beam_server_core.dll"));
            if (missingCore || (binary == null && (!string.IsNullOrWhiteSpace(configured) ||
                !DirectGpu.Available().Any(gpu => gpu.Codec == "NVENC"))))
            {
                host.DirectUnavailable();
                Service.Text = "Direct  /  Offline";
                Heading.Text = "Direct is unavailable";
                Detail.Text = missingCore ? "beam_server_core.dll is missing. Extract the complete Windows ZIP and restart."
                    : "Check ALVR_BEAM_FFMPEG or put ffmpeg.exe beside the Streamer, then restart.";
                try { await discovery; }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                return;
            }
            string encoder = Environment.GetEnvironmentVariable("ALVR_BEAM_ENCODER") ?? "auto";
            if (binary == null) Notice.Text = "FFmpeg not found. Only native NVIDIA NVENC is available.";
            directTask = RunDirect(binary,encoder);
        }
        else if (DashboardCount() > 1) Notice.Text = "Multiple ALVR Dashboards are running. Keep only one open before connecting.";
        inputTask = ServeInput();
        try { await Task.WhenAll(discovery, Watch(), inputTask); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private void PublishStatus()
    {
        exchange.Publish(host.BeamLive);
        string state = host.BeamLive ? exchange.WearingText : "Idle";
        Transport.Text = (direct ? "Direct" : "SteamVR") + "  /  " + state;
        if (host.StreamRoute is string route) Transport.Text += "  /  " + route;
        if (direct) PacketInfo.Text = host.Packets.Status;
    }

    private void ChangePacketSizing(object sender, RoutedEventArgs e)
    {
        bool automatic = AutoPackets.IsChecked == true;
        try
        {
            if (automatic) File.Delete(ManualPackets);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ManualPackets)!);
                File.WriteAllText(ManualPackets, "");
            }
            host.Packets.Automatic = automatic;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AutoPackets.IsChecked = host.Packets.Automatic;
            Notice.Text = "Could not save packet sizing preference: " + ex.Message;
        }
    }

    private async Task RunDirect(string? binary,string encoder)
    {
        try
        {
            await Task.Run(() => {
                var directory = Path.Combine(Path.GetDirectoryName(ManualVideo)!,"Direct");
                DirectServer.Initialize(directory);
                try
                {
                    var server = new DirectServer(exchange,binary,encoder,
                        text => Dispatcher.InvokeAsync(() => Notice.Text = text),
                        (w,h) => Dispatcher.Invoke(() => DirectWaiting.Render(w,h)),
                        () => host.DirectAdapter, () => host.DirectPacing, Path.Combine(directory,"encoder.json"));
                    server.Run(stop.Token, host);
                }
                finally { DirectServer.Shutdown(); }
            });
        }
        catch (Exception e) when (e is IOException or InvalidDataException or Win32Exception or ArgumentException
            or InvalidOperationException or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            if (!stop.IsCancellationRequested) Notice.Text = "Direct stopped: " + e.Message;
        }
    }

    private void ShowApp()
    {
        AppName.Text = Path.GetFileName(app.Executable) ?? "No app selected";
        AppName.ToolTip = app.Executable;
        AutoLaunch.IsChecked = app.Enabled;
        AutoLaunch.IsEnabled = StartApp.IsEnabled = app.Executable != null;
    }

    private void SaveApp(DirectAppSettings settings)
    {
        try
        {
            settings.Save(LaunchFile);
            app = settings;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        { Notice.Text = ex.Message; }
        ShowApp();
    }

    private void ChooseApp(object sender,RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog {
            Title = "Choose a Direct app", Filter = "Applications and batch files (*.exe;*.bat)|*.exe;*.bat"
        };
        if (picker.ShowDialog(this) == true) SaveApp(new DirectAppSettings(picker.FileName));
    }

    private void ChangeLaunch(object sender,RoutedEventArgs e) =>
        SaveApp(app with { Enabled = AutoLaunch.IsChecked == true });

    private void LaunchApp(object sender,RoutedEventArgs e)
    {
        exchange.Fallback.ManualStart();
        StartDirectApp(0);
    }

    private async void StartDirectApp(long waiting)
    {
        if (launching || stop.IsCancellationRequested) return;
        var selected = app;
        bool Needed() => !stop.IsCancellationRequested && ReferenceEquals(selected,Volatile.Read(ref app)) &&
            (waiting == 0 || host.BeamLive && exchange.Fallback.StillWaiting(waiting));
        launching = true;
        DirectApp.IsEnabled = false;
        try
        {
            bool started = await Task.Run(() => selected.Start(Needed));
            if (Needed()) Notice.Text = started ? "Starting Direct app…" : "Direct app is already running.";
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or InvalidOperationException or
            UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (Needed()) Notice.Text = "Could not start Direct app: " + ex.Message;
        }
        finally
        {
            launching = false;
            DirectApp.IsEnabled = true;
        }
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
        if (MessageBox.Show(this, "Remove keyboard and mouse access for all paired Beams on this PC?",
            "Unpair all input", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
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
                Detail.Text = direct ? "Waiting for the local Direct server." : ex is HttpRequestException
                    ? "Open ALVR, start SteamVR, then check the ALVR driver. Retrying automatically."
                    : ex.Message;
            }
            Service.Text = "ALVR 20.14.1  /  Offline";
            StopSession();
            Heading.Text = direct ? "Waiting for Direct" : "Waiting for SteamVR";
            Devices.Children.Clear();
            Statistics.Text = "";
            await Task.Delay(2000, stop.Token);
        }
    }

    private void Refresh(Client[] clients)
    {
        bool connected = host.BeamLive;
        live = clients.Any(c => c.Trusted && c.State == "Streaming");
        PublishStatus();
        if (connected)
        {
            if (!direct) sceneTimer.Start();
        }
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
        if (direct)
        {
            string dashboard = Path.Combine(AppContext.BaseDirectory,"Beam Dashboard.exe");
            if (!File.Exists(dashboard)) Notice.Text = "Build the ALVR Direct Dashboard first.";
            else if (Process.GetProcessesByName("Beam Dashboard").Length != 0)
                Notice.Text = "The ALVR Direct Dashboard is already open.";
            else
            {
                var info = new ProcessStartInfo(dashboard) { UseShellExecute = false };
                info.Environment["ALVR_BEAM_HOST_DETAILS"] = Details.Text;
                foreach (var gpu in DirectGpu.Available())
                    info.ArgumentList.Add($"{gpu.Setting}:{gpu.Name} (GPU {gpu.Index})");
                try { Process.Start(info)?.Dispose(); }
                catch (Win32Exception ex) { Notice.Text = ex.Message; }
            }
            return;
        }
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
