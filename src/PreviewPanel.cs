using System.ComponentModel;
using System.Diagnostics;
using Markdig;
using Markdig.Extensions.AutoIdentifiers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using TinyWebViewClient;

namespace uNote;

/// <summary>What kind of text a preview is made from.</summary>
internal enum PreviewKind
{
    Markdown,
    Xml,
    Json,
    Html,
}

/// <summary>
/// Shows Markdown as a formatted document, and XML and JSON as an indented outline: drawn by the program
/// itself (<see cref="HtmlView"/>). An HTML file is shown by TinyWebView, a viewer without a browser engine
/// that runs as a process of its own (TinyWebView.exe, next to the program). It is started when such a
/// file is previewed and ended when the preview shows something else.
/// </summary>
[DesignerCategory("Code")]
internal sealed class PreviewPanel : Panel
{
    private static readonly MarkdownPipeline Pipeline = BuildPipeline();

    /// <summary>
    /// The headings get their ids the way GitHub makes them, which keeps the letters that are not ASCII:
    /// "예시로 보기" is "#예시로-보기" in a link.
    /// </summary>
    private static MarkdownPipeline BuildPipeline()
    {
        MarkdownPipelineBuilder builder = new MarkdownPipelineBuilder().UseAdvancedExtensions();
        int index = builder.Extensions.FindIndex(extension => extension is AutoIdentifierExtension);
        var identifiers = new AutoIdentifierExtension(AutoIdentifierOptions.GitHub);
        if (index >= 0)
            builder.Extensions[index] = identifiers;
        else
            builder.Extensions.Add(identifiers);
        return builder.Build();
    }

    /// <summary>
    /// A link to a file was clicked in the preview of Markdown: the full path of the file, and the id of
    /// the heading that the link names after "#", or null.
    /// </summary>
    public event Action<string, string?>? FileLinkClicked;

    /// <summary>Scrolls the preview to the heading with the id. False if it shows none with it.</summary>
    public bool ScrollToId(string id) => _web is null && _view.Visible && _view.ScrollToId(id);

    /// <summary>The line of the Markdown, counted from 0, that has the heading with the id. Null if there is none.</summary>
    public static int? HeadingLine(string markdown, string id)
    {
        foreach (HeadingBlock heading in Markdown.Parse(markdown, Pipeline).Descendants<HeadingBlock>())
        {
            if (string.Equals(heading.TryGetAttributes()?.Id, id, StringComparison.OrdinalIgnoreCase))
                return heading.Line;
        }
        return null;
    }

    private readonly HtmlView _view = new() { Dock = DockStyle.Fill };
    /// <summary>The viewer for an HTML file. Null while none is previewed.</summary>
    private TinyWebViewHost? _web;
    private float _webZoom = 1;
    /// <summary>What the viewer shows. Sending the same again would only scroll it back to the top.</summary>
    private string? _webHtml, _webBase;
    private object? _shownDocument;

    /// <summary>
    /// A key was pressed with Ctrl or Alt while the preview had the focus, or F or Esc on their own.
    /// Returns true if it is a shortcut of the program, which the preview then leaves alone.
    /// </summary>
    public event Func<Keys, bool>? ShortcutPressed;

    /// <summary>
    /// Makes everything in the preview larger (1) or smaller (-1) by a step, or sets the normal size (0).
    /// </summary>
    public void Zoom(int direction)
    {
        if (_web is null)
        {
            _view.Zoom(direction);
            return;
        }

        float factor = direction == 0 ? 1 : _webZoom * (direction > 0 ? ZoomStep : 1 / ZoomStep);
        // Steps that end close to the normal size land on it exactly.
        if (Math.Abs(factor - 1) < 0.02f)
            factor = 1;
        _webZoom = Math.Clamp(factor, 0.3f, 5);
        _web.SetZoom(_webZoom);
    }

    private const float ZoomStep = 1.1f;

