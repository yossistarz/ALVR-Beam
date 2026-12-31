#nullable enable
using System;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;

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
            public string Name = "", Directory = "", Interface = "", Coordinator = "";
            public string[] Providers = { "lan", "tailscale" };
            public string[] STUN = { "stun:stun.cloudflare.com:3478" };
#if WINDOWS
            public bool SharedTailnet;
#endif
        }

        [Serializable]
        internal sealed class Message
        {
            public string Type = "", ID = "", Name = "", Code = "", Route = "";
            public bool Paired = false;
            public ulong Request = 0;
        }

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
