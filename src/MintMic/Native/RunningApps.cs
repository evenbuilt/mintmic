using System.Runtime.InteropServices;

namespace MintMic.Native;

/// <summary>
/// The names of running programs, from Windows' own list. No program is opened, read or touched in any way,
/// so games and their anti-cheat never notice.
/// </summary>
public static class RunningApps
{
    public const int MaxName = 100;

    /// <summary>"game.exe" from whatever was typed or picked. Null if it can't be the name of a program.</summary>
    public static string? Clean(string? name)
    {
        var t = System.IO.Path.GetFileName((name ?? "").Trim().Trim('"'));
        if (t.Length == 0 || t.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0) return null;
        if (!t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) t += ".exe";
        return t.Length is > 4 and <= MaxName ? t : null;
    }

    /// <summary>Which of these programs are running.</summary>
    public static HashSet<string> Which(IReadOnlyList<string> names)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Each((_, name) =>
        {
            foreach (var n in names)
                if (name.Equals(n, StringComparison.OrdinalIgnoreCase)) found.Add(n);
        });
        return found;
    }

    /// <summary>Programs with a window right now, for picking one. MintMic and Windows' own shell are left out.</summary>
    public static List<string> WithWindows()
    {
        var owners = new HashSet<uint>();
        EnumWindows((h, _) =>
        {
            if (IsWindowVisible(h) && GetWindowTextLengthW(h) > 0)
            {
                GetWindowThreadProcessId(h, out uint pid);
                owners.Add(pid);
            }
            return true;
        }, IntPtr.Zero);
        owners.Remove((uint)Environment.ProcessId);
        var list = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        Each((pid, name) => { if (owners.Contains(pid)) list.Add(name.ToString()); });
        list.ExceptWith(new[] { "explorer.exe", "ApplicationFrameHost.exe", "TextInputHost.exe", "SystemSettings.exe", "ShellExperienceHost.exe", "MintMic.exe" });
        return list.ToList();
    }

    delegate void Visit(uint pid, ReadOnlySpan<char> name);

    static unsafe void Each(Visit visit)
    {
        nint list = CreateToolhelp32Snapshot(2 /* processes */, 0);
        if (list == -1) return;
        try
        {
            var e = new Entry { Size = (uint)sizeof(Entry) };
            for (bool more = Process32FirstW(list, &e); more; more = Process32NextW(list, &e))
                visit(e.Pid, MemoryMarshal.CreateReadOnlySpanFromNullTerminated(e.Name));
        }
        finally { CloseHandle(list); }
    }

    [StructLayout(LayoutKind.Sequential)]
    unsafe struct Entry
    {
        public uint Size, Usage, Pid;
        public nuint Heap;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        public fixed char Name[260];
    }

    delegate bool WindowVisit(IntPtr window, IntPtr data);

    [DllImport("kernel32.dll")] static extern nint CreateToolhelp32Snapshot(uint what, uint pid);
    [DllImport("kernel32.dll")] static extern unsafe bool Process32FirstW(nint list, Entry* e);
    [DllImport("kernel32.dll")] static extern unsafe bool Process32NextW(nint list, Entry* e);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint h);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowVisit visit, IntPtr data);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern int GetWindowTextLengthW(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
}
