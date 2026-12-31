using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace Avtl
{
    public sealed partial class PhonePanel
    {
        List<PcCard> computers = new List<PcCard>();
        string expanded;
        int chosenMode;
        bool details, reveal, userSelection;
        RectTransform rows;
        float scrollOffset;
        static readonly Color Surface = new Color32(32,33,41,255);
        static readonly Color Selected = new Color32(58,60,73,255);
        float HalfHeight => Mathf.Clamp(360f * Screen.height / Mathf.Max(1, Screen.width),680,900);

        void PositionHeader(bool home)
        {
            brand.rectTransform.anchoredPosition = home ? new Vector2(-207,HalfHeight-84) : new Vector2(0,576);
            brand.rectTransform.sizeDelta = new Vector2(home ? 246 : 640,108);
            brand.fontSize = home ? 29 : 38;
            brand.alignment = home ? TextAnchor.MiddleLeft : TextAnchor.MiddleCenter;
            tracking.rectTransform.anchoredPosition = home ? new Vector2(122,HalfHeight-84) : new Vector2(0,-566);
            tracking.rectTransform.sizeDelta = new Vector2(home ? 416 : 640,108);
            tracking.fontSize = home ? 24 : 30;
            tracking.alignment = home ? TextAnchor.MiddleRight : TextAnchor.MiddleCenter;
        }

        Text Line(Transform parent, string value, float x, float y, int size, Color color, float width,
            bool bold = false, TextAnchor align = TextAnchor.MiddleLeft)
        {
            var text = Label(parent,value,x,y,size,color,bold,width,size+14);
            text.alignment = align;
            text.resizeTextForBestFit = true;
            text.resizeTextMinSize = 19;
            text.resizeTextMaxSize = size;
            return text;
        }

        Image Tile(Transform parent, string title, float x, float y, float width, float height,
            Color background, Action click = null)
        {
            var image = Card(title,x,y,width,height,parent);
            image.color = background;
            if (click != null)
            {
                var button = image.gameObject.AddComponent<Button>();
                button.targetGraphic = image;
                button.onClick.AddListener(() => click());
            }
            return image;
        }

        void Pick(PcCard card)
        {
            expanded = card.Key;
            int saved = PlayerPrefs.GetInt("pc.mode." + card.Key, 0);
            chosenMode = saved == PcMenuState.Direct || saved == PcMenuState.Steam ? saved : card.DefaultMode;
            reveal = true;
        }

        void DrawComputers()
        {
            var current = computers.Find(pc => pc.Key == expanded);
            if (computers.Count != 0 && (current == null || !userSelection && !current.Online))
            {
                current = computers.Find(pc => pc.Online) ?? computers[0];
                Pick(current);
            }
            if (details && current != null) { DrawDetails(current); return; }
            details = false;
            PositionHeader(true);
            float half = HalfHeight;
            Line(panel,"Computers",-106,175-half,54,Ink,448,true);
            var refresh = Tile(panel,"Refresh computers",228,175-half,202,82,Slate,() => { userSelection = false; scan(); });
            Line(refresh.transform,searching ? "Scanning..." : "Refresh",0,0,27,Ink,180,true,TextAnchor.MiddleCenter);
            if (rows != null) scrollOffset = rows.anchoredPosition.y;
            float height = half*2 - 388;
            var viewport = Make<Image>(panel,"Computers list",0,46,660,height);
            viewport.color = Color.clear;
            viewport.gameObject.AddComponent<RectMask2D>();
            var scroll = viewport.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.viewport = viewport.rectTransform;
            rows = new GameObject("PC rows",typeof(RectTransform)).GetComponent<RectTransform>();
            rows.SetParent(viewport.transform,false);
            rows.anchorMin = rows.anchorMax = rows.pivot = new Vector2(.5f,1);
            scroll.content = rows;
            float y = 0, top = 0, bottom = 0;
            foreach (bool saved in new[] {true,false})
            {
                var group = computers.FindAll(pc => pc.Saved == saved);
                if (group.Count == 0) continue;
                if (y > 0) y += 14;
                string title = saved ? "MY PCs" : group.Exists(pc => pc.Remote) ? "OTHER PCs" : "NEW ON WI-FI";
                var heading = Line(rows,title,0,y+27,22,Muted,644,true);
                var count = Line(rows,group.Count.ToString(),0,y+27,22,Muted,644,true,TextAnchor.MiddleRight);
                heading.rectTransform.anchorMin = heading.rectTransform.anchorMax = rows.pivot;
                count.rectTransform.anchorMin = count.rectTransform.anchorMax = rows.pivot;
                y += 58;
                foreach (var pc in group)
                {
                    bool open = current == pc;
                    float h = open ? 454 : 128;
                    if (open) { top = y; bottom = y+h; }
                    DrawComputer(pc,open,y,h);
                    y += h+14;
                }
            }
            rows.sizeDelta = new Vector2(660,Mathf.Max(height,y));
            if (reveal) scrollOffset = Mathf.Clamp(scrollOffset,bottom-height,top);
            reveal = false;
            rows.anchoredPosition = new Vector2(0,Mathf.Clamp(scrollOffset,0,Mathf.Max(0,y-height)));
            if (computers.Count == 0)
                Label(panel,searching ? "Looking for computers on Wi-Fi and Tailscale..." :
                    "No computers found.\nOpen ALVR Beam Streamer on your PC, then refresh.",
                    0,-28,30,Muted,false,600,202);
            var manualPc = Tile(panel,"Enter IP address",-93,half-93,474,92,Slate,() => { manual = true; Draw(); });
            Line(manualPc.transform,"+   Enter IP address",0,0,28,Ink,450,true,TextAnchor.MiddleCenter);
            var about = Tile(panel,"About",245,half-93,170,92,Slate,() => { privacy = true; Draw(); });
            Line(about.transform,"About",0,0,27,Muted,150,true,TextAnchor.MiddleCenter);
        }

        void DrawComputer(PcCard pc, bool open, float y, float height)
        {
            var card = Tile(rows,"Computer",0,y+height/2,660,height,open ? Slate : Surface);
            card.rectTransform.anchorMin = card.rectTransform.anchorMax = rows.pivot;
            var row = Tile(card.transform,"Select " + pc.Name,0,64-height/2,660,128,Color.clear,
                () => { if (!open) { userSelection = true; Pick(pc); Draw(); } });
            var parent = row.transform;
            var icon = Tile(parent,"Computer icon",-266,0,82,82,Selected);
            var tint = open ? Accent : Muted;
            void Bar(float x,float dy,float w,float h)
            {
                var bar = Make<Image>(icon.transform,"Monitor",x,dy,w,h);
                bar.color = tint;
                bar.raycastTarget = false;
            }
            Bar(0,-21,46,4); Bar(0,9,46,4); Bar(-21,-6,4,30); Bar(21,-6,4,30);
            Bar(0,14,4,10); Bar(0,20,26,4);
            Line(parent,pc.Name,30,-23,32,Ink,466,true);
            Tile(parent,"Presence",-195,23,14,14,pc.Online ? Sky : Muted);
            string presence = !pc.Online ? "Offline" : pc.Remote ? "Remote" : "Nearby";
            string state = pc.Active == PcMenuState.Steam ? "SteamVR running" :
                pc.Active == PcMenuState.Direct ? "Direct running" :
                pc.Link?.LinkPaired == true ? "Direct paired" : pc.Saved ? "Known PC" : "Not paired";
            Line(parent,presence + "  /  " + state,45,22,24,Muted,448);
            Line(parent,">",289,0,33,Muted,46,false,TextAnchor.MiddleCenter).transform.localRotation =
                Quaternion.Euler(0,0,open ? -90 : 0);
            if (!open) return;
            var modes = Tile(card.transform,"Stream mode",0,-48,612,100,Night);
            void Mode(int mode, string text, int x)
            {
                bool active = chosenMode == mode;
                var button = Tile(modes.transform,text,x,0,294,86,active ? Selected : Night,
                    () => { userSelection = true; chosenMode = mode; Draw(); });
                Line(button.transform,text,0,0,29,active ? Ink : Muted,266,true,TextAnchor.MiddleCenter);
            }
            Mode(PcMenuState.Direct,"Direct",-150);
            Mode(PcMenuState.Steam,"SteamVR",150);
            bool direct = chosenMode == PcMenuState.Direct;
            var target = pc.Target(chosenMode);
            bool checking = direct && searching && pc.Link == null && pc.Standard?.LinkTag != "-";
            bool pairing = target?.LinkId != null && !target.LinkPaired;
            string network = pc.Remote ? "Remote" : "Wi-Fi";
            string description = !pc.Online ? "Open the Streamer on this PC" :
                checking ? "Checking Direct availability..." :
                target == null ? (direct ? "Direct unavailable / pair on Wi-Fi" : "SteamVR needs a LAN or VPN route") :
                !direct ? (pc.Remote ? "Tailscale" : network) + "  /  SteamVR via ALVR" :
                pairing ? "Wi-Fi  /  One-time network pairing" :
                network + (target.LinkId != null ? "  /  Encrypted Direct" : "  /  Legacy Direct");
            var info = Tile(card.transform,"Connection details",0,50,612,94,Color.clear,() => { details = true; Draw(); });
            Line(info.transform,description,-32,0,24,Muted,530);
            Line(info.transform,"(i)",275,0,27,Sky,58,true,TextAnchor.MiddleCenter);
            bool enabled = target != null && !checking;
            string action = !pc.Online ? "PC offline" : checking ? "Checking..." :
                target == null ? "Unavailable" : pairing ? "Pair for Direct" :
                PcMenuState.ActionTitle(chosenMode,pc.Active == chosenMode);
            var start = Tile(card.transform,action,0,153,612,100,enabled ? Accent : Selected,
                enabled ? () => connect(target) : (Action)null);
            Line(start.transform,action,0,0,30,enabled ? Night : Muted,584,true,TextAnchor.MiddleCenter);
#if AVTL_REPLAY
            if (enabled) Debug.Log($"[AVTL REPLAY] discovered {target.Address} {Screen.width} {Screen.height}");
#endif
        }

        void DrawDetails(PcCard pc)
        {
            Label(panel,"Connection details",0,-411,44,Ink,true);
            Label(panel,pc.Name,0,-310,32,Sky,true);
            string message = chosenMode == PcMenuState.Steam ?
                "SteamVR uses ALVR over Wi-Fi or Tailscale. Direct pairing is not required." :
                pc.SupportsLink ? "Encrypted Direct pairs on your local network. Once paired, you can also connect remotely." :
                "Legacy Direct uses ALVR without encrypted media. Only use it on a trusted network.";
            string route = pc.Standard is { Offline: false } host ? host.Address.ToString() : "";
            if (pc.Link?.LinkPaired == true) route += "   /   Direct paired";
            Label(panel,route,0,-226,25,Muted);
            Label(panel,message + "\n\nPC menu approval, headset trust and keyboard access are separate.",
                0,-28,28,Muted,false,600,324);
            if (chosenMode == PcMenuState.Direct && pc.SupportsLink &&
                pc.Target(PcMenuState.Direct,true) is DiscoveredPc legacy)
                Button("Use legacy Direct (unencrypted)",222,() => { details = false; connect(legacy); });
            Button("Back",382,() => { details = false; Draw(); },true);
        }
    }
}
