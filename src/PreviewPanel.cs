using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Markdig;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace uNote;

/// <summary>Shows Markdown rendered as HTML.</summary>
[DesignerCategory("Code")]
internal sealed class PreviewPanel : Panel
{
    /// <summary>Virtual host that serves the folder of the previewed file, so relative image paths work.</summary>
    private const string DocumentHost = "unote.doc";

    private static readonly MarkdownPipeline Pipeline =
        new MarkdownPipelineBuilder().UseAdvancedExtensions().Build();

    // AllowExternalDrop off: a file dropped on the preview goes to the main form, like anywhere else.
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill, AllowExternalDrop = false };
    private readonly Label _message = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Visible = false };
    private Task<bool>? _ready;
    private int _request;
    private object? _shownDocument;
    private string? _mappedFolder;

    /// <summary>Ctrl+Shift+P was pressed while the preview had the focus.</summary>
    public event Action? ToggleRequested;

    public PreviewPanel()
    {
        // Keys pressed inside the web view do not reach the form, except that the control reports
        // those pressed with Ctrl or Alt through KeyDown.
        _web.KeyDown += (_, e) =>
        {
            if (e.KeyData == (Keys.Control | Keys.Shift | Keys.P))
            {
                e.Handled = true;
                ToggleRequested?.Invoke();
            }
        };
        Controls.Add(_web);
        Controls.Add(_message);
    }

    /// <summary>
    /// Renders the Markdown. The scroll position is kept while <paramref name="document"/> stays the same
    /// object, and goes back to the top when it changes.
    /// </summary>
    /// <param name="folder">Folder that relative links in the Markdown refer to.</param>
    /// <param name="xml">The text is XML, shown as an indented outline of its tags, and not Markdown.</param>
    public async Task ShowAsync(object document, string markdown, string? folder, bool xml = false)
    {
        int request = ++_request;
        _ready ??= InitializeAsync();
        if (!await _ready || request != _request || IsDisposed)
            return;

        CoreWebView2 core = _web.CoreWebView2;
        if (!string.Equals(folder, _mappedFolder, StringComparison.OrdinalIgnoreCase))
        {
            if (_mappedFolder is not null)
                core.ClearVirtualHostNameToFolderMapping(DocumentHost);
            _mappedFolder = null;
            if (folder is not null && Directory.Exists(folder))
            {
                core.SetVirtualHostNameToFolderMapping(DocumentHost, folder, CoreWebView2HostResourceAccessKind.Allow);
                _mappedFolder = folder;
            }
        }

        var payload = new
        {
            html = xml ? XmlOutline.ToHtml(markdown) : Markdown.ToHtml(markdown, Pipeline),
            reset = !ReferenceEquals(document, _shownDocument),
        };
        _shownDocument = document;
        core.PostWebMessageAsJson(JsonSerializer.Serialize(payload));
    }

    private async Task<bool> InitializeAsync()
    {
        try
        {
            await _web.EnsureCoreWebView2Async(await WebEnvironment.GetAsync());

            CoreWebView2 core = _web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsStatusBarEnabled = false;

            var loaded = new TaskCompletionSource<bool>();
            void OnCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
            {
                core.NavigationCompleted -= OnCompleted;
                loaded.TrySetResult(e.IsSuccess);
            }
            core.NavigationCompleted += OnCompleted;
            core.NavigateToString(BuildShell());
            if (!await loaded.Task)
                throw new InvalidOperationException("미리 보기 페이지를 불러오지 못했습니다.");

            // From here on the page only changes through messages. Links open in the default browser.
            core.NavigationStarting += (_, e) =>
            {
                e.Cancel = true;
                OpenExternal(e.Uri);
            };
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                OpenExternal(e.Uri);
            };
            return true;
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException or InvalidOperationException
                                       or IOException or UnauthorizedAccessException)
        {
            _web.Visible = false;
            _message.Text = ex is WebView2RuntimeNotFoundException
                ? "미리 보기를 사용하려면 Microsoft Edge WebView2 런타임이 필요합니다."
                : $"미리 보기를 시작할 수 없습니다.\n\n{ex.Message}";
            _message.Visible = true;
            return false;
        }
    }

    private static void OpenExternal(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) || uri.Host == DocumentHost)
            return;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeMailto)
            return;

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            // No program is registered for the link.
        }
    }

    /// <summary>
    /// The page that receives rendered HTML as messages. Its content security policy allows no script
    /// except its own, so scripts and event handlers inside a Markdown file do not run.
    /// </summary>
    private static string BuildShell()
    {
        string nonce = Guid.NewGuid().ToString("N");
        return $$"""
            <!DOCTYPE html>
            <html>
            <head>
            <meta charset="utf-8">
            <meta http-equiv="Content-Security-Policy"
                  content="default-src 'none'; img-src https: http: data:; style-src 'unsafe-inline'; script-src 'nonce-{{nonce}}'">
            <base href="https://{{DocumentHost}}/">
            <style>
              body { margin: 0; padding: 16px 24px 48px; background: #fff; color: #1f2328;
                     font-family: "Segoe UI", "Malgun Gothic", sans-serif; font-size: 15px; line-height: 1.6;
                     overflow-wrap: break-word; }
              h1, h2, h3, h4, h5, h6 { margin: 1.4em 0 0.6em; line-height: 1.25; font-weight: 600; }
              h1 { font-size: 2em; padding-bottom: 0.3em; border-bottom: 1px solid #d8dee4; }
              h2 { font-size: 1.5em; padding-bottom: 0.3em; border-bottom: 1px solid #d8dee4; }
              h3 { font-size: 1.25em; }
              article > :first-child { margin-top: 0; }
              p, ul, ol, blockquote, pre, table { margin: 0 0 1em; }
              a { color: #0969da; text-decoration: none; }
              a:hover { text-decoration: underline; }
              code, pre { font-family: Consolas, "Malgun Gothic", monospace; font-size: 0.9em; }
              code { padding: 0.15em 0.35em; background: #eff1f3; border-radius: 4px; }
              pre { padding: 12px 16px; overflow: auto; background: #f6f8fa; border-radius: 6px; line-height: 1.45; }
              pre code { padding: 0; background: none; font-size: 1em; }
              blockquote { padding: 0 1em; color: #59636e; border-left: 4px solid #d0d7de; }
              table { border-collapse: collapse; display: block; overflow: auto; }
              th, td { padding: 6px 13px; border: 1px solid #d0d7de; }
              th { background: #f6f8fa; font-weight: 600; }
              hr { height: 1px; margin: 1.5em 0; border: 0; background: #d0d7de; }
              img { max-width: 100%; }
              li.task-list-item { list-style: none; }
              li.task-list-item input { margin: 0 0.4em 0 -1.4em; }
              .xml { font-family: Consolas, "Malgun Gothic", monospace; font-size: 14px; line-height: 1.5;
                     white-space: nowrap; }
              .xml .x-e .x-e, .xml .x-e .x-c, .xml .x-e .x-i
                { margin-left: 0.5em; padding-left: 1.5em; border-left: 1px dotted #c8d1da; }
              .x-p { color: #6e7781; }
              .x-n { color: #116329; font-weight: 600; }
              .x-a { color: #953800; }
              .x-v { color: #0a3069; }
              .x-t { color: #1f2328; }
              .x-d { color: #6639ba; white-space: pre; }
              .x-c { color: #8c959f; white-space: pre; }
              .x-i { color: #8250df; }
              .x-err { margin: 0 0 12px; padding: 8px 12px; color: #82071e; background: #ffebe9;
                       border: 1px solid #ff8182; border-radius: 6px; }
            </style>
            </head>
            <body>
            <article id="content"></article>
            <script nonce="{{nonce}}">
              const content = document.getElementById('content');
              window.chrome.webview.addEventListener('message', e => {
                content.innerHTML = e.data.html;
                if (e.data.reset) window.scrollTo(0, 0);
              });
              // Links to a heading scroll inside the preview instead of navigating.
              document.addEventListener('click', e => {
                const link = e.target.closest('a');
                const href = link && link.getAttribute('href');
                if (!href || !href.startsWith('#')) return;
                e.preventDefault();
                const target = document.getElementById(decodeURIComponent(href.slice(1)));
                if (target) target.scrollIntoView();
              });
            </script>
            </body>
            </html>
            """;
    }
}
