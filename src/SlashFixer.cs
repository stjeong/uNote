using System.Runtime.InteropServices;

namespace uNote;

/// <summary>
/// While it exists, turns '/' into '\' in the file name box of the open or save dialog that is showing.
/// The Windows dialogs reject a full path written with '/', such as "C:/Users/me/.gitconfig".
/// </summary>
internal sealed class SlashFixer : IDisposable
{
    // Control ids of the file name box in the open and the save dialog.
    private const int OpenNameBox = 1148;
    private const int SaveNameBox = 1001;

    private const int EM_GETSEL = 0x00B0;
    private const int EM_SETSEL = 0x00B1;

    // Timer messages are still delivered while a dialog runs its own message loop.
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 100 };

    public SlashFixer()
    {
        _timer.Tick += (_, _) => Fix();
        _timer.Start();
    }

    public void Dispose() => _timer.Dispose();

    private static void Fix()
    {
        IntPtr dialog = GetActiveWindow();
        if (dialog == IntPtr.Zero)
            return;

        EnumChildWindows(dialog, static (child, _) =>
        {
            if (GetDlgCtrlID(child) is not (OpenNameBox or SaveNameBox))
                return true;

            var className = new char[16];
            int classLength = GetClassName(child, className, className.Length);
            if (!new string(className, 0, classLength).Equals("Edit", StringComparison.OrdinalIgnoreCase))
                return true;

            var buffer = new char[GetWindowTextLength(child) + 1];
            string text = new(buffer, 0, GetWindowText(child, buffer, buffer.Length));

            // An address such as https://... is left as it is.
            if (text.Contains('/') && !text.Contains("://"))
            {
                SendMessage(child, EM_GETSEL, out int start, out int end);
                SetWindowText(child, text.Replace('/', '\\'));
                SendMessage(child, EM_SETSEL, start, end);
            }
            return false;
        }, IntPtr.Zero);
    }

    private delegate bool EnumChildProc(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern IntPtr GetActiveWindow();

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumChildProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern int GetDlgCtrlID(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, [Out] char[] name, int capacity);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, [Out] char[] text, int capacity);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetWindowText(IntPtr window, string text);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr window, int message, out int wParam, out int lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr window, int message, nint wParam, nint lParam);
}
