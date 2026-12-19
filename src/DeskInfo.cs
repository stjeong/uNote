using System.Runtime.InteropServices;
using System.Text;

namespace uNote;

/// <summary>
/// Tells DeskInfo that this program runs, and that it has ended, with WM_COPYDATA to the window of
/// DeskInfo. That window is known from the message DeskInfo sends about its theme, which carries the
/// handle: the answer to the question asked at the start, or a change of its setting later on.
/// </summary>
internal static class DeskInfo
{
    // As DeskInfo defines them: the command is in dwData, the data is JSON in UTF-8.
    private const int CMD_ADD_PROGRAM = 1;   // { "name": "<program name>", "pid": <process id> }
    private const int CMD_DEL_PROGRAM = 2;   // { "pid": <process id> }
    private const int WM_COPYDATA = 0x004A;

    /// <summary>The window of DeskInfo, as its last message about the theme gave it. 0: not heard of yet.</summary>
    public static nint Window { get; private set; }

    /// <summary>The window that was told that this program runs. 0: none.</summary>
    private static nint _addedTo;

    /// <summary>
    /// Takes the handle that came with the message about the theme, and tells that window that this
    /// program runs, unless it was told already. A DeskInfo that was started again is told again.
    /// </summary>
    public static void SetWindow(nint window)
    {
        if (window == 0 || !IsWindow(window))
            return;

        Window = window;
        if (_addedTo != window && Send(window, CMD_ADD_PROGRAM, $"{{\"name\":\"uNote\",\"pid\":{Environment.ProcessId}}}"))
            _addedTo = window;
    }

    /// <summary>Called when the program ends. Nothing to take back if nothing was added.</summary>
    public static void DeleteProgram()
    {
        nint window = _addedTo;
        _addedTo = 0;
        if (window != 0 && IsWindow(window))
            Send(window, CMD_DEL_PROGRAM, $"{{\"pid\":{Environment.ProcessId}}}");
    }

    /// <summary>True if DeskInfo did what was asked.</summary>
    private static bool Send(nint window, int command, string json)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        nint buffer = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, buffer, bytes.Length);
            var data = new COPYDATASTRUCT { dwData = command, cbData = bytes.Length, lpData = buffer };
            // Not for ever: a DeskInfo that hangs is passed over.
            const uint AbortIfHung = 0x0002;
            return SendMessageTimeout(window, WM_COPYDATA, 0, ref data, AbortIfHung, 2000, out nint result) != 0 && result == 1;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct COPYDATASTRUCT
    {
        public nint dwData;
        public int cbData;
        public nint lpData;
    }

    [DllImport("user32.dll")]
    private static extern bool IsWindow(nint window);

    [DllImport("user32.dll")]
    private static extern nint SendMessageTimeout(nint window, int message, nint wParam, ref COPYDATASTRUCT lParam,
        uint flags, uint timeout, out nint result);
}
