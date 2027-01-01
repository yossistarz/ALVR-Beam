using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Avtl;

public partial class StreamerWindow : Window
{
    private static readonly bool Arm64 = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
    private readonly CancellationTokenSource stop = new();
    private static readonly string ManualVideo = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AVTL","manual-video");
    private readonly Host host;
    private BeamExchange exchange;
    private bool direct => backend == PcMenuState.Direct;
    private int backend;
    private readonly int initial;
    private bool changing, occupied, loadingStartup;
    private CancellationTokenSource? backendStop;
    private Task? watchTask;
    private static readonly string StartupFile = Path.Combine(Path.GetDirectoryName(ManualVideo)!,"startup-mode");
    private static readonly string LaunchFile = Path.Combine(Path.GetDirectoryName(ManualVideo)!,"direct-app.json");
    private static readonly string ManualPackets = Path.Combine(Path.GetDirectoryName(ManualVideo)!,"Direct","manual-packets");
    private DirectAppSettings app = new();
    private ProcessStartInfo? restart;
    private bool live, launching;
    private Task? directTask;
    private readonly System.Windows.Threading.DispatcherTimer heartbeat = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly SteamScene scene = new();
    private readonly InputServer input;
    private DirectLink? link;
    private Tailnet.Snapshot? sharedTailnet;
    private bool shareTailnet;
    private ulong linkRequest;
    private static readonly JsonSerializerOptions LinkJson = new() { IncludeFields = true };
    private Task? inputTask;
    private readonly System.Windows.Threading.DispatcherTimer sceneTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };

    // A native startup crash can bypass managed exception handling. Keep only
    // the last fixed stage, never device, network or pairing data.
    private static void StartupStage(string stage)
    {
        if (!Arm64) return;
        try
        {
            Directory.CreateDirectory(PanelFolder);
            File.WriteAllText(Path.Combine(PanelFolder,"startup-arm64.txt"),stage);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    [STAThread]
    public static void Main(string[] args)
    {
        try
        {
            if (Arm64 || args.Contains("--basic-ui"))
                RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            RunStreamer(args);
        }
        catch (Exception ex)
        {
            // Do not expose exception messages containing input, pairing data or user paths.
            MessageBox.Show($"Streamer stopped ({RuntimeInformation.ProcessArchitecture}): " +
                $"{ex.GetType().Name} 0x{ex.HResult:X8}.\nTry AVTL.Streamer.exe --basic-ui --auto.",
                "ALVR Beam", MessageBoxButton.OK, MessageBoxImage.Error);
            Environment.ExitCode = 1;
        }
    }

    private static void RunStreamer(string[] args)
    {
        using var instance = new Mutex(true,@"Local\ALVRBeam.Streamer",out bool owner);
        if (!owner || IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(p => p.Port == Discovery.Port))
        {
            MessageBox.Show("Close the other Streamer before switching modes.","ALVR Beam");
            return;
        }
        StartupStage("Opening window");
        var application = new Application();
        var window = new StreamerWindow(args);
        application.Run(window);
        instance.ReleaseMutex();
        instance.Dispose();
        if (window.restart != null)
        {
            try { Process.Start(window.restart)?.Dispose(); }
            catch (Win32Exception ex) { MessageBox.Show(ex.Message,"ALVR Beam"); }
        }
    }

    private static bool SteamRunning()
    {
        var servers = Process.GetProcessesByName("vrserver");
        foreach (var process in servers) process.Dispose();
        return servers.Length != 0;
    }

    private static bool DirectBlocked() => SteamRunning() ||
        IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(p => p.Port is 8082 or 18082);

    private async void SwitchMode(object sender, RoutedEventArgs e)
    {
        if (Arm64 && direct) return;
        if (!direct && DirectBlocked())
        {
            Notice.Text = "Exit SteamVR and the ALVR server before switching to Direct.";
            return;
        }
        var folder = AppContext.BaseDirectory;
        string required = direct ? Path.Combine("ALVR","ALVR Dashboard.exe") : "beam_server_core.dll";
        bool separate = !File.Exists(Path.Combine(folder,required));
        if (separate)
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
        int target = direct ? PcMenuState.Steam : PcMenuState.Direct;
        if (separate && folder != AppContext.BaseDirectory)
        {
            StartupMode.SelectedIndex = target;
            restart = new ProcessStartInfo(Path.Combine(folder,"AVTL.Streamer.exe"),direct ? "--steamvr" : "--direct") {
                WorkingDirectory = folder, UseShellExecute = false
            };
            SwitchButton.IsEnabled = false;
            Close();
            return;
        }
        if (await Activate(target, false)) StartupMode.SelectedIndex = target;
    }

    public StreamerWindow(string[] args)
    {
        InitializeComponent();
        int saved = 0;
        try
        {
            if (File.Exists(StartupFile)) saved = File.ReadAllText(StartupFile).Trim() switch
                { "direct" => PcMenuState.Direct, "steamvr" => PcMenuState.Steam, _ => 0 };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { Notice.Text = "Cannot read the startup preference."; }
        if (Arm64)
        {
            StartupMode.Items.RemoveAt(PcMenuState.Steam);
            if (saved == PcMenuState.Steam) saved = 0;
        }
        initial = args.Contains("--direct") ? PcMenuState.Direct : !Arm64 && args.Contains("--steamvr") ? PcMenuState.Steam :
            args.Contains("--auto") ? 0 : saved;
        loadingStartup = true;
        StartupMode.SelectedIndex = saved;
        loadingStartup = false;
        exchange = new BeamExchange(false);
        host = new Host(!File.Exists(ManualVideo));
        host.Packets.Automatic = !File.Exists(ManualPackets);
        AutoPackets.IsChecked = host.Packets.Automatic;
        try { app = DirectAppSettings.Load(LaunchFile); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        { Notice.Text = "Cannot read Direct app preference. Choose the app again."; }
        ShowApp();
        heartbeat.Tick += (_,_) =>
        {
            PollLink();
            PublishStatus();
            UpdatePanel();
            if (!direct || !host.BeamLive || !app.Enabled || launching) return;
            long waiting = exchange.Fallback.Claim(Environment.TickCount64);
            if (waiting != 0) StartDirectApp(waiting);
        };
        heartbeat.Start();
        Compatibility.IsChecked = host.AutomaticCompatibility;
        host.VideoStatus += message => VideoInfo.Text = message;
        var windows = new WindowsInput(message => Dispatcher.InvokeAsync(() => Notice.Text = message));
        input = new InputServer(host.IsStreaming, PcIdentity.Load, PcIdentity.PairingFile, windows.Send);
        LoadBook();
        input.Authorized += (id,address) => Dispatcher.InvokeAsync(() => RememberInput(id,address));
        input.Menu.DirectInputRecognized += id => Dispatcher.InvokeAsync(() => RememberInput(id,DirectLink.Proxy));
        input.Menu.DirectGate = enabled => Dispatcher.Invoke(() =>
            (!enabled || direct && !changing && directTask is { IsCompleted: false }) &&
            link?.Enable(enabled) == true);
        input.Wearing += state => exchange.SetWearing(state);
        input.SpatialAim = (x,y) => exchange.TryTurn(x,y);
        input.DirectActive = () => exchange.Direct;
        input.AirRay = sample => exchange.SetAirRay(sample);
        input.Menu.Request = (command, token) =>
            Dispatcher.InvokeAsync(() => MenuRequest(command, token)).Task.Unwrap();
        input.Menu.Approval += code => Dispatcher.InvokeAsync(() =>
        {
            MenuCode.Text = code ?? "";
            AllowMenuButton.IsEnabled = true;
            MenuApproval.Visibility = code == null ? Visibility.Collapsed : Visibility.Visible;
            if (code != null && WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        });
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
        ContentRendered += Start;
        if (!args.Contains("--basic-ui")) ContentRendered += OpenPanel;
        NetworkChange.NetworkAddressChanged += AddressChanged;
        Closing += async (_, args) =>
        {
            if (stop.IsCancellationRequested) return;
            args.Cancel = true;
            NetworkChange.NetworkAddressChanged -= AddressChanged;
            heartbeat.Stop();
            StopSession();
            stop.Cancel();
            await StopBackend();
            if (inputTask != null) await inputTask;
            link?.Dispose();
            panelView?.Dispose();
            host.Dispose();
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

    private async void Start(object? sender, EventArgs args)
    {
        ContentRendered -= Start;
        StartupStage("Loading PC identity");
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
        Ready();
        StartupStage("Starting Direct networking");
        StartLink();
        StartupStage("Starting discovery and PC input");
        var discovery = Discover();
        inputTask = ServeInput();
        int choice = !Arm64 && initial == 0 && SteamRunning() ? PcMenuState.Steam : initial;
        if (choice != 0) await Activate(choice, false);
        StartupStage("Basic controls ready");
        try { await Task.WhenAll(discovery, inputTask); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private void StartLink()
    {
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "beam_link.dll"))) return;
        try
        {
            string folder = Path.GetDirectoryName(ManualVideo)!;
            string path = Path.Combine(folder, "direct-link.json");
            var settings = File.Exists(path)
                ? JsonSerializer.Deserialize<DirectLink.Settings>(File.ReadAllText(path), LinkJson)
                : new DirectLink.Settings();
            if (settings == null) throw new JsonException();
            coordinator = File.Exists(CoordinatorFile) ? File.ReadAllText(CoordinatorFile).Trim() : null;
            settings.ApplyService(coordinator);
            settings.Name = Environment.MachineName;
            settings.Directory = Path.Combine(folder, "DirectLink");
            settings.SharedTailnet = host.ServerId != null && settings.Providers?.Any(p => p?.Trim() == "tailscale") == true;
            shareTailnet = settings.SharedTailnet;
            link = new DirectLink(JsonSerializer.Serialize(settings, LinkJson), true);
            host.RegisterMedia = link.RegisterMedia;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
            or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or InvalidOperationException)
        {
            Notice.Text = "Encrypted Direct unavailable. Check direct-link.json and the SDK installation.";
        }
    }

    private void PollLink()
    {
        var snapshot = host.TailnetSnapshot;
        if (link != null && shareTailnet && !ReferenceEquals(sharedTailnet, snapshot))
        {
            // Only pass the addresses used for discovery, never the full CLI output.
            try { link.UpdateTailnet(snapshot == null ? "" : snapshot.Local + " " + string.Join(" ", snapshot.Android.Keys)); }
            catch (EntryPointNotFoundException) { shareTailnet = false; } // Older adapters poll independently.
            sharedTailnet = snapshot;
        }
        while (link?.Poll() is string json)
        {
            var item = JsonSerializer.Deserialize<DirectLink.Message>(json, LinkJson)!;
            switch (item.Type)
            {
                case "identity": host.LinkTag = item.ID[..32]; break;
                case "confirm":
                    linkRequest = item.Request;
                    LinkCode.Text = item.Code;
                    LinkApproval.Visibility = Visibility.Visible;
                    if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                    break;
                case "clear" when item.Request == linkRequest:
                    LinkApproval.Visibility = Visibility.Collapsed;
                    LinkCode.Text = "";
                    linkRequest = 0;
                    break;
                case "saved":
                case "paired":
                    book.Remember(item.Name,direct:item.ID,imported:item.Type=="saved");
                    break;
                case "connected":
                    activePeer = item.ID;
                    book.Remember(item.Name,direct:item.ID,connected:true);
                    host.LinkRoute = "QUIC / " + item.Route;
                    break;
                case "unavailable": Notice.Text = "Direct adapter ports unavailable."; break;
                case "closed": activePeer = null; host.LinkRoute = null; break;
            }
        }
    }

    private void AllowLink(object sender, RoutedEventArgs e) => link?.Confirm(linkRequest, true);
    private void RejectLink(object sender, RoutedEventArgs e) => link?.Confirm(linkRequest, false);

    private void StartupChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loadingStartup) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StartupFile)!);
            File.WriteAllText(StartupFile, StartupMode.SelectedIndex switch
                { PcMenuState.Direct => "direct", PcMenuState.Steam => "steamvr", _ => "auto" });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Notice.Text = "Cannot save startup mode: " + ex.Message; }
    }

    private void AllowMenu(object sender, RoutedEventArgs e)
    {
        AllowMenuButton.IsEnabled = false;
        input.Menu.Decide(true);
    }

    private void RejectMenu(object sender, RoutedEventArgs e) => input.Menu.Decide(false);

    private void Ready()
    {
        backend = 0;
        host.SelectBackend(0, false);
        Service.Text = "PC menu  /  Ready";
        Heading.Text = "Ready to connect";
        Detail.Text = "Connect from the Beam, then choose a mode. No video backend is required yet.";
        Compatibility.Visibility = PacketOptions.Visibility = Visibility.Collapsed;
        DirectApp.Visibility = Visibility.Visible;
        SteamButton.Visibility = Arm64 ? Visibility.Collapsed : Visibility.Visible;
        SwitchButton.Content = "Start Direct";
        PublishStatus();
    }

    private PcMenuState Options()
    {
        bool steamRunning = !Arm64 && SteamRunning();
        using var steam = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"steam\shell\open\command");
        bool canSteam = !Arm64 && (steamRunning || steam != null);
        bool hasCore = File.Exists(Path.Combine(AppContext.BaseDirectory,"beam_server_core.dll"));
        bool canDirect = hasCore && (direct || !DirectBlocked());
        return new PcMenuState {
            pc = Environment.MachineName,
            busy = changing || occupied || launching,
            active = direct && directTask is { IsCompleted: false } ? PcMenuState.Direct :
                steamRunning ? PcMenuState.Steam : 0,
            direct = canDirect, steam = canSteam,
            message = changing || occupied || launching ? "PC busy. Waiting for the session to finish." :
                !hasCore ? "Direct is not installed on this PC." :
                !canDirect ? "Exit SteamVR and other ALVR servers on the PC to use Direct." :
                !canSteam && !Arm64 ? "SteamVR is unavailable on this PC." : ""
        };
    }

    private async Task<PcMenuState> MenuRequest(byte command, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var state = Options();
        if (command == PcMenuState.Status) return state;
        if (!state.Allows(command)) return state;
        int mode = command == PcMenuState.Resume ? state.active : command;
        if (await Activate(mode, true))
        {
            state = Options();
            state.start = mode;
        }
        else state.message = "Cannot start this mode. Check ALVR Beam Streamer on the PC.";
        return state;
    }

    private async Task StopBackend()
    {
        var old = backendStop;
        if (old == null) return;
        if (direct) link?.Enable(false);
        old.Cancel();
        try { await Task.WhenAll(watchTask ?? Task.CompletedTask, directTask ?? Task.CompletedTask); }
        catch (OperationCanceledException) when (old.IsCancellationRequested) { }
        old.Dispose();
        backendStop = null;
        watchTask = directTask = null;
        panelClients = [];
        requests.Clear();
        occupied = live = false;
        Devices.Children.Clear();
        Statistics.Text = "";
    }

    private async Task<bool> Activate(int mode, bool launchSteam)
    {
        if (Arm64 && mode == PcMenuState.Steam) return false;
        if (changing || stop.IsCancellationRequested) return false;
        if (mode == PcMenuState.Direct && !direct && DirectBlocked())
        {
            Notice.Text = "Exit SteamVR and any other ALVR server before starting Direct.";
            return false;
        }
        changing = true;
        SwitchButton.IsEnabled = SteamButton.IsEnabled = DashboardButton.IsEnabled = false;
        try
        {
            if (backend != mode || (direct && directTask?.IsCompleted == true))
            {
                string? binary = null;
                if (mode == PcMenuState.Direct)
                {
                    var configured = Environment.GetEnvironmentVariable("ALVR_BEAM_FFMPEG");
                    binary = DirectEncoder.FindFFmpeg(AppContext.BaseDirectory, configured, Environment.GetEnvironmentVariable("PATH"));
                    if (!File.Exists(Path.Combine(AppContext.BaseDirectory,"beam_server_core.dll")))
                    {
                        Notice.Text = "beam_server_core.dll is missing. Extract the complete Windows ZIP.";
                        return false;
                    }
                    if (binary == null && (!string.IsNullOrWhiteSpace(configured) ||
                        !DirectGpu.Available().Any(gpu => gpu.Codec == "NVENC")))
                    {
                        Notice.Text = "Check ALVR_BEAM_FFMPEG or put ffmpeg.exe beside the Streamer.";
                        return false;
                    }
                }
                StopSession();
                await StopBackend();
                if (stop.IsCancellationRequested) return false;
                backend = mode;
                exchange.Dispose();
                exchange = new BeamExchange(direct);
                host.SelectBackend(backend, direct || !File.Exists(ManualVideo));
                Compatibility.IsChecked = host.AutomaticCompatibility;
                Compatibility.Visibility = SteamButton.Visibility = direct ? Visibility.Collapsed : Visibility.Visible;
                DirectApp.Visibility = PacketOptions.Visibility = direct ? Visibility.Visible : Visibility.Collapsed;
                SwitchButton.Content = direct ? "Switch to SteamVR" : "Switch to Direct";
                SwitchButton.Visibility = Arm64 ? Visibility.Collapsed : Visibility.Visible;
                Heading.Text = direct ? "Starting Direct" : "Waiting for SteamVR";
                Detail.Text = "";
                Notice.Text = "";
                backendStop = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                if (direct)
                {
                    string encoder = Environment.GetEnvironmentVariable("ALVR_BEAM_ENCODER") ?? "auto";
                    if (binary == null) Notice.Text = "FFmpeg not found. Only native NVIDIA NVENC is available.";
                    directTask = RunDirect(binary, encoder, backendStop.Token);
                }
                else if (DashboardCount() > 1) Notice.Text = "Multiple ALVR Dashboards are running. Keep only one open before connecting.";
                watchTask = Watch(backendStop.Token);
            }
            if (!direct && launchSteam && !SteamRunning())
                return Launch("steam://rungameid/250820");
            return true;
        }
        finally
        {
            changing = false;
            SwitchButton.IsEnabled = SteamButton.IsEnabled = DashboardButton.IsEnabled = true;
        }
    }

    private void PublishStatus()
    {
        exchange.Publish(host.BeamLive);
        string state = host.BeamLive ? exchange.WearingText : "Idle";
        Transport.Text = (backend == 0 ? "PC menu" : direct ? "Direct" : "SteamVR") + "  /  " + state;
        if (host.StreamRoute is string route) Transport.Text += "  /  " + route;
        if (direct)
        {
            bool encrypted = host.IsStreaming(DirectLink.Proxy);
            AutoPackets.IsEnabled = !encrypted;
            PacketInfo.Text = encrypted ? "QUIC / up to 1,099 bytes per ALVR packet" : host.Packets.Status;
        }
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

    private async Task RunDirect(string? binary,string encoder,CancellationToken token)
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
                    server.Run(token, host);
                }
                finally { DirectServer.Shutdown(); }
            });
        }
        catch (Exception e) when (e is IOException or InvalidDataException or Win32Exception or ArgumentException
            or InvalidOperationException or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            if (!token.IsCancellationRequested) Notice.Text = "Direct stopped: " + e.Message;
        }
        finally { link?.Enable(false); }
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
        catch (Exception e) when (e is SocketException or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        { InputStatus("PC menu and input unavailable: " + e.Message, false); }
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

    private async Task Watch(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try { await host.Watch(token); }
            catch (Exception ex) when (ex is HttpRequestException or WebSocketException or InvalidOperationException
                or JsonException or KeyNotFoundException or InvalidDataException or TaskCanceledException)
            {
                Detail.Text = direct ? "Waiting for the local Direct server." : ex is HttpRequestException
                    ? "Open ALVR, start SteamVR, then check the ALVR driver. Retrying automatically."
                    : ex.Message;
            }
            if (token.IsCancellationRequested) return;
            Service.Text = "ALVR 20.14.1  /  Offline";
            panelClients = [];
            requests.Clear();
            host.ActiveMode = 0;
            live = occupied = false;
            StopSession();
            Heading.Text = direct ? "Waiting for Direct" : "Waiting for SteamVR";
            Devices.Children.Clear();
            Statistics.Text = "";
            await Task.Delay(2000, token);
        }
    }

    private void Refresh(Client[] clients)
    {
        UpdateDevices(clients);
        host.ActiveMode = backend;
        bool connected = host.BeamLive;
        live = clients.Any(c => c.Trusted && c.State == "Streaming");
        occupied = clients.Any(c => c.State != "Disconnected");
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

    private async void Steam(object sender, RoutedEventArgs e)
    {
        if (await Activate(PcMenuState.Steam, true)) StartupMode.SelectedIndex = PcMenuState.Steam;
    }
    private bool openingDashboard;
    private async void Dashboard(object sender, RoutedEventArgs e)
    {
        if (openingDashboard || changing) return;
        if (Arm64 && !direct) { Notify("Start Direct before opening its dashboard."); return; }
        openingDashboard = true;
        bool forDirect = direct;
        string file = direct ? Path.Combine(AppContext.BaseDirectory,"Beam Dashboard.exe") :
            Path.Combine(AppContext.BaseDirectory,"ALVR","ALVR Dashboard.exe");
        try
        {
            var result = await DashboardWindow.FocusExisting(file,stop.Token);
            if (result == DashboardWindow.Result.NotRunning && forDirect == direct && !changing && LaunchDashboard(file))
                result = await DashboardWindow.FocusExisting(file,stop.Token);
            if (result == DashboardWindow.Result.Unavailable)
                Notify("The dashboard is running but Windows could not bring it to the front.");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Win32Exception ex) { Notify(ex.Message); }
        finally { openingDashboard = false; }
    }

    private bool LaunchDashboard(string file)
    {
        if (direct)
        {
            if (!File.Exists(file)) Notice.Text = "Build the ALVR Direct Dashboard first.";
            else
            {
                var info = new ProcessStartInfo(file) { UseShellExecute = false };
                info.Environment["ALVR_BEAM_HOST_DETAILS"] = Details.Text;
                foreach (var gpu in DirectGpu.Available())
                    info.ArgumentList.Add($"{gpu.Setting}:{gpu.Name} (GPU {gpu.Index})");
                using var launched = Process.Start(info);
                return launched != null;
            }
            return false;
        }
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
                            return false;
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
        {
            Notice.Text = "Cannot verify the registered ALVR installation: " + ex.Message;
            return false;
        }
        if (File.Exists(file)) return Launch(file);
        Notice.Text = "Place the extracted ALVR 20.14.1 Windows streamer in the ALVR folder beside this application.";
        return false;
    }

    private bool Launch(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(); return true; }
        catch (Win32Exception ex) { Notice.Text = ex.Message; return false; }
    }
}