    /// <summary>
    /// Selects the next or previous place where the text is in what the preview shows, and scrolls to it.
    /// Returns false if the text is not there, or if nothing is shown yet.
    /// </summary>
    public Task<bool> FindAsync(string text, bool matchCase, bool backward)
    {
        if (_web is null)
            return Task.FromResult(_view.Visible && _view.Find(text, matchCase, backward));
        if (!_web.IsReady)
            return Task.FromResult(false);

        // The viewer cannot be told what to look for: it searches with a find box of its own, which is opened.
        _web.Find();
        return Task.FromResult(true);
    }

    /// <summary>Gives the keyboard focus to the preview.</summary>
    public void FocusView()
    {
        if (_web is { Visible: true })
            _web.Focus();
        else if (_view.Visible)
            _view.Focus();
    }

    public PreviewPanel()
    {
        _view.LineScrolled += line => LineScrolled?.Invoke(line);
        _view.ShortcutPressed += keys => ShortcutPressed?.Invoke(keys) == true;
        _view.FileLinkClicked += (path, id) => FileLinkClicked?.Invoke(path, id);
        Controls.Add(_view);
    }

    /// <summary>Makes the viewer. Done when an HTML file is to be shown, and not before.</summary>
    private TinyWebViewHost CreateWeb()
    {
        var web = new TinyWebViewHost { Dock = DockStyle.Fill };
        web.LinkClicked += OpenExternal;
        Controls.Add(web);
        web.BringToFront();
        return web;
    }

    /// <summary>Lets go of the viewer, and with it of the process it runs in.</summary>
    private void CloseWeb()
    {
        if (_web is not { } web)
            return;

        _web = null;
        _webHtml = _webBase = null;
        _webZoom = 1;
        Controls.Remove(web);
        web.Dispose();
    }

    /// <summary>
    /// The viewer hands the keys it has no use for to its host control, from where they come up here.
    /// The ones that are shortcuts of the program are run.
    /// </summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_web is { IsHandleCreated: true } web && msg.HWnd == web.Handle && ShortcutPressed?.Invoke(keyData) == true)
            return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>
    /// Renders the Markdown. The scroll position is kept while <paramref name="document"/> stays the same
    /// object, and goes back to the top when it changes.
    /// </summary>
    /// <param name="folder">Folder that relative links in the Markdown refer to.</param>
    /// <param name="kind">What the text is. XML and JSON are shown as an indented outline.</param>
    public Task ShowAsync(object document, string markdown, string? folder, PreviewKind kind = PreviewKind.Markdown)
    {
        bool reset = !ReferenceEquals(document, _shownDocument);
        _shownDocument = document;
        if (kind != PreviewKind.Html)
        {
            CloseWeb();
            _view.Visible = true;
            string html = kind switch
            {
                PreviewKind.Xml => XmlOutline.ToHtml(markdown),
                PreviewKind.Json => JsonOutline.ToHtml(markdown),
                _ => RenderMarkdown(markdown),
            };
            _view.SetContent(HtmlParser.Parse(html), folder, reset);
            return Task.CompletedTask;
        }

        // An HTML file.
        _view.Visible = false;
        _view.Clear();
        _web ??= CreateWeb();
        _web.SetTheme(Theme.Dark, Theme.Pick(Color.White, Color.FromArgb(30, 30, 30)),
            Theme.Pick(Color.FromArgb(0x1f, 0x23, 0x28), Color.FromArgb(0xd6, 0xd9, 0xdd)));

        // The folder as an address, which relative links and pictures of the file are resolved against.
        string? baseUrl = null;
        if (folder is not null && Directory.Exists(folder))
            baseUrl = new Uri(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar).AbsoluteUri;
        if (reset || markdown != _webHtml || baseUrl != _webBase)
        {
            _webHtml = markdown;
            _webBase = baseUrl;
            _web.SetHtml(markdown, baseUrl);
        }
        return Task.CompletedTask;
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
        if (_shownDocument is null || IsDisposed)
            return false;
        // The viewer of an HTML file does not scroll along with the editor.
        if (_web is not null)
            return true;
        return _view.Visible && _view.ScrollToLine(line, lineCount);
    }

    internal static void OpenExternal(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri))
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
}
