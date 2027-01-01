#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Avtl
{
    [Serializable]
    public sealed class PcMenuState
    {
        public const byte Status = 0, Direct = 1, Steam = 2, Resume = 3;
        public string pc = "", app = "", message = "";
        public bool direct, steam, busy;
        public int active, start, reply;

        public bool Allows(int choice) => !busy && choice switch
        {
            Direct => direct,
            Steam => steam,
            Resume => active == Direct && direct || active == Steam && steam,
            _ => false
        };

        public static string ActionTitle(int mode, bool resume) => mode == Steam ?
            (resume ? "Resume SteamVR" : "Start SteamVR") :
            (resume ? "Resume Direct Connection" : "Start Direct Connection");
    }

    public sealed class DiscoveredPc
    {
        public readonly string? Id;
        public readonly string Name;
        public readonly IPAddress Address;
        public string? LinkId { get; internal set; }
        public bool LinkPaired { get; internal set; }
        public string? LinkTag { get; internal set; }
        public int ActiveMode { get; internal set; }
        public int RequestedMode { get; internal set; }
        public bool Offline { get; internal set; }
        public bool Known { get; internal set; }
        public string Route { get; internal set; } = "";
        internal readonly HashSet<IPAddress> Routes = new HashSet<IPAddress>();

        public DiscoveredPc(IPAddress address, string name, string? id = null)
        {
            Address = address;
            Routes.Add(address);
            Name = name;
            Id = id;
        }

        public static DiscoveredPc NetworkPeer(string id, string name, bool paired, bool offline, string route) =>
            new DiscoveredPc(DirectLink.Proxy, name) {
                LinkId = id, LinkPaired = paired, Offline = offline, Route = route
            };
    }

    // A discovery tag groups routes for display only. Each connection still
    // verifies the full identity of the selected protocol independently.
    public sealed class PcCard
    {
        public readonly DiscoveredPc? Standard;
        public readonly DiscoveredPc? Link;
        public string Name => (Link?.LinkPaired == true ? Link.Name : Standard?.Name) ?? Link!.Name;
        public string Key => Standard?.Id ?? Link?.LinkId ?? Standard!.Address.ToString();
        public bool Saved => Link?.LinkPaired == true || Standard?.Known == true;
        public bool Online => Standard is { Offline: false } || Link is { Offline: false };
        public bool Remote => Standard is { Offline: false } pc ? Discovery.IsTailAddress(pc.Address) :
            Link?.Route is "tailscale" or "remote" or "http";
        public bool SupportsLink => Link != null || Standard?.LinkTag is not (null or "-");
        public int Active => Standard?.ActiveMode ?? 0;
        public int DefaultMode => Active == PcMenuState.Steam || Remote && Link?.LinkPaired != true
            ? PcMenuState.Steam : PcMenuState.Direct;

        PcCard(DiscoveredPc? standard, DiscoveredPc? link)
        {
            Standard = standard;
            Link = link;
        }

        public static List<PcCard> Group(List<DiscoveredPc> hosts)
        {
            var rows = new List<PcCard>();
            var used = new HashSet<DiscoveredPc>();
            foreach (var host in hosts)
            {
                if (host.LinkId != null) continue;
                DiscoveredPc? link = null;
                if (host.LinkTag is { Length: 32 } tag &&
                    !hosts.Exists(h => h != host && h.LinkTag == tag && h.Id != host.Id))
                {
                    link = hosts.Find(h => h.LinkId?.StartsWith(tag, StringComparison.Ordinal) == true);
                    if (link != null) used.Add(link);
                }
                rows.Add(new PcCard(host, link));
            }
            foreach (var link in hosts)
                if (link.LinkId != null && !used.Contains(link)) rows.Add(new PcCard(null, link));
            rows.Sort((a, b) =>
            {
                int saved = b.Saved.CompareTo(a.Saved);
                if (saved != 0) return saved;
                int online = b.Online.CompareTo(a.Online);
                return online != 0 ? online : string.CompareOrdinal(a.Name, b.Name);
            });
            return rows;
        }

        public DiscoveredPc? Target(int mode, bool legacy = false)
        {
            if (mode != PcMenuState.Direct && mode != PcMenuState.Steam) return null;
            var route = mode == PcMenuState.Direct && SupportsLink && !legacy ? Link : Standard;
            if (route == null || route.Offline) return null;
            return new DiscoveredPc(route.Address, Name, Standard?.Id)
            {
                LinkId = route.LinkId,
                LinkPaired = route.LinkPaired,
                Route = route.Route,
                RequestedMode = mode,
                LinkTag = Standard?.LinkTag
            };
        }
    }

    public static class Discovery
    {
        public const int Port = 9946;
        public const string Query = "AVTL/1 DISCOVER";
        public const string Prefix = "AVTL/1 PC ";
        public const string IdentityQuery = "AVTL/2 DISCOVER";
        public const string IdentityPrefix = "AVTL/2 PC ";
        public const string CatalogQuery = "AVTL/3 DISCOVER";
        public const string CatalogPrefix = "AVTL/3 PC ";
        public const int CatalogLimit = 144;
        public const string Announcement = "AVTL/2 HERE ";
        public const string DirectRoute = "DIRECT", RelayRoute = "RELAY", UnknownRoute = "VPN";
        public static string RouteLabel(string route) => route switch
        {
            DirectRoute => "Tailscale Direct",
            RelayRoute => "Tailscale Relay",
            UnknownRoute => "Tailscale",
            _ => "Local"
        };

        public static bool IsTailAddress(IPAddress address) =>
            address.AddressFamily == AddressFamily.InterNetwork && (HostNumber(address) & 0xffc00000u) == 0x64400000u;
        public const string Waiting = "AVTL/1 WAIT ";
        public const string Declined = "AVTL/1 DECLINE ";
        public const string View = "AVTL/1 VIEW";
        public const string Game = "AVTL/1 GAME";
        public const string Desktop = "AVTL/1 DESKTOP";

        public static string? WaitingClient(byte[] bytes)
        {
            if (bytes.Length != Waiting.Length + 11) return null;
            string text = Encoding.ASCII.GetString(bytes);
            if (!text.StartsWith(Waiting, StringComparison.Ordinal) || !text.EndsWith(".client", StringComparison.Ordinal))
                return null;
            string id = text.Substring(Waiting.Length);
            for (int i = 0; i < 4; i++) if (id[i] < '0' || id[i] > '9') return null;
            return id;
        }

        public static bool TryAddress(string input, out IPAddress ip)
        {
            ip = IPAddress.None;
            string text = input.Trim();
            if (!IPAddress.TryParse(text, out var parsed) || parsed.AddressFamily != AddressFamily.InterNetwork
                || parsed.ToString() != text || IPAddress.IsLoopback(parsed)) return false;
            byte[] bytes = parsed.GetAddressBytes();
            if (bytes[0] == 0 || bytes[0] >= 224) return false;
            ip = parsed;
            return true;
        }

        public static uint HostNumber(IPAddress ip)
        {
            var b = ip.GetAddressBytes();
            return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        }

        public static string? ParseReply(byte[] reply)
        {
            if (reply.Length <= Prefix.Length || reply.Length > Prefix.Length + 63) return null;
            string text = Encoding.UTF8.GetString(reply);
            if (!text.StartsWith(Prefix, StringComparison.Ordinal)) return null;
            string name = text.Substring(Prefix.Length);
            foreach (char c in name)
                if (!char.IsLetterOrDigit(c) && c != '-' && c != '_') return null;
            return name;
        }

        public static DiscoveredPc? ParseHost(IPAddress address, byte[] reply)
        {
            if (reply.Length > CatalogLimit) return null;
            string text = Encoding.UTF8.GetString(reply);
            string? id = null;
            if (text.StartsWith(CatalogPrefix, StringComparison.Ordinal))
            {
                var fields = text.Substring(CatalogPrefix.Length).Split(' ');
                if (fields.Length != 4 || !Guid.TryParseExact(fields[0], "N", out var server) || server == Guid.Empty ||
                    fields[0].Length != 32 || fields[2].Length != 1 || fields[2][0] < '0' || fields[2][0] > '2' ||
                    (fields[1] != "-" && (fields[1].Length != 32 || !Guid.TryParseExact(fields[1], "N", out _))))
                    return null;
                var label = ParseReply(Encoding.UTF8.GetBytes(Prefix + fields[3]));
                return label == null ? null : new DiscoveredPc(address, label, server.ToString("N"))
                {
                    LinkTag = fields[1].ToLowerInvariant(),
                    ActiveMode = fields[2][0] - '0'
                };
            }
            if (text.StartsWith(IdentityPrefix, StringComparison.Ordinal))
            {
                var parts = text.Substring(IdentityPrefix.Length).Split(' ');
                if (parts.Length != 2 || !Guid.TryParseExact(parts[0], "N", out var parsed) ||
                    parsed == Guid.Empty || parts[0].Length != 32) return null;
                id = parsed.ToString("N");
                reply = Encoding.UTF8.GetBytes(Prefix + parts[1]);
            }
            var name = ParseReply(reply);
            return name == null ? null : new DiscoveredPc(address, name, id);
        }

        public static bool AddHost(List<DiscoveredPc> hosts, DiscoveredPc pc)
        {
            // An older Streamer only supplies an address. Upgrade its row on a v2 reply.
            int index = hosts.FindIndex(h => h.Routes.Contains(pc.Address));
            if (index >= 0 && (pc.Id == null || hosts[index].Id != null))
            {
                var previous = hosts[index];
                if (pc.Id == null || previous.Id != pc.Id || !pc.Address.Equals(previous.Address)) return false;
                if (pc.LinkTag != null && (pc.LinkTag != previous.LinkTag || pc.ActiveMode != previous.ActiveMode))
                {
                    previous.LinkTag = pc.LinkTag;
                    previous.ActiveMode = pc.ActiveMode;
                    return true;
                }
                if (pc.Route == previous.Route) return false;
                previous.Route = pc.Route;
                return true;
            }
            var known = pc.Id == null ? null : hosts.Find(h => h.Id == pc.Id);
            if (known != null)
            {
                if (known.Routes.Count < 16) known.Routes.Add(pc.Address);
                if (known.Route != "" && pc.Route == "")
                {
                    if (pc.LinkTag == null) { pc.LinkTag = known.LinkTag; pc.ActiveMode = known.ActiveMode; }
                    pc.Routes.UnionWith(known.Routes);
                    hosts[hosts.IndexOf(known)] = pc;
                    if (index >= 0) hosts.RemoveAt(index);
                    return true;
                }
                if (index < 0) return false;
                hosts.RemoveAt(index);
            }
            else if (index >= 0) hosts[index] = pc;
            else if (hosts.Count < 8) hosts.Add(pc);
            else return false;
            return true;
        }
    }

    public sealed class TailnetScan : IDisposable
    {
        readonly UdpClient socket;
        readonly Dictionary<IPAddress, string> pending = new Dictionary<IPAddress, string>();

        public TailnetScan(IPAddress local)
        {
            socket = new UdpClient(new IPEndPoint(local, Discovery.Port));
        }

        public bool Poll(out DiscoveredPc? pc)
        {
            pc = null;
            if (socket.Available == 0) return false;
            IPEndPoint sender = new IPEndPoint(IPAddress.Any, 0);
            byte[] data = socket.Receive(ref sender);
            pc = Receive(pending, sender, data, Send);
            return true;
        }

        void Send(IPAddress address)
        {
            byte[] catalog = Encoding.ASCII.GetBytes(Discovery.CatalogQuery);
            socket.Send(catalog, catalog.Length, new IPEndPoint(address, Discovery.Port));
            byte[] query = Encoding.ASCII.GetBytes(Discovery.IdentityQuery);
            socket.Send(query, query.Length, new IPEndPoint(address, Discovery.Port));
        }

        internal static DiscoveredPc? Receive(Dictionary<IPAddress, string> pending, IPEndPoint sender,
            byte[] data, Action<IPAddress> query)
        {
            if (!Discovery.IsTailAddress(sender.Address) || data.Length > Discovery.CatalogLimit) return null;
            string packet = Encoding.ASCII.GetString(data);
            if (packet.StartsWith(Discovery.Announcement, StringComparison.Ordinal))
            {
                string route = packet.Substring(Discovery.Announcement.Length);
                if (route != Discovery.DirectRoute && route != Discovery.RelayRoute && route != Discovery.UnknownRoute)
                    return null;
                if (pending.Count >= 32 && !pending.ContainsKey(sender.Address)) return null;
                pending[sender.Address] = route;
                query(sender.Address);
            }
            else if (sender.Port == Discovery.Port && pending.TryGetValue(sender.Address, out var path))
            {
                var discovered = Discovery.ParseHost(sender.Address, data);
                if (discovered?.Id != null)
                {
                    pending.Remove(sender.Address);
                    discovered.Route = path;
                    return discovered;
                }
            }
            return null;
        }

        public void Dispose() => socket.Dispose();
    }

    // Read-only status on the discovery port. A probe cannot change PC settings or grant trust.
    public sealed class VideoProbe
    {
        const string Prefix = "AVTL/1 VIDEO ";
        public const int MaxEyeWidth = 1920;
        public const string Waiting = "WAIT", Busy = "BUSY", Blocked = "BLOCKED", Unavailable = "UNAVAILABLE";
        public const string Menu = "MENU";
        public readonly string Query = Prefix + Guid.NewGuid().ToString("N");
        readonly string? previous;
        public bool Retrying => previous != null;
        public bool Responded { get; private set; }
        public bool CanSkip => !Responded && !Retrying;
        public string? Server { get; private set; }
        public int SourceLimit { get; private set; }
        public string? Error { get; private set; }

        public VideoProbe(string? previous = null) { this.previous = previous; }

        public static string? Request(byte[] data)
        {
            if (data.Length != Prefix.Length + 32) return null;
            string text = Encoding.ASCII.GetString(data);
            return text.StartsWith(Prefix,StringComparison.Ordinal) &&
                Guid.TryParseExact(text.Substring(Prefix.Length),"N",out _) ? text : null;
        }

        public static string Ready(string server, int limit, bool needsRestart) =>
            (needsRestart ? "RELOAD " : "READY ") + server + " " + limit.ToString(CultureInfo.InvariantCulture);

        public void Receive(string reply)
        {
            if (!reply.StartsWith(Query+" ",StringComparison.Ordinal) || reply.Length > 112) return;
            string status = reply.Substring(Query.Length+1);
            if (status == Menu) Error = "Choose a mode in the PC menu or ALVR Beam Streamer.";
            else if (status == Unavailable) Error = "Direct is unavailable. Check the startup message in ALVR Beam Streamer on the PC.";
            else if (status == Blocked) Error = "Check video compatibility in ALVR Beam Streamer on the PC.";
            else if (status == Busy && !Retrying) Error = "ALVR is busy. Disconnect the other headset and retry.";
            else if (status != Waiting && status != Busy)
            {
                var parts = status.Split(' ');
                if (parts.Length != 3 || (parts[0] != "READY" && parts[0] != "RELOAD") ||
                    !Guid.TryParseExact(parts[1],"N",out _) ||
                    !int.TryParse(parts[2],NumberStyles.None,CultureInfo.InvariantCulture,out int limit) ||
                    (limit != 0 && (limit < 32 || limit > 65535))) return;
                if (parts[1] != previous)
                {
                    if (Retrying && parts[0] == "RELOAD")
                        Error = "Video settings still need a restart. Check ALVR on the PC before retrying.";
                    else
                    {
                        Server = parts[1];
                        SourceLimit = limit;
                    }
                }
            }
            Responded = true;
        }
    }

    public enum OverlayMode { Auto, Show, Hide }

    public sealed class OverlayState
    {
        public OverlayMode Mode { get; set; }
        public bool ShowTargets { get; set; } = true;
        float hideUntil;

        public void Receive(string message, float now)
        {
            if (message == Discovery.Game) hideUntil = now + 2;
            if (message == Discovery.Desktop) hideUntil = 0;
        }

        public bool Visible(float now) => Mode == OverlayMode.Show ||
            (Mode == OverlayMode.Auto && now >= hideUntil);
    }

    public enum Tracking { None, Rotation, Position }

    // Android can deliver down and up in one Unity tick. Keep the trigger down
    // across a SteamVR sample, but release immediately on tracking loss.
    public sealed class Trigger
    {
        const float MinSeconds = .08f;
        bool requested;
        float earliestRelease;
        public bool Pressed { get; private set; }

        public bool Update(bool down, bool tracked, float time)
        {
            requested = tracked && down;
            if (requested && !Pressed) earliestRelease = time + MinSeconds;
            if (!tracked || requested || time >= earliestRelease) Pressed = requested;
            return Pressed;
        }

        public bool Sample(bool tracked, float time) => Update(requested, tracked, time);
    }

    public sealed class GlassesHandoff
    {
        double deadline;
        public bool Paused { get; private set; }

        public void Pause(double now, bool allowHandoff)
        {
            Paused = true;
            deadline = now + (allowHandoff ? .75 : 0);
        }

        public void Resume() => Paused = false;

        public bool EndSession(double now, bool multiResume)
        {
            if (!Paused) return false;
            if (multiResume)
            {
                // The background flag may clear a frame before Android resumes.
                deadline = now + .75;
                return false;
            }
            if (now < deadline) return false;
            Paused = false;
            return true;
        }
    }

    public static class TrackingPolicy
    {
        public static bool UsePosition(bool supported, int preferredDof) => supported && preferredDof != 3;

        public static bool HoldLastView(bool streaming, float secondsSincePose) =>
            streaming && secondsSincePose >= 0 && secondsSincePose < .15f;

        // Separate close and release distances prevent noisy fingertips from double-clicking.
        public static bool Pinched(bool tracked, float meters, bool pressed) =>
            tracked && meters >= 0 && meters < (pressed ? .035f : .022f);

        public static Tracking Resolve(bool orientationValid, bool sixDofActive, bool positionValid)
        {
            if (!orientationValid) return Tracking.None;
            return sixDofActive && positionValid ? Tracking.Position : Tracking.Rotation;
        }
    }
}
