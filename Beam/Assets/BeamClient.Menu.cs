using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using UnityEngine;

namespace Avtl
{
    public sealed partial class BeamClient
    {
        AndroidJavaObject menuLink;
        PcMenuState options;
        string menuId, menuCode, menuNotice;
        bool menuOpen, rememberMode, firstMenu, choosing, legacyMenu;
        int highlighted, requestedMode;
        float nextMenuPoll;
        string ModeKey => "pc.mode." + menuId;
        DirectLink link;
        ulong linkRequest;
        bool linkScanning, linkConnecting;
        string linkRoute;
        readonly List<DiscoveredPc> linkHosts = new List<DiscoveredPc>();
        [Serializable] sealed class RecentPc { public string id, name, tag; }
        [Serializable] sealed class History { public List<RecentPc> pcs = new List<RecentPc>(); }
        History recent;

        void LoadRecentPcs()
        {
            linkHosts.Clear();
            recent = new History();
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
            var data = PlayerPrefs.GetString("pc.recent", "");
            if (data.Length != 0) recent = JsonUtility.FromJson<History>(data);
            LoadBook();
#endif
        }

        void CheckKnownPc(DiscoveredPc pc)
        {
            if (pc.Id == null) return;
            var entry = hosts.Find(h => h.Id == pc.Id);
            if (entry == null || entry.Known) return;
            entry.Known = recent.pcs.Exists(r => r.id == pc.Id) || PlayerPrefs.HasKey("pc.mode." + pc.Id);
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
            if (entry.Known) return;
            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            using var menu = new AndroidJavaClass("com.avtl.beam.PcMenu");
            entry.Known = menu.CallStatic<bool>("known", activity, pc.Id);
#endif
        }

        void ShowComputers(bool scanning)
        {
            var list = new List<DiscoveredPc>(hosts);
            foreach (var saved in recent.pcs)
            {
                var pc = hosts.Find(h => h.Id == saved.id);
                if (pc != null)
                {
                    pc.LinkTag ??= saved.tag;
                    continue;
                }
                list.Add(new DiscoveredPc(IPAddress.None, saved.name, saved.id)
                    { Offline = true, Known = true, LinkTag = saved.tag });
            }
            if (!linkScanning) list.AddRange(linkHosts);
            phone.ShowHosts(list, scanning);
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
            HomeHosts(list,scanning);
#endif
        }

        void EndLink()
        {
            link?.Dispose();
            link = null;
            linkScanning = linkConnecting = false;
            linkRequest = 0;
            linkRoute = null;
        }

        void ScanLink()
        {
            EndLink();
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
            try
            {
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                using var dir = activity.Call<AndroidJavaObject>("getNoBackupFilesDir");
                var settings = new DirectLink.Settings { Interface = "wlan0" };
                string path = Path.Combine(Application.persistentDataPath, "direct-link.json");
                if (File.Exists(path)) JsonUtility.FromJsonOverwrite(File.ReadAllText(path), settings);
                settings.ApplyService(PlayerPrefs.HasKey(ServiceKey) ? PlayerPrefs.GetString(ServiceKey) : null);
                settings.Directory = Path.Combine(dir.Call<string>("getAbsolutePath"), "DirectLink");
                settings.Name = "Beam Pro";
                link = new DirectLink(JsonUtility.ToJson(settings), false);
                linkScanning = link.Start();
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException ||
                e is InvalidOperationException || e is AndroidJavaException || e is IOException ||
                e is UnauthorizedAccessException || e is ArgumentException)
            {
                EndLink();
                Debug.LogWarning("[AVTL] Encrypted Direct unavailable. Check the SDK and network settings.");
            }
#endif
        }

        void ConnectLink()
        {
            CloseMenu();
            menuOpen = linkConnecting = true;
            menuNotice = selectedPc.LinkPaired ? "Connecting to encrypted Direct..." : "Requesting network pairing...";
            RenderMenu();
            if (link == null || !link.Start(selectedPc.LinkId, !selectedPc.LinkPaired))
                LinkLost("Scan again to reconnect to encrypted Direct.");
        }

        void LinkLost(string reason)
        {
            if (probe != null || alvr?.Running == true) CloseStream();
            CloseMenu();
            EndLink();
            menuOpen = true;
            menuNotice = reason;
            RenderMenu();
        }

