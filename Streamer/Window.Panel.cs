using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Shell;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Avtl;

public partial class StreamerWindow
{
    private static string PanelFolder => Path.GetDirectoryName(ManualVideo)!;
    private static string BookPath => Path.Combine(PanelFolder,"devices.json");
    private static string CoordinatorFile => Path.Combine(PanelFolder,"coordinator.url.txt");
    private readonly DirectLink.ServiceCheck serviceCheck = new();
    private string? coordinator;
    private static readonly JsonSerializerOptions BookJson = new() { IncludeFields = true, IgnoreReadOnlyProperties = true };
    private const string Origin = "https://beam.invalid/";
    private WebView2? panelView;
    private DeviceBook book = new();
    private Client[] panelClients = [];
    private readonly HashSet<string> removing = [];
    private bool panelReady, bookReadOnly;
    private string? activePeer, previousPanel, promptKey, previousNotice, videoDescription;
    private int promptSequence;
    private long nextPanel;
    private readonly Dictionary<string,Client> requests = [];

    private void LoadBook()
    {
        try
        {
            if (File.Exists(BookPath))
                book = JsonSerializer.Deserialize<DeviceBook>(File.ReadAllText(BookPath),BookJson) ?? new();
            var ids = input.SavedIds();
            foreach (var id in ids)
                book.Remember($"Beam input {Array.IndexOf(ids,id)+1}",input:id,imported:true);
            foreach (var d in book.devices.ToArray())
                if (!string.IsNullOrEmpty(d.input) && !ids.Contains(d.input)) book.Revoke(d,2);
        }
        catch (Exception e) when (e is JsonException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            bookReadOnly = true;
            Notice.Text = "Could not read saved devices. Existing records have not been replaced.";
        }
    }

    private void SaveBook()
    {
        if (!book.Dirty || bookReadOnly) return;
        try
        {
            Directory.CreateDirectory(PanelFolder);
            File.WriteAllText(BookPath+".new",JsonSerializer.Serialize(book,BookJson));
            File.Move(BookPath+".new",BookPath,true);
            book.Saved();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notice.Text = "Could not save device history.";
        }
    }

    private void RememberInput(string id,IPAddress address)
    {
        if (!input.SavedIds().Contains(id)) return;
        var c = panelClients.FirstOrDefault(c=>c.Trusted && c.State=="Streaming" && c.Address==address.ToString());
        string? peer=address.Equals(DirectLink.Proxy) ? activePeer : null;
        book.Remember(book.Match(direct:peer)?.name ?? c?.Name ?? "Beam Pro",direct:peer,
            input:id,headset:direct ? c?.Id : null,steam:direct ? null : c?.Id,connected:true);
        SaveBook();
    }

    private void UpdateDevices(Client[] clients)
    {
        panelClients = clients;
        requests.Clear();
        string scope = direct ? "direct:" : "steam:";
        foreach (var key in book.pending.Where(k=>k.StartsWith(scope,StringComparison.Ordinal)).ToArray())
        {
            var client = clients.FirstOrDefault(c=>c.Id==key[scope.Length..]);
            if (client == null || !client.Trusted) book.Applied(key);
            else if (removing.Add(key)) _ = ApplyRemoval(key,client);
        }
        foreach (var c in clients)
        {
            if (book.pending.Contains(scope+c.Id)) continue;
            if (!c.Trusted)
            {
                requests[Host.Identity(System.Text.Encoding.UTF8.GetBytes(scope+c.Id))] = c;
                continue;
            }
            bool connected = c.State=="Streaming";
            string? peer = connected && c.Address==DirectLink.Proxy.ToString() ? activePeer : null;
            book.Remember(book.Match(direct:peer)?.name ?? (string.IsNullOrWhiteSpace(c.Name) ? c.Id : c.Name),
                direct:peer, headset:direct ? c.Id : null,steam:direct ? null : c.Id,
                connected:connected,imported:!connected);
        }
        SaveBook();
    }

    private async Task ApplyRemoval(string key, Client client)
    {
        try { await host.UpdateClient(client,false,stop.Token); }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        { Notice.Text = "Headset removal pending. Waiting for the ALVR backend."; }
        finally { removing.Remove(key); }
    }

