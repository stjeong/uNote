using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Markdig;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace uNote;

/// <summary>What kind of text a preview is made from.</summary>
internal enum PreviewKind
{
    Markdown,
    Xml,
    Json,
    Html,
}

/// <summary>Shows Markdown rendered as HTML, and XML and JSON as an indented outline.</summary>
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

    /// <summary>
    /// A key was pressed with Ctrl or Alt while the preview had the focus, or F or Esc on their own.
    /// Returns true if it is a shortcut of the program, which the preview then leaves alone.
    /// </summary>
    public event Func<Keys, bool>? ShortcutPressed;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    /// <summary>
    /// Makes everything in the preview larger (1) or smaller (-1) by a step, or sets the normal size (0).
    /// </summary>
    public void Zoom(int direction)
    {
        if (_web.CoreWebView2 is null)
            return;

        double factor = direction == 0 ? 1 : _web.ZoomFactor * (direction > 0 ? ZoomStep : 1 / ZoomStep);
        // Steps that end close to the normal size land on it exactly.
        if (Math.Abs(factor - 1) < 0.02)
            factor = 1;
        _web.ZoomFactor = Math.Clamp(factor, 0.3, 5);
    }

    private const double ZoomStep = 1.1;

    /// <summary>
    /// Selects the next or previous place where the text is in what the preview shows, and scrolls to it.
    /// Returns false if the text is not there, or if nothing is shown yet.
    /// </summary>
    public async Task<bool> FindAsync(string text, bool matchCase, bool backward)
    {
        if (_web.CoreWebView2 is null || !_web.Visible || text.Length == 0)
            return false;

        try
        {
            string script = $"findText({JsonSerializer.Serialize(text)}, {(matchCase ? "true" : "false")}, {(backward ? "true" : "false")})";
            return await _web.CoreWebView2.ExecuteScriptAsync(script) == "true";
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Gives the keyboard focus to the preview.</summary>
    public void FocusView()
    {
        if (_web.Visible)
            _web.Focus();
    }

    public PreviewPanel()
    {
        // Keys pressed inside the web view do not reach the form, except that the control reports
        // those pressed with Ctrl or Alt through KeyDown.
        _web.KeyDown += (_, e) =>
        {
            Keys key = e.KeyCode;
            if (key is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin)
                return;

            // The key was typed into the browser's process, so the modifiers this thread knows of may lag
            // behind: the keys as they are held right now are added.
            Keys modifiers = e.Modifiers;
            if (GetAsyncKeyState((int)Keys.ControlKey) < 0)
                modifiers |= Keys.Control;
            if (GetAsyncKeyState((int)Keys.ShiftKey) < 0)
                modifiers |= Keys.Shift;
            if (GetAsyncKeyState((int)Keys.Menu) < 0)
                modifiers |= Keys.Alt;
            if (ShortcutPressed?.Invoke(key | modifiers) == true)
                e.Handled = true;
        };
        Controls.Add(_web);
        Controls.Add(_message);
    }

    /// <summary>
    /// Renders the Markdown. The scroll position is kept while <paramref name="document"/> stays the same
    /// object, and goes back to the top when it changes.
    /// </summary>
    /// <param name="folder">Folder that relative links in the Markdown refer to.</param>
    /// <param name="kind">What the text is. XML and JSON are shown as an indented outline.</param>
    public async Task ShowAsync(object document, string markdown, string? folder, PreviewKind kind = PreviewKind.Markdown)
    {
        int request = ++_request;
        _ready ??= InitializeAsync();
        if (!await _ready || request != _request || IsDisposed)
            return;

        CoreWebView2 core = _web.CoreWebView2;
        // What shows before the page has drawn, and around it.
        _web.DefaultBackgroundColor = Theme.Pick(Color.White, Color.FromArgb(30, 30, 30));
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
            html = kind switch
            {
                PreviewKind.Xml => XmlOutline.ToHtml(markdown),
                PreviewKind.Json => JsonOutline.ToHtml(markdown),
                PreviewKind.Html => markdown,
                _ => RenderMarkdown(markdown),
            },
            // An HTML file is a page of its own: it is shown in a frame, apart from the styles of the preview.
            page = kind == PreviewKind.Html,
            dark = Theme.Dark,
            reset = !ReferenceEquals(document, _shownDocument),
        };
        _shownDocument = document;
        core.PostWebMessageAsJson(JsonSerializer.Serialize(payload));
    }

    /// <summary>
    /// Renders Markdown with the source line of each block (counted from 0) in a data-line attribute,
    /// which is what the preview is scrolled along with the editor by.
    /// </summary>
    private static string RenderMarkdown(string markdown)
    {
        MarkdownDocument document = Markdown.Parse(markdown, Pipeline);
        foreach (Block block in document.Descendants<Block>())
            block.GetAttributes().AddPropertyIfNotExist("data-line", block.Line.ToString());
        return document.ToHtml(Pipeline);
    }

    /// <summary>The user scrolled the preview: the text line now at its top edge, as <see cref="EditorBox.TopLine"/> counts.</summary>
    public event Action<double>? LineScrolled;

    /// <summary>Scrolls the preview to where the text line is shown.</summary>
    /// <param name="lineCount">Number of lines of the text.</param>
    /// <returns>False if nothing is shown yet, so there was nothing to scroll.</returns>
    public bool ScrollToLine(double line, int lineCount)
    {
        if (_ready is not { IsCompletedSuccessfully: true, Result: true } || _shownDocument is null || IsDisposed)
            return false;
        _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { scroll = line, lines = lineCount }));
        return true;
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
            core.WebMessageReceived += (_, e) =>
            {
                try
                {
                    using JsonDocument message = JsonDocument.Parse(e.WebMessageAsJson);
                    if (message.RootElement.ValueKind != JsonValueKind.Object)
                        return;
                    if (message.RootElement.TryGetProperty("line", out JsonElement line) &&
                        line.ValueKind == JsonValueKind.Number)
                        LineScrolled?.Invoke(line.GetDouble());
                    // Keys without Ctrl or Alt are not reported by the control: the page sends the ones in use.
                    else if (message.RootElement.TryGetProperty("key", out JsonElement key) &&
                             key.ValueKind == JsonValueKind.String)
                    {
                        Keys pressed = key.GetString() switch { "f" => Keys.F, "escape" => Keys.Escape, _ => Keys.None };
                        if (pressed != Keys.None)
                            ShortcutPressed?.Invoke(pressed);
                    }
                }
                catch (JsonException)
                {
                    // Not a message of the preview page.
                }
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
                  content="default-src 'none'; img-src https: http: data:; media-src https: http: data:; font-src https: http: data:; style-src 'unsafe-inline' https: http:; script-src 'nonce-{{nonce}}'">
            <base href="https://{{DocumentHost}}/">
            <style>
              body { margin: 0; padding: 16px 24px 48px; background: #fff; color: #1f2328;
                     font-family: "Segoe UI", "Malgun Gothic", sans-serif; font-size: 15px; line-height: 1.6;
                     overflow-wrap: break-word; }
              body.page { padding: 0; }
              #frame { display: block; width: 100%; border: 0; }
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
              .j-k { color: #0550ae; font-weight: 600; }
              .j-s { color: #0a3069; }
              .j-n { color: #953800; }
              .j-b { color: #cf222e; }
              .j-c { color: #8c959f; }
              .x-err { margin: 0 0 12px; padding: 8px 12px; color: #82071e; background: #ffebe9;
                       border: 1px solid #ff8182; border-radius: 6px; }
              ::highlight(same) { background-color: rgba(255, 190, 0, 0.4); }
              body.dark ::highlight(same) { background-color: rgba(255, 215, 90, 0.35); }
              body.dark { background: #1e1e1e; color: #d6d9dd; color-scheme: dark; }
              body.dark h1, body.dark h2 { border-bottom-color: #3d444d; }
              body.dark a { color: #6cb6ff; }
              body.dark code { background: #343941; }
              body.dark pre { background: #2a2e34; }
              body.dark pre code { background: none; }
              body.dark blockquote { color: #9aa4af; border-left-color: #3d444d; }
              body.dark th, body.dark td { border-color: #3d444d; }
              body.dark th { background: #2a2e34; }
              body.dark hr { background: #3d444d; }
              body.dark .xml .x-e .x-e, body.dark .xml .x-e .x-c, body.dark .xml .x-e .x-i { border-left-color: #4a525c; }
              body.dark .x-p { color: #8b949e; }
              body.dark .x-n { color: #7ee787; }
              body.dark .x-a { color: #ffa657; }
              body.dark .x-v { color: #a5d6ff; }
              body.dark .x-t { color: #d6d9dd; }
              body.dark .x-d { color: #d2a8ff; }
              body.dark .x-c { color: #8b949e; }
              body.dark .x-i { color: #d2a8ff; }
              body.dark .j-k { color: #79c0ff; }
              body.dark .j-s { color: #a5d6ff; }
              body.dark .j-n { color: #ffa657; }
              body.dark .j-b { color: #ff7b72; }
              body.dark .j-c { color: #8b949e; }
              body.dark .x-err { color: #ffb3b3; background: #4a1f1f; border-color: #8a3a3a; }
            </style>
            </head>
            <body>
            <article id="content"></article>
            <script nonce="{{nonce}}">
              const content = document.getElementById('content');
              // Scrolling with the editor: the elements that carry the text line they come from are the
              // fixed points, and positions between them are interpolated.
              let lineCount = 1;
              let quietUntil = 0;
              let pending = false;
              function anchors() {
                const list = [{ line: 0, top: 0 }];
                for (const element of content.querySelectorAll('[data-line]')) {
                  const line = Number(element.dataset.line);
                  const top = element.getBoundingClientRect().top + window.scrollY;
                  const last = list[list.length - 1];
                  if (line > last.line && top > last.top) list.push({ line, top });
                }
                const last = list[list.length - 1];
                const height = document.documentElement.scrollHeight;
                if (lineCount > last.line && height > last.top) list.push({ line: lineCount, top: height });
                return list;
              }
              function convert(value, from, to) {
                const list = anchors();
                let i = 0;
                while (i + 2 < list.length && list[i + 1][from] <= value) i++;
                if (list.length < 2) return 0;
                const a = list[i], b = list[i + 1];
                const part = Math.min(1, Math.max(0, (value - a[from]) / (b[from] - a[from])));
                return a[to] + part * (b[to] - a[to]);
              }
              // F and Esc are keys of the program (full screen). By the key's place, so that it also works
              // while the keyboard is set to Korean.
              function watchKeys(doc) {
                doc.addEventListener('keydown', e => {
                  if (e.ctrlKey || e.altKey || e.metaKey || e.repeat) return;
                  const t = e.target;
                  if (t && (t.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(t.tagName))) return;
                  if (e.code === 'KeyF') window.chrome.webview.postMessage({ key: 'f' });
                  else if (e.code === 'Escape') window.chrome.webview.postMessage({ key: 'escape' });
                });
              }
              watchKeys(document);
              // While text is selected, the other places that read the same are marked. They are ranges
              // given to the browser to paint (CSS highlights): the page itself is not changed.
              let markTimer = 0;
              function markWindow() {
                return (document.body.classList.contains('page') && frame && frame.contentWindow) || window;
              }
              function clearMarks(w) {
                try { if (w.CSS && w.CSS.highlights) w.CSS.highlights.delete('same'); } catch (error) { }
              }
              function markSame() {
                markTimer = 0;
                const w = markWindow();
                clearMarks(w);
                if (!w.CSS || !w.CSS.highlights || !w.Highlight) return;
                const selection = w.getSelection();
                if (!selection || selection.isCollapsed) return;
                // Within one line, not only blanks, and not long.
                const selected = selection.toString();
                if (/[\r\n]/.test(selected) || !selected.trim() || selected.length > 200) return;
                const needle = selected.replace(/\s/g, ' ');

                // All the text in order, with where each piece of it starts: what is selected may run
                // over several pieces (bold inside a sentence, for one).
                const root = w === window ? content : w.document.body;
                if (!root) return;
                const walker = w.document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
                const pieces = [];
                let text = '';
                for (let node = walker.nextNode(); node; node = walker.nextNode()) {
                  const parent = node.parentElement;
                  if (parent && /^(SCRIPT|STYLE)$/.test(parent.tagName)) continue;
                  pieces.push({ node, start: text.length });
                  text += node.data;
                  if (text.length > 2000000) return;
                }
                text = text.replace(/\s/g, ' ');

                const own = selection.rangeCount ? selection.getRangeAt(0) : null;
                const ranges = [];
                let first = 0;
                for (let at = text.indexOf(needle); at >= 0 && ranges.length < 5000; at = text.indexOf(needle, at + needle.length)) {
                  const end = at + needle.length;
                  while (first + 1 < pieces.length && pieces[first + 1].start <= at) first++;
                  let last = first;
                  while (last + 1 < pieces.length && pieces[last + 1].start < end) last++;
                  const range = w.document.createRange();
                  range.setStart(pieces[first].node, at - pieces[first].start);
                  range.setEnd(pieces[last].node, end - pieces[last].start);
                  // The selection itself shows as selected.
                  if (own && range.compareBoundaryPoints(Range.START_TO_START, own) === 0 && range.compareBoundaryPoints(Range.END_TO_END, own) === 0) continue;
                  ranges.push(range);
                }
                try {
                  if (ranges.length) w.CSS.highlights.set('same', new w.Highlight(...ranges));
                } catch (error) { }
              }
              function watchSelection(doc) {
                doc.addEventListener('selectionchange', () => {
                  // Not at every step of dragging over the text: once the selection has settled.
                  clearTimeout(markTimer);
                  markTimer = setTimeout(markSame, 200);
                });
              }
              watchSelection(document);
              // Selects the next or previous place where the text is, going round at the end, and brings it
              // into view. An HTML file is searched in its frame, which this page scrolls.
              function findText(text, matchCase, backward) {
                const inner = document.body.classList.contains('page') && frame && frame.contentWindow;
                const target = inner || window;
                if (!target.find(text, matchCase, backward, true)) return false;
                const selection = target.getSelection();
                if (selection && selection.rangeCount > 0) {
                  const rect = selection.getRangeAt(0).getBoundingClientRect();
                  const top = rect.top + (inner ? frame.getBoundingClientRect().top : 0);
                  if (top < 0 || top + rect.height > window.innerHeight)
                    window.scrollBy(0, top - window.innerHeight / 3);
                }
                return true;
              }
              window.addEventListener('scroll', () => {
                if (pending || performance.now() < quietUntil) return;
                pending = true;
                requestAnimationFrame(() => {
                  pending = false;
                  if (performance.now() < quietUntil) return;
                  window.chrome.webview.postMessage({ line: convert(window.scrollY, 'top', 'line') });
                });
              });
              window.chrome.webview.addEventListener('message', e => {
                if (e.data.lines) lineCount = e.data.lines;
                // Scrolling done here is not reported back as if the user had scrolled.
                quietUntil = performance.now() + 250;
                if (e.data.scroll !== undefined) {
                  window.scrollTo(window.scrollX, convert(e.data.scroll, 'line', 'top'));
                  return;
                }
                document.body.classList.toggle('page', !!e.data.page);
                // An HTML file keeps its own colors: the dark theme is for what the preview styles itself.
                document.body.classList.toggle('dark', !!e.data.dark && !e.data.page);
                if (e.data.page) {
                  showPage(e.data.html);
                } else {
                  frame = null;
                  // The marks point into the text that is replaced.
                  clearMarks(window);
                  content.innerHTML = e.data.html;
                }
                if (e.data.reset) window.scrollTo(0, 0);
              });
              // An HTML file is shown in a frame as tall as its content, so that it is this page that
              // scrolls. Its scripts do not run: the frame is sandboxed, and so is this page's policy.
              let frame = null;
              function fitFrame() {
                if (!frame || !frame.contentDocument || !frame.contentDocument.documentElement) return;
                quietUntil = performance.now() + 250;
                const root = frame.contentDocument.documentElement;
                const height = Math.max(root.scrollHeight, frame.contentDocument.body ? frame.contentDocument.body.scrollHeight : 0);
                frame.style.height = Math.max(height, window.innerHeight) + 'px';
              }
              function showPage(html) {
                if (!frame) {
                  content.innerHTML = '';
                  frame = document.createElement('iframe');
                  frame.id = 'frame';
                  frame.setAttribute('sandbox', 'allow-same-origin');
                  // As tall as its content, so it needs no scroll bar of its own next to the page's.
                  frame.setAttribute('scrolling', 'no');
                  frame.style.height = window.innerHeight + 'px';
                  frame.addEventListener('load', () => {
                    const inner = frame.contentDocument;
                    if (!inner) return;
                    // Measured from a low frame, so that a page shorter than before can shrink.
                    frame.style.height = '0px';
                    fitFrame();
                    new ResizeObserver(fitFrame).observe(inner.documentElement);
                    watchKeys(inner);
                    watchSelection(inner);
                    const markStyle = inner.createElement('style');
                    markStyle.textContent = '::highlight(same) { background-color: rgba(255, 190, 0, 0.4); }';
                    (inner.head || inner.documentElement).appendChild(markStyle);
                    inner.addEventListener('click', e => {
                      const link = e.target.closest && e.target.closest('a[href]');
                      if (!link) return;
                      e.preventDefault();
                      const href = link.getAttribute('href');
                      if (href.startsWith('#')) {
                        const target = inner.getElementById(decodeURIComponent(href.slice(1)));
                        if (target) window.scrollTo(window.scrollX, frame.offsetTop + target.getBoundingClientRect().top);
                      } else {
                        // Refused by the program, which opens web links in the default browser.
                        window.location.href = link.href;
                      }
                    });
                  });
                  content.appendChild(frame);
                }
                frame.srcdoc = html;
              }
              window.addEventListener('resize', fitFrame);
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