        void PollLink()
        {
            while (link?.Poll() is string json)
            {
                var item = JsonUtility.FromJson<DirectLink.Message>(json);
                switch (item.Type)
                {
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
                    case "suggestion":
                    case "unverified":
                    case "suggestionsDone":
                        ReceiveSuggestion(item);
                        break;
                    case "paired":
                        book.Remember(item.Name,direct:item.ID);
                        SaveBook();
                        break;
#endif
                    case "saved":
                    case "device":
                        if (!linkScanning || linkConnecting) break;
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
                        if (item.Paired) book.Remember(item.Name,direct:item.ID,imported:true);
#endif
                        linkHosts.RemoveAll(h => h.LinkId == item.ID);
                        if (linkHosts.Count < 64)
                            linkHosts.Add(DiscoveredPc.NetworkPeer(item.ID,item.Name,item.Paired,
                                item.Type == "saved",item.Route ?? ""));
                        break;
                    case "done":
                        linkScanning = false;
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
                        SaveBook();
#endif
                        if (!linkConnecting) ShowComputers(scan != null);
                        break;
                    case "confirm":
                        linkRequest = item.Request;
                        menuCode = item.Code;
                        menuNotice = "Save this PC for encrypted Direct. PC input and ALVR trust are separate.";
                        RenderMenu();
                        break;
                    case "clear":
                        linkRequest = 0;
                        menuCode = null;
                        menuNotice = "Waiting for the PC...";
                        RenderMenu();
                        break;
                    case "connected":
                        linkConnecting = false;
                        linkRoute = "QUIC / " + item.Route;
                        selectedPc.LinkPaired = true;
                        OpenMenu();
                        break;
                    case "declined": LinkLost("Pairing declined or unavailable. Pair on the same Wi-Fi."); break;
                    case "failed": LinkLost("No encrypted path to this PC. Check Wi-Fi or Tailscale."); break;
                    case "unavailable": LinkLost("Direct adapter ports unavailable."); break;
                    case "closed": LinkLost("Encrypted Direct disconnected."); break;
                }
            }
        }

        void OpenMenu()
        {
            CloseMenu();
            menuOpen = firstMenu = true;
            menuNotice = "Connecting to the PC menu...";
            try
            {
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                menuLink = new AndroidJavaObject("com.avtl.beam.PcMenu", activity,
                    selected.ToString(), selectedPc.Id ?? "");
            }
            catch (AndroidJavaException)
            {
                MenuLost("Could not open the PC menu.");
                return;
            }
            RenderMenu();
        }

        void CloseMenu()
        {
            if (menuLink != null)
            {
                menuLink.Call("close");
                menuLink.Dispose();
                menuLink = null;
            }
            options = null;
            menuCode = menuId = menuNotice = null;
            highlighted = requestedMode = 0;
            menuOpen = rememberMode = choosing = firstMenu = legacyMenu = false;
            phone.HideMenu();
        }

        void MenuLost(string reason, bool legacy = false)
        {
            if (selectedPc?.LinkId != null) { LinkLost(reason); return; }
            bool visible = menuOpen;
            CloseMenu();
            if (!visible) return;
            menuOpen = true;
            legacyMenu = legacy;
            menuNotice = reason;
            RenderMenu();
        }

        void PollMenu()
        {
            if (menuLink == null || Time.unscaledTime < nextMenuPoll) return;
            nextMenuPoll = Time.unscaledTime + (live ? 1 : .1f);
            string item;
            while (menuLink != null && (item = menuLink.Call<string>("poll")) != null)
            {
                if (item[0] == '!' || item[0] == '?') { MenuLost(item.Substring(1), item[0] == '?'); return; }
                if (item.StartsWith("#", StringComparison.Ordinal) && item.Length == 13)
                {
                    menuCode = item.Substring(1,4) + " " + item.Substring(5,4) + " " + item.Substring(9,4);
                    menuNotice = null;
                    RenderMenu();
                    continue;
                }
                if (item.StartsWith("@", StringComparison.Ordinal))
                {
                    menuId = item.Substring(1);
                    if (selectedPc.Id == null)
                        selectedPc = new DiscoveredPc(selected, selectedPc.Name, menuId) {
                            LinkId = selectedPc.LinkId, LinkPaired = selectedPc.LinkPaired,
                            RequestedMode = selectedPc.RequestedMode, LinkTag = selectedPc.LinkTag
                        };
                    rememberMode = PlayerPrefs.HasKey(ModeKey);
                    menuCode = null;
                    menuNotice = null;
                    continue;
                }
                var next = JsonUtility.FromJson<PcMenuState>(item);
                if (next == null || menuId == null) { MenuLost("Invalid PC menu response."); return; }
                if (selectedPc.RequestedMode == PcMenuState.Steam && selectedPc.LinkTag?.Length == 32)
                {
                    // Switching to encrypted Direct requires a new transport, not a mode change over this socket.
                    next.direct = false;
                    if (!next.busy && !next.steam) next.message = "SteamVR unavailable. Go back to Computers to use Direct.";
                }
                options = next;
                if (!menuOpen) continue;
                if (choosing)
                {
                    if (next.reply == 0) continue;
                    choosing = false;
                    if (next.start == requestedMode)
                    {
                        BeginVideo();
                        return;
                    }
                    menuNotice = null;
                }
                if (firstMenu)
                {
                    firstMenu = false;
                    int preferred = selectedPc.RequestedMode;
                    if (preferred == 0 && rememberMode) preferred = PlayerPrefs.GetInt(ModeKey, 0);
                    if (preferred != 0 && options.Allows(preferred))
                    {
                        MenuAction(preferred);
                        continue;
                    }
                }
                RenderMenu();
            }
        }