    private async void OpenPanel(object? sender,EventArgs args)
    {
        ContentRendered -= OpenPanel;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            StartupStage("Starting WebView2");
            var options = Arm64 ? new CoreWebView2EnvironmentOptions("--disable-gpu") : null;
            var environment = await CoreWebView2Environment.CreateAsync(null,
                Path.Combine(PanelFolder,Arm64 ? "WebView-arm64" : "WebView"),options).WaitAsync(timeout.Token);
            if (stop.IsCancellationRequested) return;
            var view = panelView = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(22,23,30) };
            Root.Children.Add(view);
            await view.EnsureCoreWebView2Async(environment).WaitAsync(timeout.Token);
            if (stop.IsCancellationRequested) return;
            var browser = view.CoreWebView2;
            var settings = browser.Settings;
            settings.AreHostObjectsAllowed = settings.AreDevToolsEnabled = settings.AreDefaultContextMenusEnabled = false;
            settings.IsGeneralAutofillEnabled = settings.IsPasswordAutosaveEnabled = settings.IsZoomControlEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false;
            settings.IsNonClientRegionSupportEnabled = true;
            browser.NavigationStarting += (_,e)=>e.Cancel = e.Uri!=Origin+"index.html";
            browser.NewWindowRequested += (_,e)=>e.Handled=true;
            browser.PermissionRequested += (_,e)=>e.State=CoreWebView2PermissionState.Deny;
            browser.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
            browser.WebResourceRequested += (_,e)=>
            {
                string uri=e.Request.Uri;
                string file=uri.StartsWith(Origin,StringComparison.Ordinal) ? uri[Origin.Length..] : "";
                var data=typeof(StreamerWindow).Assembly.GetManifestResourceStream("Panels."+file);
                string mime=Path.GetExtension(file) switch { ".js"=>"text/javascript", ".css"=>"text/css", _=>"text/html" };
                e.Response=environment.CreateWebResourceResponse(data,data==null?404:200,data==null?"Not Found":"OK",
                    $"Content-Type: {mime}; charset=utf-8\r\nCache-Control: no-store");
            };
            browser.WebMessageReceived += PanelCommand;
            browser.ProcessFailed += (_,e)=>
            {
                if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or
                    CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
                    Dispatcher.InvokeAsync(() => { if (!stop.IsCancellationRequested && panelView == view) UseFallback(); });
            };
            StartupStage("Loading device manager");
            browser.Navigate(Origin+"index.html");
            await Task.Delay(8000,stop.Token);
            if (!panelReady && panelView == view) UseFallback();
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or IOException or UnauthorizedAccessException
            or WebView2RuntimeNotFoundException or OperationCanceledException or NotImplementedException
            or BadImageFormatException or DllNotFoundException or EntryPointNotFoundException or TypeInitializationException)
        {
            if (!stop.IsCancellationRequested) UseFallback();
        }
    }

    private void UseFallback()
    {
        panelReady=false;
        if (panelView!=null) { Root.Children.Remove(panelView); panelView.Dispose(); panelView=null; }
        Fallback.Visibility=Visibility.Visible;
        WindowChrome.SetWindowChrome(this,null);
        WindowStyle=WindowStyle.SingleBorderWindow;
        Notice.Text="Device manager unavailable. Using basic controls. Check the Microsoft Edge WebView2 Runtime.";
        StartupStage("Basic controls ready (WebView2 unavailable)");
    }

    private object? Approval()
    {
        var current = LinkApproval.Visibility==Visibility.Visible ? "link" :
            MenuApproval.Visibility==Visibility.Visible ? "menu" : Confirm.Visibility==Visibility.Visible ? "input" : "";
        string code=current=="link"?LinkCode.Text:current=="menu"?MenuCode.Text:"";
        string message=current switch {
            "link"=>"Compare on both screens. Saves this device for future connections, not PC input or ALVR trust.",
            "menu"=>"Compare on both screens. This allows mode selection for this session only.",
            "input"=>InputInfo.Text,
            _=>""
        };
        string key=current+code+message;
        if (promptKey!=key) { promptKey=key; promptSequence++; }
        if (current=="") return null;
        bool waiting=current=="menu" && !AllowMenuButton.IsEnabled || current=="input" && !ApprovePairing.IsEnabled;
        return new { id=promptSequence.ToString(),title=current switch {
            "link"=>"Pair for Direct","menu"=>"Allow this session",_=>"Pair PC input" },
            code,message,accept=waiting?"":"Codes match" };
    }

    private void UpdatePanel(bool force=false)
    {
        SaveBook();
        if (!panelReady || panelView==null || !force && Environment.TickCount64<nextPanel) return;
        nextPanel=Environment.TickCount64+400;
        if (Notice.Text!=previousNotice)
        {
            previousNotice=Notice.Text;
            if (previousNotice.StartsWith("Direct stereo",StringComparison.Ordinal)) videoDescription=previousNotice;
            else if (previousNotice.Length>0) Notify(previousNotice);
        }
        var addresses=host.Nearby().ToHashSet();
        var active=panelClients.FirstOrDefault(c=>c.Trusted && c.State=="Streaming");
        string? connected=null;
        var devices=book.devices.Select(d=>{
            var client=panelClients.FirstOrDefault(c=>c.Id==(direct?d.headset:d.steam));
            bool here=activePeer!=null && d.direct==activePeer;
            if (active!=null && active==client) connected=d.id;
            IPAddress.TryParse(client?.Address,out var address);
            bool seen=address!=null && addresses.Remove(address);
            return new { d.id,name=d.Title,type="phone",d.since,d.last,grants=d.Grants,
                online=here || active!=null && active==client || seen,
                remote=here ? host.LinkRoute?.Contains("tailscale")==true : address!=null && Discovery.IsTailAddress(address) };
        }).ToArray();
        var nearby=addresses.Select((ip,i)=>new { id="near"+i, name="Beam Pro · "+ip,type="phone",online=true,
            remote=Discovery.IsTailAddress(ip),grants=new bool[3] });
        var prompt=Approval();
        var json=JsonSerializer.Serialize(new {
            devices,nearby,history=book.history,connected,prompt,coordinator,
            requests=requests.Select(kv=>new {id=kv.Key,name=kv.Value.Id,label="Match the headset ID on the Beam"}),
            name=Environment.MachineName, directOnly=Arm64, mode=backend==0?"Choose on Beam":direct?"Direct":"SteamVR",
            network=Environment.MachineName+" · Network details",details=Details.Text,
            heading=Heading.Text,stats=Statistics.Text,offline=Service.Text.Contains("Offline"),
            startup=StartupMode.Text,automatic=AutoPackets.IsChecked==true,compatible=Compatibility.IsChecked==true,
            autostart=AutoLaunch.IsChecked==true,producer=AppName.Text,canLaunch=StartApp.IsEnabled,
            video=direct && videoDescription!=null?videoDescription:Transport.Text,videoStatus=VideoInfo.Text
        },LinkJson);
        if (!force && previousPanel==json) return;
        previousPanel=json;
        panelView.CoreWebView2.PostWebMessageAsJson(json);
    }

    private void Notify(string message)
    {
        if (panelReady && panelView!=null)
            panelView.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new {toast=message}));
        else Notice.Text=message;
    }

    private void Revoke(DeviceBook.Entry d,int grant)
    {
        if (grant is -1 or 0 && !string.IsNullOrEmpty(d.direct))
        {
            if (link?.Forget(d.direct)!=true) throw new IOException("Could not remove the Direct pairing.");
            if (activePeer==d.direct) activePeer=null;
        }
        if (grant is -1 or 2 && !string.IsNullOrEmpty(d.input)) input.Forget(d.input);
        if (grant is -1 or 1)
        {
            if (!string.IsNullOrEmpty(d.headset)) book.QueueRemoval("direct:"+d.headset);
            if (!string.IsNullOrEmpty(d.steam)) book.QueueRemoval("steam:"+d.steam);
        }
        book.Revoke(d,grant);
        SaveBook();
        if (backend!=0 && panelClients.Length!=0) UpdateDevices(panelClients);
    }

    private async void PanelCommand(object? sender,CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (e.Source!=Origin+"index.html" || stop.IsCancellationRequested) return;
        try
        {
            string raw=e.TryGetWebMessageAsString();
            if (raw.Length>1024) return;
            using var doc=JsonDocument.Parse(raw);
            var root=doc.RootElement;
            string action=root.GetProperty("action").GetString()!,id=root.GetProperty("id").GetString()!,
                value=root.GetProperty("value").GetString()!;
            var saved=book.Find(id);
            switch (action)
            {
              case "checkService":
                  int? version=await serviceCheck.Check(id,value);
                  if (version.HasValue && panelReady && panelView!=null && !stop.IsCancellationRequested)
                      panelView.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new {healthId=id,version}));
                  return;
              case "saveService":
                  if (activePeer!=null || linkRequest!=0 || changing) {
                      Notify("Disconnect Direct before changing the coordinator."); return;
                  }
                  if (!serviceCheck.Accept(id,value)) {
                      Notify("Check the service again before saving."); return;
                  }
                  Directory.CreateDirectory(PanelFolder);
                  File.WriteAllText(CoordinatorFile+".new",value);
                  File.Move(CoordinatorFile+".new",CoordinatorFile,true);
                  link?.Dispose();
                  link=null;
                  sharedTailnet=null;
                  StartLink();
                  if (link==null) Notify("Direct is unavailable. Check your network settings.");
                  break;
                case "ready":
                    Fallback.Visibility=Visibility.Collapsed;
                    WindowStyle=WindowStyle.None;
                    WindowChrome.SetWindowChrome(this,new WindowChrome { CaptionHeight=0,ResizeBorderThickness=new Thickness(5),
                        GlassFrameThickness=new Thickness(0),CornerRadius=new CornerRadius(16) });
                    panelReady=true;
                    StartupStage("Device manager ready");
                    break;
                case "min": WindowState=WindowState.Minimized; return;
                case "max": WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized; return;
                case "close": Close(); return;
                case "switch" when !changing: SwitchMode(this,new RoutedEventArgs());break;
                case "steam" when !changing: Steam(this,new RoutedEventArgs());break;
                case "alvr": Dashboard(this,new RoutedEventArgs());break;
                case "producer": ChooseApp(this,new RoutedEventArgs());break;
                case "launch" when StartApp.IsEnabled: LaunchApp(this,new RoutedEventArgs());break;
                case "Auto-start app": if (AutoLaunch.IsEnabled) SaveApp(app with { Enabled=!app.Enabled });break;
                case "Auto packet size" when AutoPackets.IsEnabled:
                    AutoPackets.IsChecked=AutoPackets.IsChecked!=true;ChangePacketSizing(this,new RoutedEventArgs());break;
                case "Compatibility": Compatibility.IsChecked=Compatibility.IsChecked!=true;ChangeCompatibility(this,new RoutedEventArgs());break;
                case "startup" when value is "Direct" or "SteamVR" or "Choose on Beam":
                    if (Arm64 && value=="SteamVR") return;
                    StartupMode.SelectedIndex=value=="Direct"?1:value=="SteamVR"?2:0;break;
                case "rename" when saved!=null: book.Rename(saved,value);break;
                case "forget" when saved!=null: Revoke(saved,-1);break;
                case "revoke" when saved!=null && value is "0" or "1" or "2": Revoke(saved,value[0]-'0');break;
                case "approve": case "declinePrompt":
                    if (Approval()==null || id!=promptSequence.ToString()) break;
                    bool allow=action=="approve";
                    if (LinkApproval.Visibility==Visibility.Visible) link?.Confirm(linkRequest,allow);
                    else if (MenuApproval.Visibility==Visibility.Visible) {
                        if (!allow) input.Menu.Decide(false);
                        else if (AllowMenuButton.IsEnabled) AllowMenu(this,new RoutedEventArgs());
                    } else if (!allow) RejectInput(this,new RoutedEventArgs());
                    else if (ApprovePairing.IsEnabled) AllowInput(this,new RoutedEventArgs());
                    break;
                case "trust": case "decline":
                    if (!requests.TryGetValue(id,out var c) || c.Trusted) break;
                    if (action=="trust") await host.UpdateClient(c,true,stop.Token);
                    else await host.Decline(c,stop.Token);
                    break;
                case "stop":
                    var client=panelClients.FirstOrDefault(c=>c.Trusted && c.State=="Streaming");
                    if (client!=null) await host.EndStream(client,stop.Token);
                    break;
            }
            UpdatePanel(true);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or IOException or HttpRequestException or
            OperationCanceledException or SocketException or UnauthorizedAccessException or KeyNotFoundException or EntryPointNotFoundException)
        { Notice.Text="That action could not be completed. Check the Streamer and try again."; }
    }
}
