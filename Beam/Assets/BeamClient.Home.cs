using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Avtl
{
    public sealed partial class BeamClient
    {
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
        [Serializable] sealed class HomeCommand { public string action, id, value; }
        [Serializable] sealed class HomeDevice
        {
            public string id, name, type = "pc", since, last, address;
            public bool online, remote, standard, encrypted, legacy;
            public bool[] grants;
            public int active, preferred;
        }
        [Serializable] sealed class HomeButton
        {
            public string text, key;
            public bool primary;
        }
        [Serializable] sealed class HomePrompt
        {
            public string id, title, name, message, code;
            public List<HomeButton> buttons = new List<HomeButton>();
            public void Add(string key,string text,bool primary=false) =>
                buttons.Add(new HomeButton {key=key,text=text,primary=primary});
        }
        [Serializable] sealed class HomeState
        {
            public string tracking, updated, coordinator;
            public bool scanning;
            public List<HomeDevice> devices = new List<HomeDevice>(), nearby = new List<HomeDevice>();
            public List<DeviceBook.Change> history;
            public HomePrompt panel;
        }
        [Serializable] sealed class HomeNotice { public string toast; }
        [Serializable] sealed class HealthReply { public string healthId; public int version; }
        [Serializable] sealed class Suggestion { public string name, url; }
        [Serializable] sealed class Suggestions
        {
            public string lookupId;
            public bool rejected;
            public List<Suggestion> choices = new List<Suggestion>();
        }
        Suggestions suggestions;
        const string ServiceKey = "pc.httpCoordinator";
        readonly DirectLink.ServiceCheck serviceCheck = new DirectLink.ServiceCheck();
        const string BookKey = "pc.devices";
        readonly Dictionary<string,PcCard> targets = new Dictionary<string,PcCard>();
        DeviceBook book;
        AndroidJavaObject home;
        bool homeReady, homeFailed, suspended, scanPending;
        float homeDeadline;
        string lastModel, lastCheck, panelId;

        void LoadBook()
        {
            if (book == null)
            {
                string data = PlayerPrefs.GetString(BookKey,"");
                book = data.Length == 0 ? new DeviceBook() : JsonUtility.FromJson<DeviceBook>(data);
                if (data.Length == 0)
                    foreach (var saved in recent.pcs)
                        book.Remember(saved.name,server:saved.id,headset:saved.id,imported:true);
            }
            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            using var menu = new AndroidJavaClass("com.avtl.beam.PcMenu");
            string[] ids = menu.CallStatic<string[]>("savedInputs",activity);
            foreach (var id in ids) book.Remember("PC input " + id.Substring(0,6),server:id,input:id,imported:true);
            foreach (var d in book.devices.ToArray())
                if (!string.IsNullOrEmpty(d.input) && !ids.Contains(d.input)) book.Revoke(d,2);
            SaveBook();
        }

        void SaveBook()
        {
            if (book?.Dirty != true) return;
            PlayerPrefs.SetString(BookKey,JsonUtility.ToJson(book));
            PlayerPrefs.Save();
            book.Saved();
        }

        void HomeHosts(List<DiscoveredPc> list,bool scanning)
        {
            if (!scanning || targets.Count == 0)
            {
                targets.Clear();
                foreach (var card in PcCard.Group(list))
                {
                    if (!card.Online) continue;
                    var record = book.Match(card.Link?.LinkId,card.Standard?.Id);
                    targets[record?.id ?? card.Key] = card;
                }
                if (!scanning) lastCheck = DateTime.Now.ToString("HH:mm:ss");
            }
            RenderHome();
        }

        HomePrompt Prompt()
        {
            var p = new HomePrompt { name=options?.pc ?? selectedPc?.Name ?? "Computer" };
            if (menuOpen)
            {
                p.title = menuCode == null ? "PC connection" : linkRequest!=0 ? "Pair for Direct" : "Allow this session";
                p.message = menuNotice ?? options?.message ?? "";
                p.code = menuCode;
                if (menuCode != null)
                {
                    p.message = "Compare this code in ALVR Beam Streamer. Confirm on both screens. " +
                        (linkRequest!=0 ? "Saves the Direct connection, not PC input or headset trust." :
                            "This allows mode selection only for this connection.");
                    p.Add("-1","Codes match",true);
                }
                else if (options!=null && !choosing && !options.busy)
                {
                    if (options.Allows(PcMenuState.Resume))
                        p.Add("3",PcMenuState.ActionTitle(options.active,true),true);
                    if (options.Allows(PcMenuState.Direct) && options.active!=PcMenuState.Direct)
                        p.Add("1",PcMenuState.ActionTitle(PcMenuState.Direct,false),options.active==0);
                    if (options.Allows(PcMenuState.Steam) && options.active!=PcMenuState.Steam)
                        p.Add("2",PcMenuState.ActionTitle(PcMenuState.Steam,false));
                    p.Add("-2","Remember choice: "+(rememberMode?"On":"Off"));
                }
                else if (menuLink==null && !linkConnecting && selectedPc?.LinkId==null)
                {
                    p.Add("-3","Retry PC menu",true);
                    if (legacyMenu) p.Add("-4","Use current PC mode");
                }
                p.Add("0",options==null?"Back to PCs":"Disconnect PC");
            }
            else if (error!=null)
            {
                p.title="Unable to stream";
                p.message=error;
                if (selectedPc!=null) p.Add("retry","Retry",true);
                if (offerManual) p.Add("skip","Connect anyway");
                p.Add("end","Back to PCs");
            }
            else if (probe!=null || alvr?.Running==true)
            {
                p.title=status;
                p.code=alvr?.Hostname;
                p.message=p.code==null?"Keep ALVR Beam Streamer open on the PC.":
                    "Match this headset ID in the Streamer, then choose Trust & connect.";
                p.Add("end","Cancel");
            }
            else return null;
            p.id=panelId;
            return p;
        }

        void RenderHome()
        {
            if (live || suspended) { CloseHome(); return; }
            if (homeFailed || book==null) return;
            if (home==null)
            {
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                home=new AndroidJavaObject("com.avtl.beam.HomePanel",activity);
                homeDeadline=Time.unscaledTime+8;
            }
            if (!homeReady) return;
            var state = new HomeState {
                coordinator=PlayerPrefs.GetString(ServiceKey,""),
                tracking=mode==Tracking.None?"Waiting for glasses":(device??"XREAL").Replace("XREAL ","")+
                    (mode==Tracking.Position?" · 6DoF":" · 3DoF"),
                updated=lastCheck,scanning=scan!=null || linkScanning,history=book.history,panel=Prompt()
            };
            foreach (var record in book.devices)
                state.devices.Add(new HomeDevice { id=record.id,name=record.Title,grants=record.Grants,
                    since=record.since,last=record.last });
            foreach (var pair in targets)
            {
                var pc=pair.Value;
                var d=state.devices.Find(device=>device.id==pair.Key);
                if (d==null)
                {
                    d=new HomeDevice { id=pair.Key,name=pc.Name,grants=new bool[3] };
                    state.nearby.Add(d);
                }
                d.online=true;
                d.remote=pc.Remote;
                d.standard=pc.Standard is { Offline:false };
                d.address=d.standard?pc.Standard.Address.ToString():"";
                d.encrypted=pc.Link is { Offline:false };
                d.legacy=!pc.SupportsLink && !state.scanning;
                d.active=pc.Active;
                d.preferred=PlayerPrefs.GetInt("pc.mode."+pc.Key,pc.DefaultMode);
                if (pc.Link!=null) d.grants[0]=pc.Link.LinkPaired;
            }
            string json=JsonUtility.ToJson(state);
            if (json==lastModel) return;
            lastModel=json;
            home.Call("update",json);
        }

        void CloseHome()
        {
            if (suggestions!=null) link?.Suggestions(0);
            suggestions=null;
            serviceCheck.Cancel();
            if (home==null) return;
            home.Call("close");
            home.Dispose();
            home=null;
            lastModel=null;
            homeReady=false;
            phone?.UseNativeHome(false);
        }

        void ForgetDevice(DeviceBook.Entry entry,int grant)
        {
            if (grant is -1 or 0 && !string.IsNullOrEmpty(entry.direct))
            {
                if (link?.Forget(entry.direct)!=true)
                {
                    home.Call("update",JsonUtility.ToJson(new HomeNotice {toast="Could not remove Direct pairing. Refresh and retry."}));
                    return;
                }
            }
            if (grant is -1 or 2 && !string.IsNullOrEmpty(entry.input))
            {
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                using var menu = new AndroidJavaClass("com.avtl.beam.PcMenu");
                if (!menu.CallStatic<bool>("forgetInput",activity,entry.input)) return;
            }
            if (grant is -1 or 1 && !string.IsNullOrEmpty(entry.server))
            {
                recent.pcs.RemoveAll(pc=>pc.id==entry.server);
                PlayerPrefs.SetString("pc.recent",JsonUtility.ToJson(recent));
                PlayerPrefs.DeleteKey("pc.mode."+entry.server);
            }
            book.Revoke(entry,grant);
            SaveBook();
            targets.Clear();
            Scan();
        }

        void ReceiveSuggestion(DirectLink.Message item)
        {
            if (suggestions==null || item.Request.ToString()!=suggestions.lookupId || home==null) return;
            if (item.Type=="suggestionsDone")
            {
                home.Call("update",JsonUtility.ToJson(suggestions));
                suggestions=null;
            }
            else if (item.Type=="unverified") suggestions.rejected=true;
            else if (book.Match(direct:item.ID) is DeviceBook.Entry saved)
                suggestions.choices.Add(new Suggestion {name=saved.Title,url=item.URL});
        }

        async void CheckService(HomeCommand command)
        {
            int? result = await serviceCheck.Check(command.id,command.value);
            if (result.HasValue && home!=null && homeReady && !live && !suspended)
                home.Call("update",JsonUtility.ToJson(new HealthReply {healthId=command.id,version=result.Value}));
        }

        void PollHome()
        {
            if (home==null || live || suspended) return;
            if (!homeReady && Time.unscaledTime > homeDeadline)
            {
                homeFailed=true;
                CloseHome();
                return;
            }
            string raw;
            for (int i=0;i<8 && home!=null && (raw=home.Call<string>("poll"))!=null;i++)
            {
                var command=JsonUtility.FromJson<HomeCommand>(raw);
                if (command.action=="failed") { homeFailed=true; CloseHome(); return; }
                if (command.action=="ready") { homeReady=true; phone.UseNativeHome(true); RenderHome(); continue; }
                var prompt=Prompt();
                if (prompt!=null)
                {
                    if (command.action!="session" || command.id!=panelId || !prompt.buttons.Exists(b=>b.key==command.value)) continue;
                    if (menuOpen && int.TryParse(command.value,out int choice)) MenuAction(choice);
                    else if (command.value=="retry") Connect(selectedPc);
                    else if (command.value=="skip") ConnectAnyway();
                    else if (command.value=="end") Disconnect();
                    continue;
                }
                var record=book.Find(command.id);
                switch (command.action)
                {
                    case "suggestions":
                        if (!ulong.TryParse(command.id,out var request) || command.id!=request.ToString()) break;
                        suggestions=request==0?null:new Suggestions {lookupId=command.id};
                        if (link?.Suggestions(request)!=true && suggestions!=null)
                        {
                            home.Call("update",JsonUtility.ToJson(suggestions));
                            suggestions=null;
                        }
                        break;
                    case "checkService":
                        CheckService(command);
                        break;
                    case "saveService":
                        if (!serviceCheck.Accept(command.id,command.value) || linkConnecting || scanPending)
                        {
                            home.Call("update","{\"toast\":\"Check the service again before saving.\"}");
                            break;
                        }
                        PlayerPrefs.SetString(ServiceKey,command.value);
                        PlayerPrefs.Save();
                        targets.Clear();
                        Scan();
                        break;
                    case "scan":
                        if (scan==null && !linkScanning) Scan();
                        break;
                    case "manual":
                        if (Discovery.TryAddress(command.value,out var ip)) Connect(new DiscoveredPc(ip,ip.ToString()));
                        else home.Call("update","{\"toast\":\"Enter a valid IPv4 address.\"}");
                        break;
                    case "connect":
                        if (!targets.TryGetValue(command.id,out var pc) || command.value is not ("direct" or "steam" or "legacy")) break;
                        var target=pc.Target(command.value=="steam"?PcMenuState.Steam:PcMenuState.Direct,command.value=="legacy");
                        if (target==null || command.value=="direct" && target.LinkId==null) break;
                        if (target.LinkId!=null && linkScanning) { scanPending=true; pendingTarget=command; break; }
                        Connect(target);
                        break;
                    case "rename" when record!=null:
                        book.Rename(record,command.value); SaveBook(); RenderHome(); break;
                    case "forget" when record!=null: ForgetDevice(record,-1); break;
                    case "revoke" when record!=null && command.value is "0" or "1" or "2":
                        ForgetDevice(record,command.value[0]-'0'); break;
                }
            }
            if (scanPending && !linkScanning && !menuOpen && !live)
            {
                scanPending=false;
                if (targets.TryGetValue(pendingTarget.id,out var pc) && pc.Link is { Offline:false })
                    Connect(pc.Target(PcMenuState.Direct));
                else RenderHome();
            }
        }
        HomeCommand pendingTarget;
#endif
    }
}
