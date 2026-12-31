#nullable enable
using System;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace Avtl
{
    internal sealed class DirectLink : IDisposable
    {
        internal static readonly IPAddress Proxy = IPAddress.Parse("127.0.0.2");
        const string Library = "beam_link";
        readonly byte[] buffer = new byte[4096];
        ulong handle;

        [Serializable]
        internal sealed class Settings
        {
            public string Name = "", Directory = "", Interface = "", Coordinator = "", PollingURL = "";
            public string[] Providers = { "lan", "tailscale" };
            public string[] STUN = { "stun:stun.cloudflare.com:3478" };
#if WINDOWS
            public bool SharedTailnet;
#endif
            internal void ApplyService(string? endpoint)
            {
                if (endpoint == null) return;
                Providers = (Providers ?? Array.Empty<string>()).Where(p => p?.Trim() != "http").ToArray();
                PollingURL = endpoint;
            }
        }

        internal sealed class ServiceCheck
        {
            int attempt;
            string? verified, request;
            long expires;
            internal void Cancel() { attempt++; verified = request = null; }
            internal async Task<int?> Check(string id, string url)
            {
                Cancel();
                int current = attempt;
                if (string.IsNullOrEmpty(id) || id.Length > 16 || string.IsNullOrEmpty(url) ||
                    url.Length > 512 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                    uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0 ||
                    url.IndexOfAny(new[] {'?', '#', '\\', '\r', '\n', '\0'}) >= 0) return -1;
                int version;
                try { version = await Task.Run(() => beam_coordinator_check(url)); }
                catch (Exception e) when (e is EntryPointNotFoundException || e is DllNotFoundException) { version = 0; }
                if (attempt != current) return null;
                if (version == 1)
                {
                    verified = url;
                    request = id;
                    expires = System.Diagnostics.Stopwatch.GetTimestamp() + 60L * System.Diagnostics.Stopwatch.Frequency;
                }
                return version;
            }

            internal bool Accept(string id, string value)
            {
                bool ok = value == "" || (value != null && value == verified && id == request &&
                    System.Diagnostics.Stopwatch.GetTimestamp() < expires);
                Cancel();
                return ok;
            }
        }

        [Serializable]
        internal sealed class Message
        {
            public string Type = "", ID = "", Name = "", Code = "", Route = "", URL = "";
            public bool Paired = false;
            public ulong Request = 0;
        }

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int beam_coordinator_check([MarshalAs(UnmanagedType.LPUTF8Str)] string endpoint);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int beam_link_suggestions(ulong handle, ulong request);
        internal bool Suggestions(ulong request) => beam_link_suggestions(handle,request) == 1;
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern ulong beam_link_open([MarshalAs(UnmanagedType.LPUTF8Str)] string settings, int server);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern void beam_link_close(ulong handle);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int beam_link_forget(ulong handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string peer);
        internal bool Forget(string peer) => beam_link_forget(handle, peer) == 1;
#if WINDOWS
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern void beam_link_tailnet(ulong handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string addresses);
        internal void UpdateTailnet(string addresses) => beam_link_tailnet(handle, addresses);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int beam_link_media_port(ulong handle, ushort previous, ushort next);
        internal bool RegisterMedia(ushort previous, ushort next) => beam_link_media_port(handle, previous, next) == 1;
#endif
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int beam_link_enable(ulong handle, int enabled);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int beam_link_start(ulong handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string peer, int pair);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern void beam_link_confirm(ulong handle, ulong request, int allow);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int beam_link_poll(ulong handle, [Out] byte[] data, int capacity);

        internal DirectLink(string settings, bool server)
        {
            handle = beam_link_open(settings, server ? 1 : 0);
            if (handle == 0) throw new InvalidOperationException("Check Direct network settings and private storage.");
        }

        internal bool Start(string peer = "", bool pair = false) => beam_link_start(handle, peer, pair ? 1 : 0) != 0;
        internal bool Enable(bool enabled) => beam_link_enable(handle, enabled ? 1 : 0) != 0;
        internal void Confirm(ulong request, bool allow) => beam_link_confirm(handle, request, allow ? 1 : 0);
        internal string? Poll()
        {
            int count = beam_link_poll(handle, buffer, buffer.Length);
            return count == 0 ? null : Encoding.UTF8.GetString(buffer, 0, count);
        }
        public void Dispose()
        {
            if (handle != 0) beam_link_close(handle);
            handle = 0;
        }
    }
}
