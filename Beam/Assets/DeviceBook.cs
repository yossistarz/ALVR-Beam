#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Avtl
{
    // Local display metadata, never the source of authority for an incoming connection.
    [Serializable]
    public sealed class DeviceBook
    {
        [Serializable]
        public sealed class Entry
        {
            public string id, name, nickname, since, last, direct, server, input, headset, steam;
            public bool[] Grants => new[] { Has(direct), Has(headset) || Has(steam), Has(input) };
            public string Title => Has(nickname) ? nickname : name;
        }

        [Serializable]
        public sealed class Change
        {
            public string id, name, when, what;
        }

        public List<Entry> devices = new List<Entry>();
        public List<Change> history = new List<Change>();
        public List<string> pending = new List<string>();
        public bool Dirty { get; private set; }
        public void Saved() => Dirty = false;
        static bool Has(string value) => !string.IsNullOrEmpty(value);
        static string Now => DateTime.Now.ToString("MMM d, yyyy HH:mm",CultureInfo.InvariantCulture);
        public Entry Find(string id) => devices.Find(d => d.id == id);

        void Record(Entry entry, string action)
        {
            history.Insert(0,new Change { id = entry.id, name = entry.Title, when = Now, what = action });
            Dirty = true;
        }

        public Entry Match(string direct = null, string server = null, string input = null,
            string headset = null, string steam = null) =>
            devices.Find(d => Has(direct) && d.direct == direct || Has(server) && d.server == server ||
                Has(input) && d.input == input || Has(headset) && d.headset == headset || Has(steam) && d.steam == steam);

        // Only combine identities observed together on a confirmed connection.
        public Entry Remember(string name, string direct = null, string server = null, string input = null,
            string headset = null, string steam = null, bool connected = false, bool imported = false)
        {
            var entry = Match(direct,server,input,headset,steam);
            bool added = entry == null;
            if (added)
            {
                entry = new Entry { id = Guid.NewGuid().ToString("N"), name = name,
                    since = imported ? "Previously paired" : Now, last = "Not recorded" };
                devices.Add(entry);
            }
            if (connected)
            {
                var matches = devices.FindAll(d => d != entry && (Has(direct) && d.direct == direct ||
                    Has(server) && d.server == server || Has(input) && d.input == input ||
                    Has(headset) && d.headset == headset || Has(steam) && d.steam == steam));
                foreach (var other in matches)
                {
                    if (!Has(entry.nickname)) entry.nickname = other.nickname;
                    if (!Has(entry.input)) entry.input = other.input;
                    if (!Has(entry.direct)) entry.direct = other.direct;
                    if (!Has(entry.server)) entry.server = other.server;
                    if (!Has(entry.headset)) entry.headset = other.headset;
                    if (!Has(entry.steam)) entry.steam = other.steam;
                    foreach (var change in history) if (change.id == other.id) change.id = entry.id;
                    devices.Remove(other);
                    Dirty = true;
                }
                if (Has(name) && name != entry.name) { entry.name = name; Dirty = true; }
                if (entry.last != Now) { entry.last = Now; Dirty = true; }
            }
            var previous = entry.Grants;
            if (Has(direct) && entry.direct != direct || Has(server) && entry.server != server ||
                Has(input) && entry.input != input || Has(headset) && entry.headset != headset ||
                Has(steam) && entry.steam != steam) Dirty = true;
            if (Has(direct)) entry.direct = direct;
            if (Has(server)) entry.server = server;
            if (Has(input)) entry.input = input;
            if (Has(headset)) entry.headset = headset;
            if (Has(steam)) entry.steam = steam;
            if (added) Record(entry,imported ? "Imported pairing" : "Paired");
            else
            {
                var current = entry.Grants;
                for (int i = 0; i < current.Length; i++)
                    if (!previous[i] && current[i]) Record(entry,GrantName(i) + " granted");
            }
            return entry;
        }

        static string GrantName(int i) => i == 0 ? "Direct pairing" : i == 1 ? "ALVR trust" : "PC input";

        public void Rename(Entry d, string value)
        {
            string alias = value?.Trim();
            if (!Has(alias) || alias.Length > 32 || alias.Any(char.IsControl)) return;
            d.nickname = alias;
            Dirty = true;
        }

        public void Revoke(Entry d, int grant)
        {
            if (grant < -1 || grant > 2 || !devices.Contains(d)) return;
            if (grant == -1 || grant == 0) d.direct = null;
            if (grant == -1 || grant == 1) d.headset = d.steam = null;
            if (grant == -1 || grant == 2) d.input = null;
            if (!d.Grants.Any(g => g))
            {
                Record(d,"Forgotten");
                devices.Remove(d);
            }
            else Record(d,GrantName(grant) + " revoked");
        }

        public void QueueRemoval(string key)
        {
            if (pending.Contains(key)) return;
            pending.Add(key);
            Dirty = true;
        }

        public void Applied(string key)
        {
            if (pending.Remove(key)) Dirty = true;
        }
    }
}
