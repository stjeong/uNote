using System.Runtime.InteropServices;
using System.Text;

namespace uNote;

/// <summary>
/// Talks to the uNote windows of other processes, for "uNote.exe /add file": a file that one of them has
/// open is shown there, and another file is opened in a tab of a window that is already running.
/// The windows are found by a property they carry, and asked with WM_COPYDATA.
/// </summary>
internal static class Remote
{
    public const int WM_COPYDATA = 0x004A;

    /// <summary>Asks a window whether its process has the file open. If so, it shows the file.</summary>
    public const int Query = 0x754E0001;
    /// <summary>Asks a window to open the file in a tab and come to the front. No file: only to come to the front.</summary>
    public const int Open = 0x754E0002;
    /// <summary>Asks a window for another window of its process, with the files named, one in a line. No file: an empty window.</summary>
    public const int NewWindow = 0x754E0003;

    private const string Property = "uNote.Window";
    private const int MainWindow = 1;
    private const int OtherWindow = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct COPYDATASTRUCT
    {
        public nint dwData;
        public int cbData;
        public nint lpData;
    }

    private delegate bool EnumWindowsProc(nint window, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetProp(nint window, string name, nint value);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetProp(nint window, string name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint RemoveProp(nint window, string name);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int process);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint window, int command);

    [DllImport("user32.dll")]
    private static extern nint SendMessageTimeout(nint window, int message, nint wParam, ref COPYDATASTRUCT lParam,
        uint flags, uint timeout, out nint result);

    /// <summary>Marks a uNote window so that other processes find it. Called when its handle is made.</summary>
    public static void Mark(nint window, bool main) => SetProp(window, Property, main ? MainWindow : OtherWindow);

    /// <summary>Takes the mark off before the window is destroyed.</summary>
    public static void Unmark(nint window) => RemoveProp(window, Property);

    /// <summary>Brings the window to the front, out of the taskbar if it is minimized.</summary>
    public static void BringToFront(nint window)
    {
        if (IsIconic(window))
            ShowWindow(window, 9); // SW_RESTORE: back to how it was, maximized or not.
        SetForegroundWindow(window);
    }

    /// <summary>
    /// Shows the files in uNote windows that are already running: where a file is open already, or else
    /// in a new tab of the window used last. Returns false if no window is running, or none answered:
    /// the files are then for this process to open.
    /// </summary>
    public static bool TryAdd(IReadOnlyList<string> files)
    {
        // Main windows of other processes, from the front of the screen to the back.
        var windows = new List<nint>();
        uint self = (uint)Environment.ProcessId;
        EnumWindows((window, _) =>
        {
            if (IsWindowVisible(window) && GetProp(window, Property) == MainWindow)
            {
                GetWindowThreadProcessId(window, out uint process);
                if (process != self)
                    windows.Add(window);
            }
            return true;
        }, 0);
        if (windows.Count == 0)
            return false;

        // This process was started by the user, so it may hand the foreground on to the window that answers.
        AllowSetForegroundWindow(-1);

        if (files.Count == 0)
            return windows.Any(window => Send(window, Open, ""));

        bool all = true;
        foreach (string file in files)
        {
            if (!windows.Any(window => Send(window, Query, file)) && !windows.Any(window => Send(window, Open, file)))
                all = false;
        }
        return all;
    }

    /// <summary>
    /// Asks a uNote that is already running, from the same program file, for another window with the
    /// files. Returns false if none runs, or none answered: this process is then the one that runs.
    /// </summary>
    public static bool TryNewWindow(IReadOnlyList<string> files)
    {
        string? program = Environment.ProcessPath;
        if (program is null)
            return false;

        // Main windows of other processes, from the front of the screen to the back.
        var windows = new List<nint>();
        var same = new Dictionary<uint, bool>();
        uint self = (uint)Environment.ProcessId;
        EnumWindows((window, _) =>
        {
            if (IsWindowVisible(window) && GetProp(window, Property) == MainWindow)
            {
                GetWindowThreadProcessId(window, out uint process);
                if (process != self)
                {
                    // Another copy of the program, such as a build for debugging, is left to itself.
                    if (!same.TryGetValue(process, out bool ours))
                        same[process] = ours = string.Equals(PathOf(process), program, StringComparison.OrdinalIgnoreCase);
                    if (ours)
                        windows.Add(window);
                }
            }
            return true;
        }, 0);
        if (windows.Count == 0)
            return false;

        AllowSetForegroundWindow(-1);
        return windows.Any(window => Send(window, NewWindow, string.Join('\n', files)));
    }

    private static string? PathOf(uint process)
    {
        try
        {
            using var other = System.Diagnostics.Process.GetProcessById((int)process);
            return other.MainModule?.FileName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // Gone meanwhile, or not to be looked into.
            return null;
        }
    }

    private static bool Send(nint window, int command, string text)
    {
        byte[] bytes = Encoding.Unicode.GetBytes(text);
        nint buffer = Marshal.AllocHGlobal(Math.Max(bytes.Length, 1));
        try
        {
            Marshal.Copy(bytes, 0, buffer, bytes.Length);
            var data = new COPYDATASTRUCT { dwData = command, cbData = bytes.Length, lpData = buffer };
            // Not for ever: a window that hangs is passed over.
            const uint AbortIfHung = 0x0002;
            return SendMessageTimeout(window, WM_COPYDATA, 0, ref data, AbortIfHung, 5000, out nint result) != 0 && result == 1;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Reads a request sent by <see cref="TryAdd"/>. Null if the message is not one.</summary>
    public static (int Command, string Path)? Read(nint lParam)
    {
        if (lParam == 0)
            return null;

        COPYDATASTRUCT data = Marshal.PtrToStructure<COPYDATASTRUCT>(lParam);
        int command = (int)data.dwData;
        if (command is not (Query or Open or NewWindow) || data.cbData < 0 || data.cbData % 2 != 0 || data.cbData > 0x10000)
            return null;

        string path = data.cbData == 0 || data.lpData == 0 ? "" : Marshal.PtrToStringUni(data.lpData, data.cbData / 2);
        return (command, path);
    }
}