        bool ReturnToMenu(string reason)
        {
            if (menuLink == null || options == null) return false;
            error = null;
            offerManual = choosing = firstMenu = false;
            menuOpen = true;
            menuNotice = reason;
            highlighted = 0;
            RenderMenu();
            return true;
        }

        void SaveMenuChoice()
        {
            if (menuId != null && options != null && !string.IsNullOrEmpty(options.pc))
            {
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
                book.Remember(options.pc,direct:selectedPc.LinkId,server:menuId,headset:menuId,connected:true);
                SaveBook();
#endif
                recent.pcs.RemoveAll(pc => pc.id == menuId);
                recent.pcs.Insert(0, new RecentPc { id = menuId, name = options.pc,
                    tag = selectedPc.LinkId?.Substring(0,32) ?? selectedPc.LinkTag });
                if (recent.pcs.Count > 16) recent.pcs.RemoveAt(16);
                PlayerPrefs.SetString("pc.recent", JsonUtility.ToJson(recent));
                PlayerPrefs.Save();
            }
            if (rememberMode && menuId != null && requestedMode != 0)
            {
                PlayerPrefs.SetInt(ModeKey, requestedMode);
                PlayerPrefs.Save();
            }
        }

        void MenuAction(int choice)
        {
            if (!menuOpen) return;
            switch (choice)
            {
                case 0:
                    if (linkRequest != 0) link?.Confirm(linkRequest, false);
                    CloseMenu();
                    Disconnect();
                    return;
                case -1:
                    if (menuCode == null) return;
                    if (linkRequest != 0) link.Confirm(linkRequest, true);
                    else menuLink.Call("confirm");
                    menuCode = null;
                    menuNotice = "Waiting for approval on the PC...";
                    break;
                case -2:
                    rememberMode = !rememberMode;
                    if (!rememberMode) { PlayerPrefs.DeleteKey(ModeKey); PlayerPrefs.Save(); }
                    break;
                case -3:
                    if (selectedPc.LinkId != null) { CloseMenu(); Disconnect(); return; }
                    OpenMenu();
                    return;
                case -4:
                    if (!legacyMenu) return;
                    CloseMenu();
                    BeginVideo();
                    return;
                default:
                    if (choosing || options == null || !options.Allows(choice)) return;
                    requestedMode = choice == PcMenuState.Resume ? options.active : choice;
                    choosing = true;
                    menuNotice = requestedMode == PcMenuState.Direct ? "Starting Direct..." : "Starting SteamVR...";
                    menuLink.Call("choose", choice);
                    break;
            }
            RenderMenu();
        }

        void RenderMenu()
        {
            if (!menuOpen) return;
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
            panelId=Guid.NewGuid().ToString("N");
#endif
            if (options != null && !options.Allows(highlighted))
                highlighted = options.Allows(options.active) ? options.active :
                    options.Allows(PcMenuState.Direct) ? PcMenuState.Direct :
                    options.Allows(PcMenuState.Steam) ? PcMenuState.Steam : 0;
            string title = options?.pc ?? selectedPc.Name;
            string message = menuNotice ?? options?.message;
            if (linkRoute != null && string.IsNullOrEmpty(message)) message = linkRoute;
            phone.ShowMenu(title, menuCode, choosing ? null : options,
                menuCode != null ? menuNotice : string.IsNullOrEmpty(message) ? "Choose what to stream" : message,
                rememberMode, legacyMenu, MenuAction, menuLink == null && !linkConnecting && selectedPc.LinkId == null);
            Refresh();
        }

        void CycleMenu()
        {
            if (choosing || options == null || options.busy) return;
            int next = highlighted == PcMenuState.Direct ? PcMenuState.Steam : PcMenuState.Direct;
            if (options.Allows(next)) highlighted = next;
            DrawMenuHud();
        }

        void ChooseHighlightedMode()
        {
            if (highlighted != 0 && mode != Tracking.None) MenuAction(highlighted);
        }

        void DrawMenuHud()
        {
            string title = options?.pc ?? selectedPc.Name;
            if (menuCode != null || options == null || choosing || highlighted == 0)
            {
                hud.text = "ALVR  /  BEAM\n" + (menuCode != null ? "Compare codes on the Beam and PC" :
                    menuNotice ?? options?.message ?? "Check Beam Pro");
                return;
            }
            string Row(int value) => !options.Allows(value) ? "" :
                "\n" + (highlighted == value ? "> " : "") + PcMenuState.ActionTitle(value, options.active == value);
            hud.text = title + Row(PcMenuState.Direct) + Row(PcMenuState.Steam)
                + "\n+/- select  |  Multi confirm";
        }
    }
}
