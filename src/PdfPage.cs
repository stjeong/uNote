using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace uNote;

/// <summary>The WebView2 environment shared by every web view of the program.</summary>
internal static class WebEnvironment
{
    private static Task<CoreWebView2Environment>? _environment;

    public static Task<CoreWebView2Environment> GetAsync()
    {
        // The default user data folder is next to the exe, which may not be writable.
        string userData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "uNote", "WebView2");
        return _environment ??= CoreWebView2Environment.CreateAsync(null, userData);
    }

    /// <summary>Forgets a failed start, so that the next web view tries again.</summary>
    public static void Reset() => _environment = null;
}

/// <summary>A tab that shows a PDF file with the PDF viewer of WebView2.</summary>
[DesignerCategory("Code")]
internal sealed class PdfPage : TabPage
{
    // AllowExternalDrop off: a file dropped on the viewer goes to the main form, like anywhere else.
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill, AllowExternalDrop = false };
    private readonly Label _message = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Visible = false };

    public string FilePath { get; }
    public string DisplayName { get; }
    public long Length { get; }
    public Control Viewer => _web;

    public PdfPage(string path)
    {
        FilePath = path;
        DisplayName = Path.GetFileName(path);
        Length = new FileInfo(path).Length;
        Text = DisplayName;
        ToolTipText = path;
        Padding = Padding.Empty;
        UseVisualStyleBackColor = true;

        Controls.Add(_web);
        Controls.Add(_message);
        _ = LoadAsync();
    }

    /// <summary>Whether the file has a .pdf extension and starts like a PDF file.</summary>
    public static bool IsPdf(string path)
    {
        if (!Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            return false;

        // The header may follow a few other bytes, but has to be within the first 1024.
        var head = new byte[1024];
        int count;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            count = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        return head.AsSpan(0, count).IndexOf("%PDF-"u8) >= 0;
    }

    private async Task LoadAsync()
    {
        try
        {
            await _web.EnsureCoreWebView2Async(await WebEnvironment.GetAsync());
            if (IsDisposed)
                return;

            CoreWebView2 core = _web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = true;

            string address = new Uri(FilePath).AbsoluteUri;

            // The view stays on its file. Links to web pages open in the default browser.
            core.NavigationStarting += (_, e) =>
            {
                if (SameDocument(e.Uri, address))
                    return;
                e.Cancel = true;
                OpenExternal(e.Uri);
            };
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                OpenExternal(e.Uri);
            };
            core.Navigate(address);
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException or InvalidOperationException
                                       or IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            if (IsDisposed)
                return;
            if (ex is not WebView2RuntimeNotFoundException)
                WebEnvironment.Reset();
            _web.Visible = false;
            _message.Text = ex is WebView2RuntimeNotFoundException
                ? "PDF를 보려면 Microsoft Edge WebView2 런타임이 필요합니다."
                : $"PDF 보기를 시작할 수 없습니다.\n\n{ex.Message}";
            _message.Visible = true;
        }
    }

    /// <summary>Whether the address is the shown file, apart from a position inside it (#page=3).</summary>
    private static bool SameDocument(string address, string document)
    {
        int fragment = address.IndexOf('#');
        if (fragment >= 0)
            address = address[..fragment];
        return string.Equals(address, document, StringComparison.OrdinalIgnoreCase);
    }

    private static void OpenExternal(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri))
            return;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeMailto)
            return;

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
        catch (Win32Exception)
        {
            // No program is registered for the link.
        }
    }
}
