using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Avtl;

// The video worker reports the current source; the UI may claim one launch
// per continuous waiting period, never one per ALVR session notification.
internal sealed class DirectAppFallback
{
    internal const int GraceMs = 2500;
    private long waitingSince, attempted;

    internal void Frame(bool waiting,long now)
    {
        if (waiting) Interlocked.CompareExchange(ref waitingSince,now,0);
        else Volatile.Write(ref waitingSince,0);
    }

    internal void Reset() => Volatile.Write(ref waitingSince,0);
    internal bool StillWaiting(long since) => since != 0 && Volatile.Read(ref waitingSince) == since;

    internal long Claim(long now)
    {
        long since = Volatile.Read(ref waitingSince);
        if (since == 0 || since == attempted || now - since < GraceMs) return 0;
        attempted = since;
        return since;
    }

    internal void ManualStart() => attempted = Volatile.Read(ref waitingSince);
}

internal sealed record DirectAppSettings(string? Executable = null,bool Enabled = false)
{
    private SafeProcessHandle? batch;

    internal static DirectAppSettings Load(string path)
    {
        if (!File.Exists(path)) return new();
        var settings = JsonSerializer.Deserialize<DirectAppSettings>(File.ReadAllText(path));
        return settings != null && Valid(settings.Executable) ? settings : new();
    }

    internal static bool Valid(string? file) => !string.IsNullOrWhiteSpace(file) &&
        Path.IsPathFullyQualified(file) && Path.GetPathRoot(file)?.Length == 3 &&
        file.IndexOfAny(Path.GetInvalidPathChars()) < 0 && file.IndexOf(':',2) < 0 &&
        (string.Equals(Path.GetExtension(file),".exe",StringComparison.OrdinalIgnoreCase) || IsBatch(file)) &&
        !string.Equals(Path.GetFileName(file),"AVTL.Streamer.exe",StringComparison.OrdinalIgnoreCase);

    private static bool IsBatch(string file) => Path.GetExtension(file).Equals(".bat",StringComparison.OrdinalIgnoreCase);

    internal void Save(string path)
    {
        if (!Valid(Executable)) throw new InvalidDataException("Choose a local .exe or .bat file.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path,JsonSerializer.Serialize(this));
    }

    internal bool Start(Func<bool>? stillNeeded = null)
    {
        if (!Valid(Executable) || !File.Exists(Executable))
            throw new FileNotFoundException("Choose an installed Direct application.");
        if (IsBatch(Executable))
        {
            if (batch != null && WaitForSingleObject(batch,0) != 0) return false;
            batch?.Dispose();
            batch = null;
            // Expand once inside quotes so spaces, percent signs and shell metacharacters stay in the filename.
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"cmd.exe"),
                "/d /v:off /s /c \"\"%ALVR_BEAM_BATCH%\"\"") {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(Executable)!
            };
            info.Environment["ALVR_BEAM_BATCH"] = Executable;
            if (stillNeeded?.Invoke() == false) return false;
            batch = StartIsolated(info);
            return true;
        }
        var running = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Executable));
        try
        {
            foreach (var process in running)
            {
                try
                {
                    if (Executable.Equals(process.MainModule?.FileName,StringComparison.OrdinalIgnoreCase)) return false;
                }
                catch (InvalidOperationException) when (process.HasExited) { }
            }
        }
        finally { foreach (var process in running) process.Dispose(); }
        if (stillNeeded?.Invoke() == false) return false;
        using var app = StartIsolated(new ProcessStartInfo(Executable) {
            UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(Executable)!
        });
        return true;
    }

    // A producer can outlive multiple streams and Streamer instances. Explicitly
    // disable handle inheritance, including for cmd.exe and its descendants.
    private static SafeProcessHandle StartIsolated(ProcessStartInfo info)
    {
        var startup = new StartupInfo { size = Marshal.SizeOf<StartupInfo>() };
        var command = new StringBuilder($"\"{info.FileName}\" {info.Arguments}");
        string? environment = null;
        if (info.Arguments.Length > 0)
        {
            var block = new StringBuilder();
            foreach (var pair in info.Environment.OrderBy(p => p.Key,StringComparer.OrdinalIgnoreCase))
                if (pair.Value != null) block.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
            environment = block.Append('\0').ToString();
        }
        if (!CreateProcessW(info.FileName,command,0,0,false,0x400,environment,info.WorkingDirectory,
            ref startup,out var created))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        CloseHandle(created.thread);
        return new SafeProcessHandle(created.process,true);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int size;
        public nint reserved, desktop, title;
        public int x, y, width, height, columns, rows, fill, flags;
        public short show, reservedSize;
        public nint reservedData, stdin, stdout, stderr;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo { public nint process, thread; public int pid, tid; }

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    private static extern bool CreateProcessW(string path,StringBuilder command,nint processAttributes,
        nint threadAttributes,bool inheritHandles,uint flags,string? environment,string directory,
        ref StartupInfo startup,out ProcessInfo created);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeProcessHandle handle,uint timeout);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
}
