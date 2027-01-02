using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;

namespace uNote;

/// <summary>
/// Draws a document given as HTML itself, without a browser: the HTML that Markdig makes of Markdown, and
/// the outlines of XML and JSON. Text is laid out in lines and drawn with GDI; it can be selected, copied
/// and searched, and the view scrolls along with the editor by the text lines its blocks come from.
/// It knows the elements a Markdown file leads to, also those written as HTML in the file, but no CSS and
/// no scripts: an HTML page is not for this view.
/// </summary>
[DesignerCategory("Code")]
internal sealed partial class HtmlView : Control
{
    private const float BaseSize = 15f;
    private const int Huge = 1 << 24;

    private readonly VScrollBar _vbar = new() { Dock = DockStyle.Right, TabStop = false };
    private readonly HScrollBar _hbar = new() { Dock = DockStyle.Bottom, TabStop = false, Visible = false };
    private readonly FontCache _fonts = new();
    private readonly ImageCache _images;

    private HtmlNode? _root;
    private string? _folder;
    private double _zoom = 1;
    private float _scale = 1;
    private int _laidOutWidth = -1;
    private bool _relayoutPending;
    /// <summary>How long the last layout took, in milliseconds.</summary>
    private long _layoutTime;
    /// <summary>Runs out when the width has stopped changing: a long document is then laid out once, not at every step.</summary>
    private readonly System.Windows.Forms.Timer _resizeTimer = new() { Interval = 150 };

    // What the last layout made, in the coordinates of the document.
    private List<Frag> _frags = [];
    private List<Shape> _shapes = [];
    private List<(int Line, int Top)> _anchors = [];
    private Dictionary<string, int> _ids = [];
    private string _flat = "";
    private int _contentWidth, _contentHeight;
    private int _lineCount = 1;

    // The selection, as places in the text of the whole document. -1: none.
    private int _anchor = -1, _caret = -1;
    private List<(int Start, int End)> _marks = [];
    private bool _selecting;
    private string? _pressedLink;

    /// <summary>What a click on the summary of a details element links to, followed by the number of the element.</summary>
    private const string DetailsLink = "\0details:";
    /// <summary>The details elements, by their place in the document, that the user opened or closed.</summary>
    private readonly HashSet<int> _toggledDetails = [];
    /// <summary>What a click on the copy button of a code block links to.</summary>
    private const string CopyLink = "\0copy";
    /// <summary>The copy button that was clicked a moment ago, which says so for a while.</summary>
    private Shape? _copied;
    private readonly System.Windows.Forms.Timer _copiedTimer = new() { Interval = 1500 };

    /// <summary>The link under the mouse that a tip names the target of, once the mouse has been on it for the time of the timer.</summary>
    private string? _hoverLink;
    private bool _tipShown;
    private readonly System.Windows.Forms.Timer _tipTimer = new() { Interval = 500 };
    private readonly ToolTip _tip = new() { UseAnimation = false, UseFading = false };
    /// <summary>Where the mouse asked for the menu that is about to open. Null if the keyboard did.</summary>
    private Point? _menuPlace;

    /// <summary>The user scrolled: the text line now at the top edge.</summary>
    public event Action<double>? LineScrolled;

    /// <summary>A key the view has no use for. True if it was a shortcut of the program.</summary>
    public event Func<Keys, bool>? ShortcutPressed;

    public HtmlView()
    {
        _tipTimer.Tick += (_, _) => ShowTip();
        _copiedTimer.Tick += (_, _) =>
        {
            _copiedTimer.Stop();
            _copied = null;
            Invalidate();
        };
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        _images = new ImageCache(this);
        _vbar.ValueChanged += (_, _) => Invalidate();
        _hbar.ValueChanged += (_, _) => Invalidate();
        _vbar.Scroll += (_, _) => RaiseScrolled();
        _resizeTimer.Tick += (_, _) =>
        {
            _resizeTimer.Stop();
            if (!IsDisposed && ViewWidth != _laidOutWidth)
                Relayout(keepPlace: true);
        };
        _vbar.HandleCreated += (_, _) => ThemeBar(_vbar);
        _hbar.HandleCreated += (_, _) => ThemeBar(_hbar);
        Controls.Add(_vbar);
        Controls.Add(_hbar);

        var menu = new ContextMenuStrip();
        ToolStripItem copy = menu.Items.Add("복사(&C)", null, (_, _) => CopySelection());
        menu.Items.Add("모두 선택(&A)", null, (_, _) => SelectAll());
        // For a diagram under the mouse.
        DiagramTag? diagram = null;
        var separator = new ToolStripSeparator();
        var savePng = new ToolStripMenuItem("PNG 파일로 저장(&S)...", null, (_, _) =>
        {
            if (diagram is not null)
                SaveDiagram(diagram);
        });
        var showLarge = new ToolStripMenuItem("큰 그림으로 보기(&L)", null, (_, _) =>
        {
            if (diagram is not null)
                ShowDiagramLarge(diagram);
        });
        // For a link under the mouse.
        string? menuLink = null;
        var copyLink = new ToolStripMenuItem("링크 복사(&K)", null, (_, _) =>
        {
            if (menuLink is null)
                return;
            try
            {
                Clipboard.SetText(TargetOf(menuLink));
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                // Another program holds the clipboard.
            }
        });
        menu.Items.AddRange([copyLink, separator, savePng, showLarge]);
        menu.Opening += (_, _) =>
        {
            copy.Enabled = HasSelection;
            // Opened by the keyboard, the menu is not for what the mouse happens to be over.
            Point? place = _menuPlace is { } at && ClientRectangle.Contains(at) ? ToDocument(at) : null;
            _menuPlace = null;
            diagram = place is { } here ? DiagramAt(here) : null;
            menuLink = place is { } there ? RealLinkAt(there) : null;
            copyLink.Visible = menuLink is not null;
            Hover(null);
            separator.Visible = savePng.Visible = diagram is not null;
            showLarge.Visible = diagram is not null && OffersLargeDiagram;
        };
        ContextMenuStrip = menu;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _resizeTimer.Dispose();
            _copiedTimer.Dispose();
            _tipTimer.Dispose();
            _tip.Dispose();
            _images.Dispose();
            _fonts.Dispose();
        }
        base.Dispose(disposing);
    }

    // ---------------------------------------------------------------- content

    /// <summary>Shows the document. The place scrolled to is kept, unless it is to start at the top.</summary>
    /// <param name="folder">The folder that relative paths of images are seen from.</param>
    public void SetContent(HtmlNode root, string? folder, bool reset)
    {
        _root = root;
        _folder = folder;
        if (reset)
        {
            _anchor = _caret = -1;
            _marks = [];
            _toggledDetails.Clear();
        }
        Relayout(keepPlace: !reset);
        if (reset)
        {
            _vbar.Value = 0;
            if (_hbar.Visible)
                _hbar.Value = 0;
        }
    }

    /// <summary>Lets go of the document, and of the images and fonts that were held for it.</summary>
    public void Clear()
    {
        _root = null;
        _frags = [];
        _shapes = [];
        _anchors = [];
        _ids = [];
        _flat = "";
        _contentWidth = _contentHeight = 0;
        _anchor = _caret = -1;
        _marks = [];
        _toggledDetails.Clear();
        _images.Clear();
        _fonts.Clear();
        UpdateBars();
        Invalidate();
    }

    /// <summary>Shows everything in the size of the factor: 1 is the normal size.</summary>
    public void SetZoom(double factor)
    {
        factor = Math.Clamp(factor, 0.2, 5);
        if (factor == _zoom)
            return;
        _zoom = factor;
        Relayout(keepPlace: true);
    }

    /// <summary>The wheel was turned with Ctrl held down: 1 to make everything larger, -1 smaller.</summary>
    public event Action<int>? ZoomWheel;

    private int ViewWidth => Math.Max(0, ClientSize.Width - _vbar.Width);

    private int ViewHeight => Math.Max(0, ClientSize.Height - (_hbar.Visible ? _hbar.Height : 0));

    private int ScrollTop
    {
        get => _vbar.Value;
        set => _vbar.Value = Math.Clamp(value, 0, Math.Max(0, _contentHeight - ViewHeight));
    }

    private int ScrollLeft => _hbar.Visible ? _hbar.Value : 0;

    private void RelayoutSoon()
    {
        if (_relayoutPending || IsDisposed || !IsHandleCreated)
            return;
        _relayoutPending = true;
        BeginInvoke(() =>
        {
            _relayoutPending = false;
            if (!IsDisposed)
                Relayout(keepPlace: true);
        });
    }

    private void Relayout(bool keepPlace)
    {
        if (_root is null || !IsHandleCreated || ViewWidth <= 0)
            return;

        double line = keepPlace ? Convert(ScrollTop, toLine: true) : 0;
        string before = _flat;
        _scale = (float)(DeviceDpi / 96.0 * _zoom);
        if (_fonts.Count > 200)
            _fonts.Clear();
        var colors = new Palette(Theme.Dark);
        BackColor = colors.Back;
        // The bars keep the look of the theme that their windows were made in: they are given that of
        // the theme of now, which may be another one.
        if (_themedDark != Theme.Dark)
        {
            _themedDark = Theme.Dark;
            foreach (Control bar in new Control[] { _vbar, _hbar })
            {
                if (bar.IsHandleCreated)
                {
                    ThemeBar(bar);
                    bar.Invalidate();
                }
            }
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        _images.BeginPass();
        var engine = new Engine(this, colors, _scale, _folder);
        int pad = (int)MathF.Round(24 * _scale);
        _laidOutWidth = ViewWidth;
        int height = engine.Run(_root, pad, Math.Max(ViewWidth - 2 * pad, (int)(80 * _scale)));
        _images.EndPass();
        _layoutTime = watch.ElapsedMilliseconds;

        Sink sink = engine.Sink;
        _frags = sink.Frags;
        _shapes = sink.Shapes;
        _anchors = sink.Anchors;
        _ids = [];
        foreach ((string id, int top) in sink.Ids)
            _ids.TryAdd(id, top);
        _flat = sink.Flat.ToString();
        _contentHeight = height;
        _contentWidth = sink.MaxRight + pad;
        if (_flat != before)
        {
            _anchor = _caret = -1;
            _marks = [];
        }
        UpdateBars();
        if (keepPlace)
            ScrollTop = (int)Math.Round(Convert(line, toLine: false));
        Invalidate();
    }

    private void UpdateBars()
    {
        bool wide = _contentWidth > ViewWidth && _contentHeight > 0;
        if (_hbar.Visible != wide)
            _hbar.Visible = wide;
        SetBar(_vbar, _contentHeight, ViewHeight);
        if (wide)
            SetBar(_hbar, _contentWidth, ViewWidth);
    }

    private void SetBar(ScrollBar bar, int content, int view)
    {
        bar.Minimum = 0;
        bar.Maximum = Math.Max(0, content - 1);
        bar.LargeChange = Math.Max(1, view);
        bar.SmallChange = Math.Max(1, (int)(40 * _scale));
        bar.Value = Math.Clamp(bar.Value, 0, Math.Max(0, content - view));
        bar.Enabled = content > view;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Relayout(keepPlace: false);
    }

    /// <summary>The theme that the scroll bars were last given the look of. Null: not yet.</summary>
    private bool? _themedDark;

    /// <summary>The scroll bars are windows of their own, which Windows draws: dark with the dark theme.</summary>
    private static void ThemeBar(Control bar) =>
        SetWindowTheme(bar.Handle, Theme.Dark ? "DarkMode_Explorer" : null, null);

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (ViewWidth == _laidOutWidth)
        {
            UpdateBars();
        }
        else if (_layoutTime > 60)
        {
            // Too long to do at every step of dragging the edge of the window.
            _resizeTimer.Stop();
            _resizeTimer.Start();
            UpdateBars();
        }
        else
        {
            Relayout(keepPlace: true);
        }
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        // The fonts are made for the pixels of the screen, so all of it is laid out again.
        Relayout(keepPlace: true);
    }

    // ---------------------------------------------------------------- scrolling with the editor

    /// <summary>Scrolls to where the text line is shown. False if nothing is shown.</summary>
    public bool ScrollToLine(double line, int lineCount)
    {
        if (_root is null || !IsHandleCreated)
            return false;
        _lineCount = Math.Max(1, lineCount);
        ScrollTop = (int)Math.Round(Convert(line, toLine: false));
        return true;
    }

    /// <summary>
    /// From a place in the document to the text line shown there, or back. The blocks that know the line
    /// they come from are the fixed points; between them the place is in proportion.
    /// </summary>
    private double Convert(double value, bool toLine)
    {
        var list = new List<(double Line, double Top)>(_anchors.Count + 2) { (0, 0) };
        foreach ((int line, int top) in _anchors)
        {
            if (line > list[^1].Line && top > list[^1].Top)
                list.Add((line, top));
        }
        if (_lineCount > list[^1].Line && _contentHeight > list[^1].Top)
            list.Add((_lineCount, _contentHeight));
        if (list.Count < 2)
            return 0;

        int i = 0;
        while (i + 2 < list.Count && (toLine ? list[i + 1].Top : list[i + 1].Line) <= value)
            i++;
        (double fromA, double fromB) = toLine ? (list[i].Top, list[i + 1].Top) : (list[i].Line, list[i + 1].Line);
        (double toA, double toB) = toLine ? (list[i].Line, list[i + 1].Line) : (list[i].Top, list[i + 1].Top);
        double part = Math.Clamp((value - fromA) / (fromB - fromA), 0, 1);
        return toA + part * (toB - toA);
    }

    private void RaiseScrolled() => LineScrolled?.Invoke(Convert(ScrollTop, toLine: true));

    private void ScrollBy(int dy)
    {
        int before = ScrollTop;
        ScrollTop = before + dy;
        if (ScrollTop != before)
            RaiseScrolled();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (e is HandledMouseEventArgs handled)
            handled.Handled = true;
        Hover(null);
        if ((ModifierKeys & Keys.Control) != 0)
        {
            if (e.Delta != 0)
                ZoomWheel?.Invoke(Math.Sign(e.Delta));
            return;
        }
        int step = (int)(e.Delta / 120.0 * Math.Max(1, SystemInformation.MouseWheelScrollLines) * 34 * _scale);
        if ((ModifierKeys & Keys.Shift) != 0 && _hbar.Visible)
            _hbar.Value = Math.Clamp(_hbar.Value - step, 0, Math.Max(0, _contentWidth - ViewWidth));
        else
            ScrollBy(-step);
    }

    // ---------------------------------------------------------------- keyboard

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Up or Keys.Down or Keys.Left or Keys.Right or Keys.PageUp or Keys.PageDown
            or Keys.Home or Keys.End || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled)
            return;

        int line = (int)(40 * _scale);
        int page = Math.Max(line, ViewHeight - line);
        switch (e.KeyData)
        {
            case Keys.Up: ScrollBy(-line); break;
            case Keys.Down: ScrollBy(line); break;
            case Keys.PageUp or Keys.Shift | Keys.Space: ScrollBy(-page); break;
            case Keys.PageDown or Keys.Space: ScrollBy(page); break;
            case Keys.Home or Keys.Control | Keys.Home: ScrollBy(-_contentHeight); break;
            case Keys.End or Keys.Control | Keys.End: ScrollBy(_contentHeight); break;
            case Keys.Control | Keys.C or Keys.Control | Keys.Insert: CopySelection(); break;
            case Keys.Control | Keys.A: SelectAll(); break;
            default:
                if (e.KeyCode is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin)
                    return;
                if (ShortcutPressed?.Invoke(e.KeyData) != true)
                    return;
                break;
        }
        e.Handled = e.SuppressKeyPress = true;
    }

    // ---------------------------------------------------------------- selection

    private bool HasSelection => _anchor >= 0 && _caret >= 0 && _anchor != _caret;

    private (int Start, int End) Selection => (Math.Min(_anchor, _caret), Math.Max(_anchor, _caret));

    private void CopySelection()
    {
        if (!HasSelection)
            return;
        (int start, int end) = Selection;
        string text = _flat[start..end].Replace("\n", "\r\n");
        try
        {
            Clipboard.SetText(text);
        }
        catch (ExternalException)
        {
            // Another program holds the clipboard.
        }
    }

    private void SelectAll()
    {
        if (_flat.Length == 0)
            return;
        (_anchor, _caret) = (0, _flat.Length);
        _marks = [];
        Invalidate();
    }

    /// <summary>
    /// Selects the next or previous place where the text is, going round at the end, and brings it into view.
    /// </summary>
    public bool Find(string text, bool matchCase, bool backward)
    {
        if (text.Length == 0 || _flat.Length == 0)
            return false;

        StringComparison how = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        (int start, int end) = HasSelection ? Selection : (0, 0);
        int found;
        if (backward)
        {
            // The last place that ends before the selection.
            found = start > 0 ? _flat.LastIndexOf(text, start - 1, how) : -1;
            if (found < 0)
                found = _flat.LastIndexOf(text, how);
        }
        else
        {
            found = end <= _flat.Length ? _flat.IndexOf(text, end, how) : -1;
            if (found < 0)
                found = _flat.IndexOf(text, how);
        }
        if (found < 0)
            return false;

        (_anchor, _caret) = (found, found + text.Length);
        UpdateMarks();
        if (FragOf(found) is { } frag && (frag.Y < ScrollTop || frag.Y + frag.Height > ScrollTop + ViewHeight))
        {
            ScrollTop = frag.Y - ViewHeight / 3;
            RaiseScrolled();
        }
        Invalidate();
        return true;
    }

    /// <summary>The piece of text that the place in the document's text is in.</summary>
    private Frag? FragOf(int offset)
    {
        int low = 0, high = _frags.Count - 1;
        while (low <= high)
        {
            int middle = (low + high) / 2;
            Frag frag = _frags[middle];
            if (offset < frag.FlatStart)
                high = middle - 1;
            else if (offset >= frag.FlatStart + frag.Text.Length)
                low = middle + 1;
            else
                return frag;
        }
        return low < _frags.Count ? _frags[low] : null;
    }

    /// <summary>
    /// While text within one line is selected, the other places that read the same are marked.
    /// </summary>
    private void UpdateMarks()
    {
        _marks = [];
        if (!HasSelection)
            return;
        (int start, int end) = Selection;
        if (end - start > 200)
            return;
        string needle = _flat[start..end];
        if (needle.Contains('\n') || needle.Contains('\t') || string.IsNullOrWhiteSpace(needle))
            return;

        for (int at = _flat.IndexOf(needle, StringComparison.Ordinal); at >= 0 && _marks.Count < 5000;
             at = _flat.IndexOf(needle, at + needle.Length, StringComparison.Ordinal))
        {
            if (at != start)
                _marks.Add((at, at + needle.Length));
        }
    }

    private Point ToDocument(Point client) => new(client.X + ScrollLeft, client.Y + ScrollTop);

    /// <summary>The piece of text right at the point, or null.</summary>
    private Frag? FragAt(Point point)
    {
        foreach (Frag frag in _frags)
        {
            if (point.Y >= frag.Y && point.Y < frag.Y + frag.Height && point.X >= frag.X && point.X < frag.X + frag.Width)
                return frag;
        }
        return null;
    }

    private string? LinkAt(Point point)
    {
        if (FragAt(point) is { Href: { } href })
            return href;
        foreach (Shape shape in _shapes)
        {
            if (shape.Href is not null && shape.Rect.Contains(point))
                return shape.Href;
        }
        return null;
    }

    /// <summary>The place in the document's text nearest to the point: by the line first, then along it.</summary>
    private int OffsetAt(Point point)
    {
        Frag? best = null;
        long bestDistance = long.MaxValue;
        foreach (Frag frag in _frags)
        {
            long dy = point.Y < frag.Y ? frag.Y - point.Y : point.Y >= frag.Y + frag.Height ? point.Y - (frag.Y + frag.Height) + 1 : 0;
            long dx = point.X < frag.X ? frag.X - point.X : point.X >= frag.X + frag.Width ? point.X - (frag.X + frag.Width) + 1 : 0;
            long distance = dy * 100000 + dx;
            if (distance < bestDistance)
            {
                (best, bestDistance) = (frag, distance);
                if (distance == 0)
                    break;
            }
        }
        if (best is null)
            return -1;

        int[] sums = _fonts.Extents(best.Font, best.Text);
        int x = point.X - best.X;
        int index = 0;
        while (index < best.Text.Length && (sums[index] + sums[index + 1]) / 2 <= x)
            index++;
        return best.FlatStart + index;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Hover(null);
        Focus();
        if (e.Button != MouseButtons.Left)
            return;

        Point point = ToDocument(e.Location);
        _pressedLink = LinkAt(point);
        int offset = OffsetAt(point);
        if (offset < 0)
            return;
        if ((ModifierKeys & Keys.Shift) != 0 && _anchor >= 0)
            _caret = offset;
        else
            _anchor = _caret = offset;
        _selecting = true;
        _marks = [];
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point point = ToDocument(e.Location);
        if (_selecting && e.Button == MouseButtons.Left)
        {
            // Dragging over the edge scrolls.
            if (e.Y < 0)
                ScrollBy(e.Y / 2 - 1);
            else if (e.Y > ViewHeight)
                ScrollBy((e.Y - ViewHeight) / 2 + 1);
            int offset = OffsetAt(ToDocument(e.Location));
            if (offset >= 0 && offset != _caret)
            {
                _caret = offset;
                Invalidate();
            }
            return;
        }
        string? link = LinkAt(point);
        Cursor = link is not null ? Cursors.Hand : FragAt(point) is not null ? Cursors.IBeam : Cursors.Default;
        // No tip while a button is down, and none for what only looks like a link: a summary, a copy button.
        Hover(e.Button == MouseButtons.None && link is { Length: > 0 } && link[0] != '\0' ? link : null);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        Hover(null);
    }

    /// <summary>
    /// The mouse is on the link, or on none (null). On another one than before the tip goes away, and
    /// the time until the next tip starts again.
    /// </summary>
    private void Hover(string? link)
    {
        if (link == _hoverLink)
            return;

        _hoverLink = link;
        _tipTimer.Stop();
        if (_tipShown)
        {
            _tipShown = false;
            _tip.Hide(this);
        }
        if (link is not null)
            _tipTimer.Start();
    }

    /// <summary>Shows where the link under the mouse goes: the full path of a file, or the address as written.</summary>
    private void ShowTip()
    {
        _tipTimer.Stop();
        if (_hoverLink is not { } link || !IsHandleCreated || !Visible)
            return;

        Point mouse = PointToClient(MousePosition);
        if (!ClientRectangle.Contains(mouse) || LinkAt(ToDocument(mouse)) != link)
        {
            _hoverLink = null;
            return;
        }

        // Below the mouse pointer.
        _tipShown = true;
        _tip.Show(TargetOf(link), this, mouse.X, mouse.Y + 22 * DeviceDpi / 96);
    }

    /// <summary>Where the link goes: the full path of a file, with the id after "#", or the address as written.</summary>
    private string TargetOf(string link)
    {
        if (link.StartsWith('#'))
            return Uri.UnescapeDataString(link);
        return FileOf(link) is var (path, id) ? (id is null ? path : $"{path}#{id}") : link;
    }

    /// <summary>The link at the place of the document, if it is one that goes somewhere: not a summary or a copy button.</summary>
    private string? RealLinkAt(Point point) => LinkAt(point) is { Length: > 0 } link && link[0] != '\0' ? link : null;

    protected override void WndProc(ref Message m)
    {
        // The menu opens from this message, which comes before the event of the button that was let go.
        // From the keyboard it comes without a place: -1.
        if (m.Msg == 0x007B /* WM_CONTEXTMENU */)
        {
            long place = (long)m.LParam;
            _menuPlace = place == -1 ? null : PointToClient(new Point((short)(place & 0xFFFF), (short)((place >> 16) & 0xFFFF)));
        }
        base.WndProc(ref m);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || !_selecting)
            return;

        _selecting = false;
        if (!HasSelection && _pressedLink is { } link && LinkAt(ToDocument(e.Location)) == link)
        {
            if (link == CopyLink)
                CopyCode(ToDocument(e.Location));
            else
                Open(link);
            return;
        }
        UpdateMarks();
        Invalidate();
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        int offset = OffsetAt(ToDocument(e.Location));
        if (e.Button != MouseButtons.Left || offset < 0 || _flat.Length == 0)
            return;

        // The word at the place: letters and digits on both sides of it.
        offset = Math.Min(offset, _flat.Length - 1);
        if (!IsWordChar(_flat[offset]) && offset > 0 && IsWordChar(_flat[offset - 1]))
            offset--;
        if (!IsWordChar(_flat[offset]))
            return;
        int start = offset, end = offset + 1;
        while (start > 0 && IsWordChar(_flat[start - 1]))
            start--;
        while (end < _flat.Length && IsWordChar(_flat[end]))
            end++;
        (_anchor, _caret) = (start, end);
        _selecting = false;
        UpdateMarks();
        Invalidate();

        static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
    }

    /// <summary>Puts the text of the code block on the clipboard, whose copy button is at the point.</summary>
    private void CopyCode(Point point)
    {
        Shape? button = _shapes.FindLast(shape => shape.Kind == ShapeKind.Copy && shape.Rect.Contains(point));
        if (button?.Text is not { Length: > 0 } text)
            return;
        try
        {
            Clipboard.SetText(text.Replace("\n", "\r\n"));
        }
        catch (ExternalException)
        {
            // Another program holds the clipboard.
            return;
        }

        _copied = button;
        _copiedTimer.Stop();
        _copiedTimer.Start();
        Invalidate();
    }

    /// <summary>The copy buttons of the code blocks: over the text, which may run under them.</summary>
    private void DrawCopyButtons(Graphics g, Rectangle clip, int ox, int oy)
    {
        Font? font = null;
        try
        {
            foreach (Shape shape in _shapes)
            {
                if (shape.Kind != ShapeKind.Copy || !shape.Rect.IntersectsWith(clip))
                    continue;

                Rectangle r = shape.Rect;
                r.Offset(ox, oy);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath path = RoundedPath(new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1), (int)MathF.Round(5 * _scale)))
                using (var brush = new SolidBrush(shape.Color))
                using (var pen = new Pen(shape.Color2, Math.Max(1, MathF.Round(_scale))))
                {
                    g.FillPath(brush, path);
                    g.DrawPath(pen, path);
                }
                font ??= new Font("Malgun Gothic", Math.Max(6, 12 * _scale), GraphicsUnit.Pixel);
                TextRenderer.DrawText(g, shape == _copied ? "복사됨" : "복사", font, r,
                    Theme.Pick(Color.FromArgb(0x59, 0x63, 0x6e), Color.FromArgb(0xb4, 0xbc, 0xc6)),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            }
        }
        finally
        {
            font?.Dispose();
        }
    }

    private static GraphicsPath RoundedPath(Rectangle r, int radius)
    {
        int d = Math.Max(2, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private void Open(string link)
    {
        if (link.StartsWith(DetailsLink, StringComparison.Ordinal))
        {
            // Shows or hides what is under the summary; the summary stays where it is.
            int index = int.Parse(link[DetailsLink.Length..]);
            if (!_toggledDetails.Remove(index))
                _toggledDetails.Add(index);
            int top = ScrollTop;
            Relayout(keepPlace: false);
            ScrollTop = top;
            RaiseScrolled();
            return;
        }
        if (link.StartsWith('#'))
        {
            ScrollToId(Uri.UnescapeDataString(link[1..]));
            return;
        }
        if (FileOf(link) is var (path, id))
            FileLinkClicked?.Invoke(path, id);
        else
            PreviewPanel.OpenExternal(link);
    }

    /// <summary>
    /// A link to a file was clicked: the full path of the file, and the id of the place in it that the
    /// link names after "#", or null.
    /// </summary>
    public event Action<string, string?>? FileLinkClicked;

    /// <summary>Scrolls to the element with the id, a heading as a rule. False if there is none.</summary>
    public bool ScrollToId(string id)
    {
        if (!_ids.TryGetValue(id, out int top))
        {
            // Written by hand, the id may differ in its letter case.
            string? other = _ids.Keys.FirstOrDefault(key => key.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (other is null)
                return false;
            top = _ids[other];
        }
        ScrollTop = top;
        RaiseScrolled();
        return true;
    }

    /// <summary>
    /// The file that a link names, with the id after "#": a path relative to the folder of the document,
    /// a full path or a "file:" address. Null for the links that are not to a file, such as "https:".
    /// </summary>
    private (string Path, string? Id)? FileOf(string link)
    {
        string? id = null;
        int hash = link.IndexOf('#');
        if (hash >= 0)
        {
            id = Uri.UnescapeDataString(link[(hash + 1)..]);
            link = link[..hash];
        }
        if (id is { Length: 0 })
            id = null;

        try
        {
            if (link.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                return Uri.TryCreate(link, UriKind.Absolute, out Uri? file) ? (Path.GetFullPath(file.LocalPath), id) : null;

            // A scheme has two letters or more, which tells "https:" from the drive of "C:\a.md".
            int colon = link.IndexOf(':');
            if (colon > 1 && link[..colon].All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.'))
                return null;

            string path = Uri.UnescapeDataString(link).Trim();
            if (path.Length == 0)
                return null;
            if (!Path.IsPathFullyQualified(path))
            {
                if (_folder is null)
                    return null;
                path = Path.Combine(_folder, path);
            }
            return (Path.GetFullPath(path), id);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or UriFormatException or InvalidOperationException)
        {
            // Not a path that Windows can use.
            return null;
        }
    }

    // ---------------------------------------------------------------- painting

    protected override void OnPaint(PaintEventArgs e)
    {
        int ox = -ScrollLeft, oy = -ScrollTop;
        Rectangle clip = e.ClipRectangle;
        clip.Offset(-ox, -oy);
        PaintDocument(e.Graphics, clip, ox, oy);
    }

    /// <summary>
    /// Draws the part of the document inside <paramref name="clip"/>, moved by the offsets: on the screen,
    /// or into a picture.
    /// </summary>
    private void PaintDocument(Graphics g, Rectangle clip, int ox, int oy)
    {
        g.Clear(BackColor);
        if (_frags.Count == 0 && _shapes.Count == 0)
            return;

        foreach (Shape shape in _shapes)
        {
            if (shape.Rect.IntersectsWith(clip))
                DrawShape(g, shape, ox, oy);
        }

        // Behind the text: the ground of code within a line, the marks, the selection.
        g.SmoothingMode = SmoothingMode.None;
        (int selStart, int selEnd) = HasSelection ? Selection : (-1, -1);
        using var selBrush = new SolidBrush(Theme.Pick(Color.FromArgb(110, 0, 120, 215), Color.FromArgb(130, 70, 130, 220)));
        using var markBrush = new SolidBrush(Theme.Pick(Color.FromArgb(102, 255, 190, 0), Color.FromArgb(90, 255, 215, 90)));
        int padX = (int)MathF.Round(3 * _scale), padY = (int)MathF.Round(1 * _scale);
        foreach (Frag frag in _frags)
        {
            int fragEnd = frag.FlatStart + frag.Text.Length;
            if (frag.Y + frag.Height <= clip.Top || frag.Y >= clip.Bottom)
                continue;
            if (frag.Back != Color.Empty)
            {
                using var back = new SolidBrush(frag.Back);
                g.FillRectangle(back, frag.X + ox - (frag.PadLeft ? padX : 0), frag.Y + oy - padY,
                    frag.Width + (frag.PadLeft ? padX : 0) + (frag.PadRight ? padX : 0), frag.Height + 2 * padY);
            }
            if (_marks.Count > 0)
            {
                // The marks are in the order of the text: the first that can reach into this piece, and on.
                for (int i = FirstMarkEndingAfter(frag.FlatStart); i < _marks.Count && _marks[i].Start < fragEnd; i++)
                    FillRange(g, markBrush, frag, _marks[i].Start, _marks[i].End, ox, oy);
            }
            if (selStart < fragEnd && selEnd > frag.FlatStart)
                FillRange(g, selBrush, frag, selStart, selEnd, ox, oy);
        }

        nint dc = g.GetHdc();
        try
        {
            SetBkMode(dc, 1 /* TRANSPARENT */);
            nint original = 0, selected = 0;
            foreach (Frag frag in _frags)
            {
                if (frag.Y + frag.Height <= clip.Top || frag.Y >= clip.Bottom || frag.X + frag.Width <= clip.Left || frag.X >= clip.Right)
                    continue;
                if (frag.Font.Handle != selected)
                {
                    nint previous = SelectObject(dc, frag.Font.Handle);
                    if (original == 0)
                        original = previous;
                    selected = frag.Font.Handle;
                }
                SetTextColor(dc, frag.Color.R | frag.Color.G << 8 | frag.Color.B << 16);
                DrawText(dc, frag, ox, oy);
            }
            if (original != 0)
                SelectObject(dc, original);
        }
        finally
        {
            g.ReleaseHdc(dc);
        }
        DrawCopyButtons(g, clip, ox, oy);
    }

    private void DrawText(nint dc, Frag frag, int ox, int oy)
    {
        const int Most = 4000;
        if (frag.Text.Length <= Most)
        {
            ExtTextOutW(dc, frag.X + ox, frag.Y + oy, 0, 0, frag.Text, (uint)frag.Text.Length, 0);
            return;
        }
        // A very long line, in parts: one call draws only so much.
        int[] sums = _fonts.Extents(frag.Font, frag.Text);
        SelectObject(dc, frag.Font.Handle);
        for (int at = 0; at < frag.Text.Length; at += Most)
        {
            string part = frag.Text.Substring(at, Math.Min(Most, frag.Text.Length - at));
            ExtTextOutW(dc, frag.X + ox + sums[at], frag.Y + oy, 0, 0, part, (uint)part.Length, 0);
        }
    }

    private int FirstMarkEndingAfter(int offset)
    {
        int low = 0, high = _marks.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (_marks[middle].End <= offset)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }

    private void FillRange(Graphics g, Brush brush, Frag frag, int start, int end, int ox, int oy)
    {
        int from = Math.Max(start - frag.FlatStart, 0), to = Math.Min(end - frag.FlatStart, frag.Text.Length);
        if (from >= to)
            return;
        int[] sums = _fonts.Extents(frag.Font, frag.Text);
        g.FillRectangle(brush, frag.X + sums[from] + ox, frag.Y + oy, sums[to] - sums[from], frag.Height);
    }

    private void DrawShape(Graphics g, Shape shape, int ox, int oy)
    {
        // Drawn after the text: see DrawCopyButtons.
        if (shape.Kind == ShapeKind.Copy)
            return;
        Rectangle r = shape.Rect;
        r.Offset(ox, oy);
        int radius = shape.Radius > 0 ? shape.Radius : (int)MathF.Round(6 * _scale);
        float stroke = shape.Stroke > 0 ? shape.Stroke : Math.Max(1, _scale);
        switch (shape.Kind)
        {
            case ShapeKind.Frame:
                g.SmoothingMode = SmoothingMode.None;
                using (var brush = new SolidBrush(shape.Color))
                using (var pen = new Pen(shape.Color2, MathF.Max(1, MathF.Round(stroke))))
                {
                    g.FillRectangle(brush, r);
                    g.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
                }
                break;
            case ShapeKind.Ellipse:
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var brush = new SolidBrush(shape.Color))
                using (var pen = new Pen(shape.Color2, stroke))
                {
                    g.FillEllipse(brush, r.X, r.Y, r.Width - 1, r.Height - 1);
                    g.DrawEllipse(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
                }
                break;
            case ShapeKind.Polygon when shape.Points is { Length: >= 3 } corners:
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var brush = new SolidBrush(shape.Color))
                using (var pen = new Pen(shape.Color2, stroke))
                {
                    PointF[] placed = Array.ConvertAll(corners, p => new PointF(r.X + p.X, r.Y + p.Y));
                    g.FillPolygon(brush, placed);
                    g.DrawPolygon(pen, placed);
                }
                break;
            case ShapeKind.Line when shape.Points is { Length: >= 2 } way:
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var pen = new Pen(shape.Color, stroke))
                {
                    PointF[] placed = Array.ConvertAll(way, p => new PointF(r.X + p.X, r.Y + p.Y));
                    PointF end = DrawEnd(g, shape, shape.EndMark, placed[^1], placed[^2], stroke);
                    PointF start = DrawEnd(g, shape, shape.StartMark, placed[0], placed[1], stroke);
                    (placed[0], placed[^1]) = (start, end);
                    if (shape.Dashed)
                        pen.DashPattern = [2.5f, 2.5f];
                    if (placed.Length == 2)
                        g.DrawLine(pen, placed[0], placed[1]);
                    else
                        g.DrawCurve(pen, placed, 0.45f);
                }
                break;
            case ShapeKind.Fill:
                g.SmoothingMode = SmoothingMode.None;
                using (var brush = new SolidBrush(shape.Color))
                    g.FillRectangle(brush, r);
                break;
            case ShapeKind.Round or ShapeKind.RoundFrame:
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath path = Rounded(r, radius))
                using (var brush = new SolidBrush(shape.Color))
                {
                    g.FillPath(brush, path);
                    if (shape.Kind == ShapeKind.RoundFrame)
                    {
                        using var pen = new Pen(shape.Color2, stroke);
                        g.DrawPath(pen, path);
                    }
                }
                break;
            case ShapeKind.Dotted:
                g.SmoothingMode = SmoothingMode.None;
                using (var pen = new Pen(shape.Color, Math.Max(1, (int)_scale)) { DashStyle = DashStyle.Dot })
                    g.DrawLine(pen, r.Left, r.Top, r.Left, r.Bottom);
                break;
            case ShapeKind.Image when shape.Image is not null:
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                try
                {
                    g.DrawImage(shape.Image, r);
                }
                catch (Exception ex) when (ex is ArgumentException or ExternalException or OutOfMemoryException)
                {
                    // The picture was let go of in the meantime: the next layout has it again.
                }
                g.PixelOffsetMode = PixelOffsetMode.Default;
                break;
            case ShapeKind.Disc:
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var brush = new SolidBrush(shape.Color))
                    g.FillEllipse(brush, r);
                break;
            case ShapeKind.Circle:
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var pen = new Pen(shape.Color, Math.Max(1, _scale)))
                    g.DrawEllipse(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
                break;
            case ShapeKind.Square:
                g.SmoothingMode = SmoothingMode.None;
                using (var brush = new SolidBrush(shape.Color))
                    g.FillRectangle(brush, r);
                break;
            case ShapeKind.Check or ShapeKind.Checked:
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath path = Rounded(new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1), Math.Max(2, radius / 3)))
                {
                    if (shape.Kind == ShapeKind.Checked)
                    {
                        using var brush = new SolidBrush(shape.Color2);
                        g.FillPath(brush, path);
                        using var tick = new Pen(Color.White, Math.Max(1.5f, 1.6f * _scale));
                        g.DrawLines(tick,
                        [
                            new PointF(r.X + r.Width * 0.22f, r.Y + r.Height * 0.52f),
                            new PointF(r.X + r.Width * 0.42f, r.Y + r.Height * 0.72f),
                            new PointF(r.X + r.Width * 0.78f, r.Y + r.Height * 0.28f),
                        ]);
                    }
                    else
                    {
                        using var pen = new Pen(shape.Color, Math.Max(1, _scale));
                        g.DrawPath(pen, path);
                    }
                }
                break;
        }
    }

    /// <summary>Draws what is at the end of a line, and returns where the line itself is to end.</summary>
    private static PointF DrawEnd(Graphics g, Shape shape, FlowEnd mark, PointF tip, PointF from, float stroke)
    {
        float dx = tip.X - from.X, dy = tip.Y - from.Y;
        float length = MathF.Sqrt(dx * dx + dy * dy);
        if (mark == FlowEnd.None || length < 0.01f)
            return tip;
        dx /= length;
        dy /= length;
        float head = shape.Head;
        using var brush = new SolidBrush(shape.Color);
        switch (mark)
        {
            case FlowEnd.Arrow:
            {
                float bx = tip.X - dx * head, by = tip.Y - dy * head, half = head * 0.42f;
                g.FillPolygon(brush, [tip, new PointF(bx - dy * half, by + dx * half), new PointF(bx + dy * half, by - dx * half)]);
                float back = Math.Min(head * 0.85f, length * 0.9f);
                return new PointF(tip.X - dx * back, tip.Y - dy * back);
            }
            case FlowEnd.Circle:
            {
                float radius = head * 0.42f;
                g.FillEllipse(brush, tip.X - dx * radius - radius, tip.Y - dy * radius - radius, 2 * radius, 2 * radius);
                float back = Math.Min(2 * radius, length * 0.9f);
                return new PointF(tip.X - dx * back, tip.Y - dy * back);
            }
            default:
            {
                float cx = tip.X - dx * head * 0.5f, cy = tip.Y - dy * head * 0.5f, arm = head * 0.4f;
                using var pen = new Pen(shape.Color, stroke * 1.3f);
                g.DrawLine(pen, cx - (dx - dy) * arm, cy - (dy + dx) * arm, cx + (dx - dy) * arm, cy + (dy + dx) * arm);
                g.DrawLine(pen, cx - (dx + dy) * arm, cy - (dy - dx) * arm, cx + (dx + dy) * arm, cy + (dy - dx) * arm);
                return tip;
            }
        }
    }

    private static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var path = new GraphicsPath();
        int d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        if (r.Width <= 0 || r.Height <= 0)
        {
            path.AddRectangle(new Rectangle(r.X, r.Y, Math.Max(1, r.Width), Math.Max(1, r.Height)));
            return path;
        }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    // ---------------------------------------------------------------- what a layout is made of

    /// <summary>A piece of text in one font on one line.</summary>
    private sealed class Frag
    {
        public int X, Y, Width;
        /// <summary>The diagram that the piece is a text of.</summary>
        public DiagramTag? Diagram;
        public string Text = "";
        public GdiFont Font = null!;
        public Color Color, Back;
        public bool PadLeft, PadRight;
        public string? Href;
        /// <summary>Where the piece begins in the text of the whole document.</summary>
        public int FlatStart;
        public int Height => Font.Height;
    }

    private enum ShapeKind { Fill, Round, RoundFrame, Dotted, Image, Disc, Circle, Square, Check, Checked, Frame, Ellipse, Polygon, Line, Copy }

    private sealed class Shape
    {
        public ShapeKind Kind;
        public Rectangle Rect;
        public Color Color, Color2;
        public Image? Image;
        public string? Href;
        /// <summary>Of a copy button: the text it copies.</summary>
        public string? Text;
        /// <summary>The diagram that the shape is a part of.</summary>
        public DiagramTag? Diagram;

        // For the shapes of a diagram.
        /// <summary>The corners of a polygon or the way of a line, counted from the corner of the rectangle.</summary>
        public PointF[]? Points;
        /// <summary>How thick the line is. 0: as thick as the lines of the document.</summary>
        public float Stroke;
        /// <summary>How round the corners are. 0: as round as the boxes of the document.</summary>
        public int Radius;
        public bool Dashed;
        /// <summary>What is at the ends of a line, and how large.</summary>
        public FlowEnd StartMark, EndMark;
        public float Head;
    }

    /// <summary>What a layout puts out. One is filled for the view, others only to measure a table cell.</summary>
    private sealed class Sink
    {
        public readonly List<Frag> Frags = [];
        public readonly List<Shape> Shapes = [];
        public readonly List<(int Line, int Top)> Anchors = [];
        public readonly List<(string Id, int Top)> Ids = [];
        public readonly StringBuilder Flat = new();
        /// <summary>The right edge of what reaches farthest.</summary>
        public int MaxRight;
        /// <summary>The right edge that the widest thing that cannot be broken needs.</summary>
        public int MinRight;

        public (int Frags, int Shapes, int Anchors, int Ids) Mark() => (Frags.Count, Shapes.Count, Anchors.Count, Ids.Count);

        /// <summary>Moves down all that was put out between the two marks.</summary>
        public void Offset((int Frags, int Shapes, int Anchors, int Ids) from, (int Frags, int Shapes, int Anchors, int Ids) to, int dy)
        {
            for (int i = from.Frags; i < to.Frags; i++)
                Frags[i].Y += dy;
            for (int i = from.Shapes; i < to.Shapes; i++)
                Shapes[i].Rect.Offset(0, dy);
            for (int i = from.Anchors; i < to.Anchors; i++)
                Anchors[i] = (Anchors[i].Line, Anchors[i].Top + dy);
            for (int i = from.Ids; i < to.Ids; i++)
                Ids[i] = (Ids[i].Id, Ids[i].Top + dy);
        }

        public void EndLine()
        {
            if (Flat.Length > 0 && Flat[^1] != '\n')
                Flat.Append('\n');
        }
    }

    private sealed class Palette(bool dark)
    {
        public readonly Color Back = dark ? Rgb(0x1e1e1e) : Color.White;
        public readonly Color Text = dark ? Rgb(0xd6d9dd) : Rgb(0x1f2328);
        public readonly Color Rule = dark ? Rgb(0x3d444d) : Rgb(0xd8dee4);
        public readonly Color Border = dark ? Rgb(0x3d444d) : Rgb(0xd0d7de);
        public readonly Color Link = dark ? Rgb(0x6cb6ff) : Rgb(0x0969da);
        public readonly Color CodeBack = dark ? Rgb(0x343941) : Rgb(0xeff1f3);
        public readonly Color PreBack = dark ? Rgb(0x2a2e34) : Rgb(0xf6f8fa);
        public readonly Color Quote = dark ? Rgb(0x9aa4af) : Rgb(0x59636e);
        public readonly Color MarkBack = dark ? Rgb(0x6b5200) : Rgb(0xfff8c5);
        public readonly Color Dotted = dark ? Rgb(0x4a525c) : Rgb(0xc8d1da);
        public readonly Color ErrorText = dark ? Rgb(0xffb3b3) : Rgb(0x82071e);
        public readonly Color ErrorBack = dark ? Rgb(0x4a1f1f) : Rgb(0xffebe9);
        public readonly Color ErrorBorder = dark ? Rgb(0x8a3a3a) : Rgb(0xff8182);

        // Of a diagram.
        public readonly Color NodeBack = dark ? Rgb(0x2b3142) : Rgb(0xececff);
        public readonly Color NodeBorder = dark ? Rgb(0x8a93c9) : Rgb(0x9370db);
        public readonly Color Edge = dark ? Rgb(0xaab2bd) : Rgb(0x444b55);
        public readonly Color EdgeTextBack = dark ? Rgb(0x3a3f47) : Rgb(0xe8eaed);
        /// <summary>Lets through what is behind it, so that a subgraph inside another one is a shade stronger.</summary>
        public readonly Color GroupBack = dark ? Color.FromArgb(20, 255, 255, 255) : Color.FromArgb(14, 40, 70, 120);
        public readonly Color GroupBorder = dark ? Rgb(0x5a636e) : Rgb(0xaab4c0);
        public readonly Color NoteBack = dark ? Rgb(0x4a4520) : Rgb(0xfff5ad);
        public readonly Color NoteBorder = dark ? Rgb(0x8a8433) : Rgb(0xaaaa33);

        /// <summary>The color of a class of the XML and JSON outlines, and whether it is bold.</summary>
        public (Color Color, bool Bold)? OfClass(string name) => name switch
        {
            "x-p" => (dark ? Rgb(0x8b949e) : Rgb(0x6e7781), false),
            "x-n" => (dark ? Rgb(0x7ee787) : Rgb(0x116329), true),
            "x-a" => (dark ? Rgb(0xffa657) : Rgb(0x953800), false),
            "x-v" => (dark ? Rgb(0xa5d6ff) : Rgb(0x0a3069), false),
            "x-t" => (Text, false),
            "x-d" => (dark ? Rgb(0xd2a8ff) : Rgb(0x6639ba), false),
            "x-c" => (dark ? Rgb(0x8b949e) : Rgb(0x8c959f), false),
            "x-i" => (dark ? Rgb(0xd2a8ff) : Rgb(0x8250df), false),
            "j-k" => (dark ? Rgb(0x79c0ff) : Rgb(0x0550ae), true),
            "j-s" => (dark ? Rgb(0xa5d6ff) : Rgb(0x0a3069), false),
            "j-n" => (dark ? Rgb(0xffa657) : Rgb(0x953800), false),
            "j-b" => (dark ? Rgb(0xff7b72) : Rgb(0xcf222e), false),
            "j-c" => (dark ? Rgb(0x8b949e) : Rgb(0x8c959f), false),
            _ => null,
        };

        private static Color Rgb(int value) => Color.FromArgb(255, Color.FromArgb(value));
    }

    /// <summary>How text is to look. Handed down from an element to what is inside it.</summary>
    private record struct Style(float Size, int Weight, bool Italic, bool Mono, bool Underline, bool Strike,
        Color Color, Color Back, string? Href, int Shift, bool Pre, bool NoWrap, float LineHeight);

    // ---------------------------------------------------------------- layout

    /// <summary>Lays a document out for one width: blocks from top to bottom, text in lines.</summary>
    private sealed partial class Engine(HtmlView view, Palette colors, float scale, string? folder)
    {
        public Sink Sink = new();

        // Where the next block goes, and the margins between blocks: of two that meet, the larger one counts.
        private int _y, _margin, _applied;
        private bool _collapsing;
        private HtmlNode? _root;
        private Dictionary<HtmlNode, int>? _details;

        private static readonly HashSet<string> Blocks =
        [
            "address", "article", "aside", "blockquote", "center", "dd", "details", "div", "dl", "dt", "fieldset",
            "figcaption", "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hr", "li", "main",
            "nav", "ol", "p", "pre", "section", "summary", "table", "ul",
        ];

        private int Px(float css) => (int)MathF.Round(css * scale);

        /// <summary>Returns the height of the document.</summary>
        public int Run(HtmlNode root, int x, int width)
        {
            _root = root;
            _y = Px(16);
            _applied = Huge;
            _collapsing = true;
            var style = new Style(BaseSize, 400, false, false, false, false, colors.Text, Color.Empty, null, 0, false, false, 1.6f);
            Children(root, x, width, style, 0);
            return _y + Px(48);
        }

        private void Start(int top)
        {
            if (_collapsing)
            {
                int extra = Math.Max(0, top - _applied);
                _y += extra;
                _applied += extra;
            }
            else
            {
                int margin = Math.Max(_margin, top);
                _y += margin;
                _applied = margin;
            }
            _margin = 0;
            _collapsing = true;
        }

        private void End(int bottom) => _margin = Math.Max(_margin, bottom);

        private void Anchor(HtmlNode node)
        {
            if (node.Attributes is null)
                return;
            if (node.Attr("data-line") is { } line && int.TryParse(line, out int number))
                Sink.Anchors.Add((number, _y));
            if (node.Attr("id") is { Length: > 0 } id)
                Sink.Ids.Add((id, _y));
        }

        private Shape Add(ShapeKind kind, Rectangle rect, Color color, Color color2 = default)
        {
            var shape = new Shape { Kind = kind, Rect = rect, Color = color, Color2 = color2 };
            Sink.Shapes.Add(shape);
            return shape;
        }

        private static bool HasAncestor(HtmlNode node, Func<HtmlNode, bool> test)
        {
            for (HtmlNode? up = node.Parent; up is not null; up = up.Parent)
            {
                if (test(up))
                    return true;
            }
            return false;
        }

        /// <summary>0 left, 1 center, 2 right.</summary>
        private static int AlignOf(HtmlNode node, int inherited)
        {
            string? value = node.Attr("align");
            if (value is null && node.Attr("style") is { } css)
            {
                int at = css.IndexOf("text-align", StringComparison.OrdinalIgnoreCase);
                if (at >= 0)
                    value = css[(at + 10)..].TrimStart(' ', ':').Split(';')[0].Trim();
            }
            return value?.ToLowerInvariant() switch
            {
                "center" => 1,
                "right" or "end" => 2,
                "left" or "start" => 0,
                _ => inherited,
            };
        }

        private Style WithClasses(HtmlNode node, Style style)
        {
            if (node.Attr("class") is not { } classes)
                return style;
            foreach (string name in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (colors.OfClass(name) is { } look)
                {
                    style = style with { Color = look.Color, Weight = look.Bold ? 600 : style.Weight };
                    if (name is "x-d" or "x-c")
                        style = style with { Pre = true };
                }
            }
            return style;
        }

        /// <summary>The blocks inside the element one under the other; what is between them as lines of text.</summary>
        private void Children(HtmlNode parent, int x, int width, Style style, int align) =>
            Children(parent.Children, x, width, style, align);

        private void Children(List<HtmlNode> nodes, int x, int width, Style style, int align)
        {
            List<HtmlNode>? inline = null;
            foreach (HtmlNode child in nodes)
            {
                if (child.Tag is not null && Blocks.Contains(child.Tag))
                {
                    if (inline is not null)
                    {
                        Flow(inline, x, width, style, align);
                        inline = null;
                    }
                    Block(child, x, width, style, align);
                }
                else
                {
                    (inline ??= []).Add(child);
                }
            }
            if (inline is not null)
                Flow(inline, x, width, style, align);
        }

        private void Block(HtmlNode node, int x, int width, Style style, int align)
        {
            align = AlignOf(node, align);
            style = WithClasses(node, style);
            int em = Px(style.Size);
            string? tag = node.Tag;
            if (tag is "div" or "pre" && DiagramSource(node) is { } source)
            {
                int shapes = Sink.Shapes.Count, frags = Sink.Frags.Count;
                if (Diagram(node, source, x, width, style) || Sequence(node, source, x, width, style))
                {
                    // All that was put out belongs to the diagram, which the commands of its menu go by.
                    var diagram = new DiagramTag(source);
                    for (int i = shapes; i < Sink.Shapes.Count; i++)
                        Sink.Shapes[i].Diagram = diagram;
                    for (int i = frags; i < Sink.Frags.Count; i++)
                        Sink.Frags[i].Diagram = diagram;
                    return;
                }
                // A diagram this view cannot draw is shown as its text.
                tag = "pre";
            }
            switch (tag)
            {
                case "p":
                    Start(0);
                    Anchor(node);
                    Children(node, x, width, style, align);
                    End(em);
                    break;

                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                {
                    float size = BaseSize * node.Tag switch { "h1" => 2f, "h2" => 1.5f, "h3" => 1.25f, "h4" => 1f, "h5" => 0.875f, _ => 0.85f };
                    Start(Px(size * 1.4f));
                    Anchor(node);
                    Children(node, x, width, style with { Size = size, Weight = 600, LineHeight = 1.25f }, align);
                    if (node.Tag is "h1" or "h2")
                    {
                        int line = Math.Max(1, Px(1));
                        _y += Px(size * 0.3f);
                        Add(ShapeKind.Fill, new Rectangle(x, _y, Math.Min(width, Huge), line), colors.Rule);
                        _y += line;
                    }
                    End(Px(size * 0.6f));
                    break;
                }

                case "ul" or "ol":
                    List(node, x, width, style, align);
                    break;

                case "blockquote":
                {
                    Start(0);
                    Anchor(node);
                    int top = _y, bar = Math.Max(2, Px(4)), indent = bar + em;
                    Children(node, x + indent, width - indent, style with { Color = colors.Quote }, align);
                    Add(ShapeKind.Fill, new Rectangle(x, top, bar, _y - top), colors.Border);
                    End(em);
                    break;
                }

                case "pre":
                {
                    Start(0);
                    Anchor(node);
                    int top = _y, padX = Px(16), padY = Px(12);
                    Shape back = Add(ShapeKind.Round, default, colors.PreBack);
                    _y += padY;
                    _collapsing = false;
                    var code = style with { Mono = true, Size = style.Size * 0.9f, Weight = 400, Pre = true, NoWrap = true, LineHeight = 1.45f, Back = Color.Empty };
                    int right = Flow(node.Children, x + padX, width - 2 * padX, code, 0, trimEnd: true);
                    _y += padY;
                    int boxWidth = Math.Max(width >= Huge / 2 ? 0 : width, right - x + padX);
                    back.Rect = new Rectangle(x, top, boxWidth, _y - top);
                    // A fenced code block with an info string has a button that copies its text.
                    if (CopyText(node) is { Length: > 0 } copy)
                    {
                        // At the right end of what is in view: a block wider than that is scrolled sideways.
                        int inView = width >= Huge / 2 ? boxWidth : Math.Min(boxWidth, width);
                        int buttonWidth = Px(52), buttonHeight = Px(24), gap = Px(6);
                        Shape button = Add(ShapeKind.Copy,
                            new Rectangle(x + Math.Max(gap, inView - gap - buttonWidth), top + gap, buttonWidth, buttonHeight),
                            colors.Back, colors.Border);
                        button.Href = CopyLink;
                        button.Text = copy;
                    }
                    Sink.MaxRight = Math.Max(Sink.MaxRight, x + boxWidth);
                    Sink.MinRight = Math.Max(Sink.MinRight, right + padX);
                    End(em);
                    break;
                }

                case "hr":
                {
                    int line = Math.Max(1, Px(1));
                    Start(Px(22));
                    Add(ShapeKind.Fill, new Rectangle(x, _y, Math.Min(width, Huge), line), colors.Border);
                    _y += line;
                    _collapsing = false;
                    End(Px(22));
                    break;
                }

                case "table":
                    Table(node, x, width, style);
                    break;

                case "details":
                    Details(node, x, width, style, align);
                    break;

                default:
                    Box(node, x, width, style, align);
                    break;
            }
        }

        /// <summary>The number of the details element: its place among those of the document.</summary>
        private int DetailsIndex(HtmlNode node)
        {
            if (_details is null)
            {
                _details = [];
                if (_root is not null)
                    Number(_root);
            }
            return _details.TryGetValue(node, out int index) ? index : -1;

            void Number(HtmlNode parent)
            {
                foreach (HtmlNode child in parent.Children)
                {
                    if (child.Tag == "details")
                        _details[child] = _details.Count;
                    if (child.Tag is not null)
                        Number(child);
                }
            }
        }

        /// <summary>
        /// A summary with a mark in front of it, and under it the rest, if it is open: a click on the
        /// summary opens and closes it.
        /// </summary>
        private void Details(HtmlNode node, int x, int width, Style style, int align)
        {
            int index = DetailsIndex(node);
            bool open = (node.Attr("open") is not null) != view._toggledDetails.Contains(index);
            string link = DetailsLink + index;
            HtmlNode? summary = node.Children.Find(child => child.Tag == "summary");
            int em = Px(style.Size), indent = Px(style.Size * 1.2f);

            Start(0);
            Anchor(node);
            int top = _y, firstFrag = Sink.Frags.Count;
            Style head = style with { Weight = 600, Href = link };
            if (summary is not null)
                Children(summary, x + indent, width - indent, head, align);
            else
                Children([new HtmlNode { Text = "Details" }], x + indent, width - indent, head, align);
            if (_y == top)
                _y += Px(style.Size * style.LineHeight);
            _collapsing = false;

            // The mark: points to the right when closed, down when open.
            int size = Math.Max(5, Px(style.Size * 0.6f));
            int markTop = Sink.Frags.Count > firstFrag
                ? Sink.Frags[firstFrag].Y + (Sink.Frags[firstFrag].Height - size) / 2
                : top + (Px(style.Size * style.LineHeight) - size) / 2;
            if (width < Huge / 2)
                Add(ShapeKind.Fill, new Rectangle(x, top, width, _y - top), Color.Transparent).Href = link;
            Shape mark = Add(ShapeKind.Polygon, new Rectangle(x + Px(2), markTop, size, size), colors.Quote, colors.Quote);
            mark.Href = link;
            mark.Points = open
                ? [new PointF(0, size * 0.15f), new PointF(size, size * 0.15f), new PointF(size / 2f, size * 0.9f)]
                : [new PointF(size * 0.15f, 0), new PointF(size * 0.9f, size / 2f), new PointF(size * 0.15f, size)];

            if (open)
            {
                End(Px(style.Size * 0.5f));
                Children(node.Children.FindAll(child => child != summary), x, width, style, align);
            }
            End(em);
        }

        /// <summary>
        /// The text of a fenced code block that names what it holds (```csharp), which is the code element
        /// with a language class that Markdig makes of it. Null for any other block.
        /// </summary>
        private static string? CopyText(HtmlNode node)
        {
            if (node.Tag != "pre" || node.Children.Find(child => child.Tag == "code") is not { } code)
                return null;
            if (code.Attr("class") is not { } classes ||
                !classes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(name => name.StartsWith("language-", StringComparison.Ordinal)))
                return null;

            var text = new StringBuilder();
            Gather(code);
            return text.ToString().TrimEnd('\n', '\r');

            void Gather(HtmlNode parent)
            {
                foreach (HtmlNode child in parent.Children)
                {
                    if (child.Tag is null)
                        text.Append(child.Text);
                    else if (child.Tag == "br")
                        text.Append('\n');
                    else
                        Gather(child);
                }
            }
        }

        // ------------------------------------------------------------ diagrams

        /// <summary>The text of a Mermaid diagram, if that is what the element holds.</summary>
        private static string? DiagramSource(HtmlNode node)
        {
            HtmlNode holder = node;
            if (!node.HasClass("mermaid"))
            {
                if (node.Tag != "pre")
                    return null;
                HtmlNode? code = node.Children.Find(child => child.Tag == "code");
                if (code is null || !(code.HasClass("language-mermaid") || code.HasClass("mermaid")))
                    return null;
                holder = code;
            }
            var text = new StringBuilder();
            Gather(holder);
            return text.ToString();

            void Gather(HtmlNode parent)
            {
                foreach (HtmlNode child in parent.Children)
                {
                    if (child.Tag is null)
                        text.Append(child.Text);
                    else if (child.Tag == "br")
                        text.Append("<br/>");
                    else
                        Gather(child);
                }
            }
        }

        /// <summary>A text of a diagram, measured: lines one under the other, each in the middle.</summary>
        private sealed class Label
        {
            public readonly List<List<(string Text, GdiFont Font, int Width)>> Lines = [];
            public readonly List<int> Widths = [];
            public int LineHeight, Width;
            public int Height => Lines.Count * LineHeight;
        }

        private Label? MakeLabel(string text, Style style, float s)
        {
            string[] lines = Mermaid.Lines(text);
            if (lines.Length == 0)
                return null;
            var label = new Label { LineHeight = (int)MathF.Round(style.Size * 1.45f * s) };
            foreach (string line in lines)
            {
                var runs = new List<(string, GdiFont, int)>();
                int width = 0;
                for (int at = 0; at < line.Length;)
                {
                    int face = view._fonts.FaceOf(line[at], style.Mono);
                    int from = at++;
                    while (at < line.Length && (line[at] == ' ' || view._fonts.FaceOf(line[at], style.Mono) == face))
                        at++;
                    string part = line[from..at];
                    GdiFont font = view.FontOf(style, face, s);
                    int partWidth = view._fonts.Extents(font, part)[^1];
                    runs.Add((part, font, partWidth));
                    width += partWidth;
                }
                label.Lines.Add(runs);
                label.Widths.Add(width);
                label.Width = Math.Max(label.Width, width);
            }
            return label;
        }

        private void PutLabel(Label label, float centerX, float top, Color color)
        {
            for (int i = 0; i < label.Lines.Count; i++)
            {
                int ascent = 0, descent = 0;
                foreach ((_, GdiFont font, _) in label.Lines[i])
                {
                    ascent = Math.Max(ascent, font.Ascent);
                    descent = Math.Max(descent, font.Descent);
                }
                int x = (int)MathF.Round(centerX - label.Widths[i] / 2f);
                int baseline = (int)MathF.Round(top) + i * label.LineHeight + (label.LineHeight - ascent - descent) / 2 + ascent;
                foreach ((string text, GdiFont font, int width) in label.Lines[i])
                {
                    Sink.Frags.Add(new Frag
                    {
                        X = x, Y = baseline - font.Ascent, Width = width, Text = text, Font = font, Color = color,
                        FlatStart = Sink.Flat.Length,
                    });
                    Sink.Flat.Append(text);
                    x += width;
                }
                Sink.EndLine();
            }
        }

        /// <summary>
        /// Draws the flowchart that the text describes, or the state diagram, which is laid out as one.
        /// False if it is neither.
        /// </summary>
        private bool Diagram(HtmlNode node, string source, int x, int width, Style style)
        {
            FlowChart? chart = Mermaid.Parse(source) ?? Mermaid.ParseState(source);
            if (chart is null)
                return false;
            return Diagram(node, source, chart, x, width, style);
        }

        private bool Diagram(HtmlNode node, string source, FlowChart chart, int x, int width, Style style)
        {

            Style look = style with
            {
                Size = 14f, Weight = 400, Italic = false, Mono = false, Underline = false, Strike = false,
                Color = colors.Text, Back = Color.Empty, Href = null, Shift = 0,
            };
            bool free = width >= Huge / 2 || !view.FitDiagrams;
            float s = scale;
            for (int pass = 0; ; pass++)
            {
                foreach (FlowNode one in chart.Nodes)
                {
                    Label? label = MakeLabel(one.IsGroup || one.Text.Length > 0 ? one.Text : one.Id, look, s);
                    one.Label = label;
                    (one.LabelWidth, one.LabelHeight) = (label?.Width ?? 0, label?.Height ?? 0);
                }
                foreach (FlowEdge edge in chart.Edges)
                {
                    Label? label = edge.Text.Length > 0 ? MakeLabel(edge.Text, look, s) : null;
                    edge.Label = label;
                    (edge.LabelWidth, edge.LabelHeight) = (label?.Width ?? 0, label?.Height ?? 0);
                }
                FlowLayout.Run(chart, s);
                // Too wide for the page: once more, smaller, but not so small that it cannot be read.
                if (free || chart.Width <= width || pass == 2 || s <= scale * 0.6f)
                    break;
                s = Math.Max(scale * 0.6f, s * width / chart.Width * 0.97f);
                chart = (Mermaid.Parse(source) ?? Mermaid.ParseState(source))!;
            }

            Start(0);
            Anchor(node);
            int chartWidth = (int)MathF.Ceiling(chart.Width), chartHeight = (int)MathF.Ceiling(chart.Height);
            int left = x + (free || chartWidth >= width ? 0 : (width - chartWidth) / 2), top = _y;
            float stroke = Math.Max(1, 1.2f * s);

            Rectangle BoxOf(FlowNode one) => Rectangle.FromLTRB(
                left + (int)MathF.Round(one.X), top + (int)MathF.Round(one.Y),
                left + (int)MathF.Round(one.X + one.Width), top + (int)MathF.Round(one.Y + one.Height));

            // The subgraphs first, each before what is inside it; then the links, and the nodes over their ends.
            foreach (FlowNode group in chart.Nodes)
            {
                if (!group.IsGroup)
                    continue;
                Shape frame = Add(ShapeKind.Frame, BoxOf(group), colors.GroupBack, colors.GroupBorder);
                frame.Stroke = Math.Max(1, s);
                if (group.Label is Label title)
                    PutLabel(title, left + group.X + group.Width / 2, top + group.Y + 8 * s, colors.Text);
            }

            foreach (FlowEdge edge in chart.Edges)
            {
                if (edge.Line == FlowLine.Invisible || edge.Points.Count < 2)
                    continue;
                bool thick = edge.Line == FlowLine.Thick;
                float head = (thick ? 12 : 9) * s;
                float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
                foreach (PointF point in edge.Points)
                {
                    (minX, minY) = (Math.Min(minX, point.X), Math.Min(minY, point.Y));
                    (maxX, maxY) = (Math.Max(maxX, point.X), Math.Max(maxY, point.Y));
                }
                int room = (int)MathF.Ceiling(head + 2 * stroke) + 1;
                var bounds = Rectangle.FromLTRB(left + (int)MathF.Floor(minX) - room, top + (int)MathF.Floor(minY) - room,
                    left + (int)MathF.Ceiling(maxX) + room, top + (int)MathF.Ceiling(maxY) + room);
                Shape line = Add(ShapeKind.Line, bounds, colors.Edge);
                line.Points = [.. edge.Points.Select(point => new PointF(left + point.X - bounds.X, top + point.Y - bounds.Y))];
                line.Stroke = thick ? 2.6f * stroke : stroke;
                line.Dashed = edge.Line == FlowLine.Dotted;
                (line.StartMark, line.EndMark, line.Head) = (edge.Start, edge.End, head);
            }
            foreach (FlowEdge edge in chart.Edges)
            {
                if (edge.Label is not Label label || edge.Line == FlowLine.Invisible)
                    continue;
                float labelLeft = left + edge.LabelCenter.X - label.Width / 2f, labelTop = top + edge.LabelCenter.Y - label.Height / 2f;
                int padX = (int)MathF.Round(4 * s), padY = (int)MathF.Round(1 * s);
                Add(ShapeKind.Fill, new Rectangle((int)MathF.Round(labelLeft) - padX, (int)MathF.Round(labelTop) - padY,
                    label.Width + 2 * padX, label.Height + 2 * padY), colors.EdgeTextBack);
                PutLabel(label, left + edge.LabelCenter.X, labelTop, colors.Text);
            }

            foreach (FlowNode one in chart.Nodes)
            {
                if (one.IsGroup)
                    continue;
                Rectangle box = BoxOf(one);
                Shape shape;
                switch (one.Shape)
                {
                    case FlowShape.Round or FlowShape.Stadium:
                        shape = Add(ShapeKind.RoundFrame, box, colors.NodeBack, colors.NodeBorder);
                        shape.Radius = one.Shape == FlowShape.Stadium ? Math.Max(1, box.Height / 2) : Math.Max(1, (int)MathF.Round(6 * s));
                        break;
                    case FlowShape.Circle:
                        shape = Add(ShapeKind.Ellipse, box, colors.NodeBack, colors.NodeBorder);
                        break;
                    case FlowShape.Diamond:
                        shape = Add(ShapeKind.Polygon, box, colors.NodeBack, colors.NodeBorder);
                        shape.Points =
                        [
                            new PointF(box.Width / 2f, 0), new PointF(box.Width - 1, box.Height / 2f),
                            new PointF(box.Width / 2f, box.Height - 1), new PointF(0, box.Height / 2f),
                        ];
                        break;
                    case FlowShape.Dot:
                        shape = Add(ShapeKind.Ellipse, box, colors.Edge, colors.Edge);
                        break;
                    case FlowShape.DotEnd:
                    {
                        shape = Add(ShapeKind.Ellipse, box, Color.Empty, colors.Edge);
                        Rectangle inner = Rectangle.Inflate(box, -(int)MathF.Round(4 * s), -(int)MathF.Round(4 * s));
                        Add(ShapeKind.Ellipse, inner, colors.Edge, colors.Edge).Stroke = 1;
                        break;
                    }
                    case FlowShape.Bar:
                        shape = Add(ShapeKind.Fill, box, colors.Edge);
                        break;
                    case FlowShape.Note:
                        shape = Add(ShapeKind.Frame, box, colors.NoteBack, colors.NoteBorder);
                        break;
                    case FlowShape.Hexagon:
                    {
                        float slope = box.Height / 4f;
                        shape = Add(ShapeKind.Polygon, box, colors.NodeBack, colors.NodeBorder);
                        shape.Points =
                        [
                            new PointF(slope, 0), new PointF(box.Width - 1 - slope, 0), new PointF(box.Width - 1, box.Height / 2f),
                            new PointF(box.Width - 1 - slope, box.Height - 1), new PointF(slope, box.Height - 1), new PointF(0, box.Height / 2f),
                        ];
                        break;
                    }
                    default:
                        shape = Add(ShapeKind.Frame, box, colors.NodeBack, colors.NodeBorder);
                        break;
                }
                shape.Stroke = stroke;
                if (one.Label is Label label)
                    PutLabel(label, left + one.X + one.Width / 2, top + one.Y + (one.Height - label.Height) / 2, colors.Text);
            }

            _y = top + chartHeight;
            _collapsing = false;
            Sink.MaxRight = Math.Max(Sink.MaxRight, left + chartWidth);
            Sink.MinRight = Math.Max(Sink.MinRight, x + (free ? chartWidth : Math.Min(chartWidth, Px(160))));
            End(Px(style.Size));
            return true;
        }

        /// <summary>A block without a look of its own, and the blocks of the XML and JSON outlines.</summary>
        private void Box(HtmlNode node, int x, int width, Style style, int align)
        {
            if (node.Tag == "center")
                align = 1;
            if (node.Tag is "summary" or "dt")
                style = style with { Weight = 600 };
            if (node.HasClass("xml"))
                style = style with { Mono = true, Size = 14f, LineHeight = 1.5f, NoWrap = true };

            Start(0);
            Anchor(node);
            int em = Px(style.Size);
            if (node.HasClass("x-err"))
            {
                int top = _y, padX = Px(12), padY = Px(8);
                Shape back = Add(ShapeKind.RoundFrame, default, colors.ErrorBack, colors.ErrorBorder);
                _y += padY;
                _collapsing = false;
                Children(node, x + padX, width - 2 * padX, style with { Color = colors.ErrorText }, align);
                _y += padY;
                back.Rect = new Rectangle(x, top, width >= Huge / 2 ? Sink.MaxRight - x + padX : width, _y - top);
                End(Px(12));
                return;
            }

            bool inner = (node.HasClass("x-e") || node.HasClass("x-c") || node.HasClass("x-i")) &&
                         HasAncestor(node, up => up.HasClass("x-e"));
            if (inner)
            {
                // An element inside another one: moved in, with a dotted line down its left side.
                int top = _y, gap = Px(style.Size * 0.5f), indent = gap + Px(style.Size * 1.5f);
                Children(node, x + indent, width - indent, style, align);
                Add(ShapeKind.Dotted, new Rectangle(x + gap, top, 1, _y - top), colors.Dotted);
            }
            else if (node.Tag == "dd")
            {
                Children(node, x + 2 * em, width - 2 * em, style, align);
            }
            else
            {
                Children(node, x, width, style, align);
            }
            End(0);
        }

        private void List(HtmlNode list, int x, int width, Style style, int align)
        {
            bool nested = HasAncestor(list, up => up.Tag == "li");
            int level = 0;
            for (HtmlNode? up = list.Parent; up is not null; up = up.Parent)
            {
                if (up.Tag is "ul" or "ol")
                    level++;
            }
            int em = Px(style.Size);
            int indent = 2 * em;
            int number = list.Tag == "ol" ? (int.TryParse(list.Attr("start"), out int start) ? start : 1) : -1;

            Start(0);
            Anchor(list);
            bool first = true;
            foreach (HtmlNode item in list.Children)
            {
                if (item.Tag is null)
                    continue;
                if (item.Tag != "li")
                {
                    if (Blocks.Contains(item.Tag))
                        Block(item, x + indent, width - indent, style, align);
                    continue;
                }

                Start(first ? 0 : Px(style.Size * 0.25f));
                first = false;
                Anchor(item);
                int top = _y, lineHeight = Px(style.Size * style.LineHeight);
                if (item.HasClass("task-list-item"))
                {
                    // The box that stands for the mark is in the text of the item.
                }
                else if (number >= 0)
                {
                    string label = number + ".";
                    GdiFont font = view.FontOf(style, FontCache.BaseFace, scale);
                    int[] sums = view._fonts.Extents(font, label);
                    Sink.Frags.Add(new Frag
                    {
                        X = x + indent - Px(6) - sums[^1], Y = top + (lineHeight - font.Height) / 2, Width = sums[^1],
                        Text = label, Font = font, Color = style.Color, FlatStart = Sink.Flat.Length,
                    });
                    Sink.Flat.Append(label).Append(' ');
                }
                else
                {
                    int size = Math.Max(3, Px(style.Size * 0.36f));
                    ShapeKind kind = (level % 3) switch { 0 => ShapeKind.Disc, 1 => ShapeKind.Circle, _ => ShapeKind.Square };
                    Add(kind, new Rectangle(x + indent - Px(style.Size * 0.5f) - size, top + (lineHeight - size) / 2 + 1, size, size), style.Color);
                }
                if (number >= 0)
                    number++;
                Children(item, x + indent, width - indent, style, align);
                End(0);
            }
            End(nested ? 0 : em);
        }

        private void Table(HtmlNode table, int x, int width, Style style)
        {
            var rows = new List<List<HtmlNode>>();
            Rows(table, rows);
            int columns = 0;
            foreach (List<HtmlNode> row in rows)
                columns = Math.Max(columns, row.Count);
            if (columns == 0)
                return;

            Start(0);
            Anchor(table);
            int border = Math.Max(1, Px(1)), padX = Px(13), padY = Px(6), em = Px(style.Size);

            // How wide each column wants to be, and how narrow it can get.
            int[] least = new int[columns], most = new int[columns];
            foreach (List<HtmlNode> row in rows)
            {
                for (int c = 0; c < row.Count; c++)
                {
                    (int min, int max) = Measure(row[c], CellStyle(row[c], style));
                    least[c] = Math.Max(least[c], min);
                    most[c] = Math.Max(most[c], max);
                }
            }
            long sumLeast = 0, sumMost = 0;
            for (int c = 0; c < columns; c++)
            {
                most[c] = Math.Max(most[c], least[c]);
                sumLeast += least[c];
                sumMost += most[c];
            }
            int room = width - (columns + 1) * border - columns * 2 * padX;
            int[] widths = new int[columns];
            for (int c = 0; c < columns; c++)
            {
                widths[c] = width >= Huge / 2 || sumMost <= room ? most[c]
                    : sumLeast >= room ? least[c]
                    : least[c] + (int)((long)(most[c] - least[c]) * (room - sumLeast) / (sumMost - sumLeast));
            }

            int tableTop = _y, tableWidth = border;
            foreach (int w in widths)
                tableWidth += w + 2 * padX + border;
            var rowTops = new List<int>();
            foreach (List<HtmlNode> row in rows)
            {
                Anchor(row.Count > 0 && row[0].Parent is { } tr ? tr : table);
                int rowTop = _y, contentTop = rowTop + border + padY;
                rowTops.Add(rowTop);
                int rowHeight = Px(style.Size * style.LineHeight);
                var cells = new List<((int, int, int, int) From, (int, int, int, int) To, int Height, Shape? Back)>();
                int cx = x + border;
                for (int c = 0; c < columns; c++)
                {
                    HtmlNode? cell = c < row.Count ? row[c] : null;
                    Shape? back = cell?.Tag == "th"
                        ? Add(ShapeKind.Fill, new Rectangle(cx, rowTop + border, widths[c] + 2 * padX, 0), colors.PreBack)
                        : null;
                    (int, int, int, int) mark = Sink.Mark();
                    int height = 0;
                    if (cell is not null)
                    {
                        (_y, _margin, _applied, _collapsing) = (contentTop, 0, Huge, true);
                        Children(cell, cx + padX, widths[c], CellStyle(cell, style), AlignOf(cell, cell.Tag == "th" ? 1 : 0));
                        height = _y - contentTop;
                    }
                    cells.Add((mark, Sink.Mark(), height, back));
                    rowHeight = Math.Max(rowHeight, height);
                    // In the copied text the cells of a row are apart by a tab.
                    if (c < columns - 1)
                    {
                        if (Sink.Flat.Length > 0 && Sink.Flat[^1] == '\n')
                            Sink.Flat.Length--;
                        Sink.Flat.Append('\t');
                    }
                    cx += widths[c] + 2 * padX + border;
                }
                // What is in a cell stands in the middle of the height of its row.
                foreach (((int, int, int, int) from, (int, int, int, int) to, int height, Shape? back) in cells)
                {
                    if (rowHeight - height >= 2)
                        Sink.Offset(from, to, (rowHeight - height) / 2);
                    if (back is not null)
                        back.Rect = new Rectangle(back.Rect.X, rowTop + border, back.Rect.Width, rowHeight + 2 * padY);
                }
                Sink.EndLine();
                _y = contentTop + rowHeight + padY;
            }

            int bottom = _y;
            foreach (int top in rowTops)
                Add(ShapeKind.Fill, new Rectangle(x, top, tableWidth, border), colors.Border);
            Add(ShapeKind.Fill, new Rectangle(x, bottom, tableWidth, border), colors.Border);
            int lineX = x;
            for (int c = 0; c <= columns; c++)
            {
                Add(ShapeKind.Fill, new Rectangle(lineX, tableTop, border, bottom - tableTop + border), colors.Border);
                if (c < columns)
                    lineX += widths[c] + 2 * padX + border;
            }
            _y = bottom + border;
            (_margin, _collapsing) = (0, false);
            Sink.MaxRight = Math.Max(Sink.MaxRight, x + tableWidth);
            Sink.MinRight = Math.Max(Sink.MinRight, x + tableWidth);
            End(em);
        }

        private static Style CellStyle(HtmlNode cell, Style style) => cell.Tag == "th" ? style with { Weight = 600 } : style;

        private static void Rows(HtmlNode node, List<List<HtmlNode>> rows)
        {
            foreach (HtmlNode child in node.Children)
            {
                if (child.Tag == "tr")
                {
                    var cells = new List<HtmlNode>();
                    foreach (HtmlNode cell in child.Children)
                    {
                        if (cell.Tag is "td" or "th")
                            cells.Add(cell);
                    }
                    rows.Add(cells);
                }
                else if (child.Tag is "thead" or "tbody" or "tfoot")
                {
                    Rows(child, rows);
                }
            }
        }

        /// <summary>How narrow the content of a cell can get, and how wide it is when nothing breaks its lines.</summary>
        private (int Least, int Most) Measure(HtmlNode cell, Style style)
        {
            (Sink sink, int y, int margin, int applied, bool collapsing) = (Sink, _y, _margin, _applied, _collapsing);
            Sink = new Sink();
            (_y, _margin, _applied, _collapsing) = (0, 0, Huge, true);
            Children(cell, 0, Huge, style, 0);
            (int least, int most) = (Sink.MinRight, Sink.MaxRight);
            (Sink, _y, _margin, _applied, _collapsing) = (sink, y, margin, applied, collapsing);
            return (least, most);
        }

        // ------------------------------------------------------------ lines of text

        private enum ItemKind { Text, Break, Image, Check }

        private sealed class Item
        {
            public ItemKind Kind;
            public string Text = "";
            public Style Style;
            public GdiFont Font = null!;
            public int[] Sums = [];
            public Bitmap? Image;
            public float CssWidth, CssHeight, Percent;
            public int Width, Height;
            public bool Checked;
            public bool First, Last;
        }

        private struct Atom
        {
            public int Item, Start, End, Width, WidthTrimmed;
            public bool BreakBefore;
        }

        /// <summary>
        /// Sets the text of the nodes in lines, one under the other from where the layout is. Returns the right
        /// edge of the longest line.
        /// </summary>
        private int Flow(List<HtmlNode> nodes, int x, int width, Style style, int align, bool trimEnd = false)
        {
            var items = new List<Item>();
            bool space = true;
            foreach (HtmlNode node in nodes)
                Collect(node, style, items, ref space);
            if (trimEnd)
            {
                // The line break that ends a code block is not a line of its own.
                while (items.Count > 0 && items[^1].Kind == ItemKind.Break)
                    items.RemoveAt(items.Count - 1);
            }
            if (!items.Exists(item => item.Kind is ItemKind.Image or ItemKind.Check || (item.Kind == ItemKind.Text && item.Text.Trim().Length > 0)))
                return x;

            Start(0);
            bool noWrap = style.NoWrap || width >= Huge / 2;
            int limit = Math.Max(width, Px(20));

            // The pieces that a line can be broken between.
            var atoms = new List<Atom>();
            char previous = '\0';
            bool afterObject = false;
            for (int i = 0; i < items.Count; i++)
            {
                Item item = items[i];
                switch (item.Kind)
                {
                    case ItemKind.Break:
                        atoms.Add(new Atom { Item = i });
                        (previous, afterObject) = ('\0', false);
                        break;
                    case ItemKind.Image or ItemKind.Check:
                        if (item.Kind == ItemKind.Image)
                            SizeImage(item, noWrap ? 0 : limit);
                        atoms.Add(new Atom { Item = i, Width = item.Width, WidthTrimmed = item.Width, BreakBefore = true });
                        (previous, afterObject) = (' ', true);
                        break;
                    default:
                        string text = item.Text;
                        if (item.Style.Pre)
                        {
                            atoms.Add(new Atom { Item = i, End = text.Length, Width = item.Sums[^1], WidthTrimmed = item.Sums[^1] });
                            previous = text[^1];
                            break;
                        }
                        for (int at = 0; at < text.Length;)
                        {
                            int from = at;
                            if (IsCjk(text[at]))
                                at++;
                            else
                                while (at < text.Length && text[at] != ' ' && !IsCjk(text[at]))
                                    at++;
                            int trimmed = at;
                            while (at < text.Length && text[at] == ' ')
                                at++;
                            char first = text[from];
                            bool canBreak = previous == ' ' || afterObject ||
                                            (previous != '\0' && IsCjk(first) && !"([{<\"'“‘「『（".Contains(previous)) ||
                                            (IsCjk(previous) && first != ' ' && !".,!?;:)]}>\"'”’」』）…".Contains(first));
                            atoms.Add(new Atom
                            {
                                Item = i, Start = from, End = at, BreakBefore = canBreak,
                                Width = item.Sums[at] - item.Sums[from], WidthTrimmed = item.Sums[trimmed] - item.Sums[from],
                            });
                            previous = text[at - 1];
                            afterObject = false;
                        }
                        break;
                }
            }

            int maxRight = x;
            var line = new List<Atom>();
            int lineWidth = 0, lastBreak = -1, word = 0;
            foreach (Atom next in atoms)
            {
                Atom atom = next;
                Item item = items[atom.Item];
                if (item.Kind == ItemKind.Break)
                {
                    EmitLine(true);
                    word = 0;
                    continue;
                }

                if (!noWrap && line.Count > 0 && lineWidth + atom.WidthTrimmed > limit)
                {
                    if (atom.BreakBefore)
                    {
                        EmitLine(false);
                    }
                    else if (lastBreak > 0)
                    {
                        // The word that the piece belongs to goes to the next line as a whole.
                        List<Atom> carried = line.GetRange(lastBreak, line.Count - lastBreak);
                        line.RemoveRange(lastBreak, line.Count - lastBreak);
                        foreach (Atom one in carried)
                            lineWidth -= one.Width;
                        EmitLine(false);
                        line.AddRange(carried);
                        foreach (Atom one in carried)
                            lineWidth += one.Width;
                    }
                }
                // A word longer than a line is broken where the line ends.
                while (!noWrap && line.Count == 0 && item.Kind == ItemKind.Text && atom.WidthTrimmed > limit && atom.End - atom.Start > 1)
                {
                    int cut = atom.Start + 1;
                    while (cut < atom.End - 1 && item.Sums[cut + 1] - item.Sums[atom.Start] <= limit)
                        cut++;
                    if (char.IsLowSurrogate(item.Text[cut]) && cut > atom.Start + 1)
                        cut--;
                    int partWidth = item.Sums[cut] - item.Sums[atom.Start];
                    line.Add(new Atom { Item = atom.Item, Start = atom.Start, End = cut, Width = partWidth, WidthTrimmed = partWidth });
                    lineWidth = partWidth;
                    EmitLine(false);
                    atom.WidthTrimmed -= partWidth;
                    atom.Width -= partWidth;
                    atom.Start = cut;
                }

                if (atom.BreakBefore)
                    word = 0;
                word += atom.WidthTrimmed;
                Sink.MinRight = Math.Max(Sink.MinRight, x + Math.Min(word, noWrap && !style.NoWrap ? Px(style.Size * 12) : int.MaxValue));
                if (atom.BreakBefore && line.Count > 0)
                    lastBreak = line.Count;
                line.Add(atom);
                lineWidth += atom.Width;
            }
            if (line.Count > 0)
                EmitLine(true);
            else
                Sink.EndLine();
            End(0);
            return maxRight;

            void EmitLine(bool endsHere)
            {
                if (line.Count == 0)
                {
                    // An empty line.
                    _y += Px(style.Size * style.LineHeight);
                    _collapsing = false;
                    if (endsHere)
                        Sink.Flat.Append('\n');
                    return;
                }

                int ascent = 0, descent = 0, height = 0;
                foreach (Atom atom in line)
                {
                    Item item = items[atom.Item];
                    if (item.Kind == ItemKind.Text)
                    {
                        ascent = Math.Max(ascent, item.Font.Ascent);
                        descent = Math.Max(descent, item.Font.Descent);
                        height = Math.Max(height, Px(item.Style.Size * item.Style.LineHeight));
                    }
                    else
                    {
                        ascent = Math.Max(ascent, item.Height);
                    }
                }
                height = Math.Max(height, ascent + descent);
                int baseline = _y + (height - ascent - descent) / 2 + ascent;
                Atom last = line[^1];
                int used = lineWidth - (last.Width - last.WidthTrimmed);
                int cx = x + (align != 0 && width < Huge / 2 ? Math.Max(0, (width - used) * align / 2) : 0);
                if (style.NoWrap && !style.Pre)
                    Sink.MinRight = Math.Max(Sink.MinRight, cx + used);

                for (int i = 0; i < line.Count; i++)
                {
                    Atom atom = line[i];
                    Item item = items[atom.Item];
                    if (item.Kind == ItemKind.Image)
                    {
                        Sink.Shapes.Add(new Shape
                        {
                            Kind = ShapeKind.Image, Image = item.Image, Href = item.Style.Href,
                            Rect = new Rectangle(cx, baseline - item.Height, item.Width, item.Height),
                        });
                        cx += atom.Width;
                        continue;
                    }
                    if (item.Kind == ItemKind.Check)
                    {
                        int box = item.Height;
                        Sink.Shapes.Add(new Shape
                        {
                            Kind = item.Checked ? ShapeKind.Checked : ShapeKind.Check, Color = colors.Quote, Color2 = colors.Link,
                            Rect = new Rectangle(cx, baseline - box + Px(1), box, box),
                        });
                        cx += atom.Width;
                        continue;
                    }

                    // Pieces of the same text that follow each other are drawn as one.
                    int end = atom.End, pieceWidth = atom.Width;
                    while (i + 1 < line.Count && line[i + 1].Item == atom.Item && line[i + 1].Start == end)
                    {
                        i++;
                        end = line[i].End;
                        pieceWidth += line[i].Width;
                    }
                    int shift = item.Style.Shift > 0 ? -Px(item.Style.Size * 0.45f) : item.Style.Shift < 0 ? Px(item.Style.Size * 0.2f) : 0;
                    string text = atom.Start == 0 && end == item.Text.Length ? item.Text : item.Text[atom.Start..end];
                    Sink.Frags.Add(new Frag
                    {
                        X = cx, Y = baseline - item.Font.Ascent + shift, Width = pieceWidth, Text = text, Font = item.Font,
                        Color = item.Style.Color, Back = item.Style.Back, Href = item.Style.Href, FlatStart = Sink.Flat.Length,
                        PadLeft = item.First && atom.Start == 0, PadRight = item.Last && end == item.Text.Length,
                    });
                    Sink.Flat.Append(text);
                    cx += pieceWidth;
                }

                maxRight = Math.Max(maxRight, cx);
                Sink.MaxRight = Math.Max(Sink.MaxRight, cx - (last.Width - last.WidthTrimmed));
                _y += height;
                _collapsing = false;
                if (endsHere)
                    Sink.EndLine();
                line.Clear();
                (lineWidth, lastBreak) = (0, -1);
            }
        }

        /// <summary>The size of a picture on the screen: as it is, or as the attributes say, and no wider than the line.</summary>
        private void SizeImage(Item item, int limit)
        {
            float width = item.CssWidth * scale, height = item.CssHeight * scale;
            if (item.Percent > 0 && limit > 0)
            {
                float wanted = limit * item.Percent / 100f;
                height = width > 0 ? height * wanted / width : height;
                width = wanted;
            }
            if (limit > 0 && width > limit)
            {
                height = height * limit / width;
                width = limit;
            }
            item.Width = Math.Max(1, (int)MathF.Round(width));
            item.Height = Math.Max(1, (int)MathF.Round(height));
            Sink.MinRight = Math.Max(Sink.MinRight, Math.Min(item.Width, Px(48)));
        }

        /// <summary>Takes the text and the pictures out of a node, with the look each piece is to have.</summary>
        private void Collect(HtmlNode node, Style style, List<Item> items, ref bool space)
        {
            if (node.Tag is null)
            {
                if (style.Pre)
                {
                    string[] lines = node.Text.Replace("\r", "").Replace("\t", "    ").Split('\n');
                    for (int i = 0; i < lines.Length; i++)
                    {
                        if (lines[i].Length > 0)
                            AddText(lines[i], style, items);
                        if (i < lines.Length - 1)
                            items.Add(new Item { Kind = ItemKind.Break, Style = style });
                    }
                    space = false;
                    return;
                }

                // Blanks and line breaks in a row count as one blank, and none at the start of a line.
                var text = new StringBuilder(node.Text.Length);
                foreach (char c in node.Text)
                {
                    if (c is ' ' or '\n' or '\r' or '\t' or '\f')
                    {
                        if (!space)
                            text.Append(' ');
                        space = true;
                    }
                    else
                    {
                        text.Append(c);
                        space = false;
                    }
                }
                if (text.Length > 0)
                    AddText(text.ToString(), style, items);
                return;
            }

            style = WithClasses(node, style);
            switch (node.Tag)
            {
                case "br":
                    items.Add(new Item { Kind = ItemKind.Break, Style = style });
                    space = true;
                    return;
                case "img":
                    AddImage(node, style, items, ref space);
                    return;
                case "input":
                    if (string.Equals(node.Attr("type"), "checkbox", StringComparison.OrdinalIgnoreCase))
                    {
                        int box = Px(style.Size * 0.9f);
                        items.Add(new Item { Kind = ItemKind.Check, Style = style, Checked = node.Attr("checked") is not null, Width = box + Px(6), Height = box });
                        space = true;
                    }
                    return;
                case "strong" or "b":
                    style = style with { Weight = 700 };
                    break;
                case "em" or "i" or "cite" or "var" or "dfn":
                    style = style with { Italic = true };
                    break;
                case "del" or "s" or "strike":
                    style = style with { Strike = true };
                    break;
                case "ins" or "u":
                    style = style with { Underline = true };
                    break;
                case "code" or "kbd" or "samp" or "tt":
                    style = style.Pre ? style with { Mono = true }
                        : style with { Mono = true, Size = style.Size * 0.9f, Back = colors.CodeBack };
                    break;
                case "mark":
                    style = style with { Back = colors.MarkBack };
                    break;
                case "a":
                    if (node.Attr("href") is { Length: > 0 } href)
                        style = style with { Href = href, Color = colors.Link };
                    break;
                case "sup":
                    style = style with { Size = style.Size * 0.75f, Shift = 1 };
                    break;
                case "sub":
                    style = style with { Size = style.Size * 0.75f, Shift = -1 };
                    break;
                case "small":
                    style = style with { Size = style.Size * 0.85f };
                    break;
            }

            int before = items.Count;
            foreach (HtmlNode child in node.Children)
                Collect(child, style, items, ref space);
            // The ground of code within a line reaches a little over its first and last letter.
            if (style.Back != Color.Empty && items.Count > before)
            {
                items[before].First = true;
                items[^1].Last = true;
            }
            // A block where only text is expected, as in a code block: it ends the line at least.
            if (Blocks.Contains(node.Tag) && items.Count > before)
            {
                items.Add(new Item { Kind = ItemKind.Break, Style = style });
                space = true;
            }
        }

        /// <summary>
        /// Adds text, in pieces by the font it needs: Hangul and Chinese characters have their own, and so
        /// has a sign that the font of the text does not have.
        /// </summary>
        private void AddText(string text, Style style, List<Item> items)
        {
            for (int at = 0; at < text.Length;)
            {
                int face = view._fonts.FaceOf(text[at], style.Mono);
                int from = at++;
                // A blank stays with what is before it.
                while (at < text.Length && (text[at] == ' ' || view._fonts.FaceOf(text[at], style.Mono) == face))
                    at++;
                string part = from == 0 && at == text.Length ? text : text[from..at];
                GdiFont font = view.FontOf(style, face, scale);
                items.Add(new Item { Kind = ItemKind.Text, Text = part, Style = style, Font = font, Sums = view._fonts.Extents(font, part) });
            }
        }

        private void AddImage(HtmlNode node, Style style, List<Item> items, ref bool space)
        {
            Bitmap? image = view._images.Get(node.Attr("src"), folder);
            if (image is null)
            {
                // No picture (yet): what it is called stands for it.
                if (node.Attr("alt") is { Length: > 0 } alt)
                {
                    AddText(alt, style, items);
                    space = false;
                }
                return;
            }

            float naturalWidth, naturalHeight;
            try
            {
                (naturalWidth, naturalHeight) = (image.Width, image.Height);
            }
            catch (ArgumentException)
            {
                return;
            }
            (float width, float percent) = Length(node.Attr("width"));
            (float height, _) = Length(node.Attr("height"));
            if (width > 0 && height <= 0)
                height = naturalHeight * width / naturalWidth;
            else if (height > 0 && width <= 0)
                width = naturalWidth * height / naturalHeight;
            else if (width <= 0)
                (width, height) = (naturalWidth, naturalHeight);
            items.Add(new Item { Kind = ItemKind.Image, Style = style, Image = image, CssWidth = width, CssHeight = height, Percent = percent });
            space = false;

            static (float Pixels, float Percent) Length(string? value)
            {
                if (value is null)
                    return (0, 0);
                value = value.Trim();
                if (value.EndsWith('%') && float.TryParse(value[..^1], System.Globalization.CultureInfo.InvariantCulture, out float percent))
                    return (0, Math.Clamp(percent, 1, 100));
                if (value.EndsWith("px", StringComparison.OrdinalIgnoreCase))
                    value = value[..^2];
                return float.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out float pixels) && pixels > 0 ? (pixels, 0) : (0, 0);
            }
        }

        /// <summary>Hangul, Chinese characters and kana: a line may be broken between them, and they need their own font.</summary>
        internal static bool IsCjk(char c) =>
            c >= 0x1100 && (c <= 0x11FF || (c >= 0x2E80 && c <= 0x9FFF) || (c >= 0xA960 && c <= 0xA97F) ||
                            (c >= 0xAC00 && c <= 0xD7FF) || (c >= 0xF900 && c <= 0xFAFF) || (c >= 0xFF00 && c <= 0xFFEF));
    }

    private GdiFont FontOf(Style style, int face, float scale) =>
        _fonts.Get(style.Mono, face, Math.Max(1, (int)MathF.Round(style.Size * scale)), style.Weight, style.Italic, style.Underline, style.Strike);

    // ---------------------------------------------------------------- fonts

    private sealed class GdiFont
    {
        public nint Handle;
        public int Ascent, Descent;
        public int Height => Ascent + Descent;
    }

    /// <summary>The fonts of GDI that the text is measured and drawn with.</summary>
    private sealed class FontCache : IDisposable
    {
        private readonly nint _dc = CreateCompatibleDC(0);
        private readonly Dictionary<(bool, int, int, int, bool, bool, bool), GdiFont> _fonts = [];

        /// <summary>The font of the text itself: Segoe UI, or Consolas for code.</summary>
        public const int BaseFace = 0;
        /// <summary>The font of Hangul and Chinese characters, and the fonts for signs that the others do not have.</summary>
        private const int CjkFace = 1;
        private static readonly string[] OtherFaces = ["Malgun Gothic", "Segoe UI Symbol", "Segoe UI", "Segoe UI Emoji"];
        /// <summary>The fonts that are asked whether they have a character: by their names, in one size.</summary>
        private readonly Dictionary<string, nint> _probes = [];
        private readonly Dictionary<(char, bool), int> _faces = [];

        /// <summary>
        /// Which font shows the character: that of the text, that of Hangul, or, for a sign that the font
        /// of the text does not have, the first of the other fonts that has it.
        /// </summary>
        public int FaceOf(char c, bool mono)
        {
            // Nearly all of a text: no font is asked.
            if (c < 0x1100)
                return BaseFace;
            if (Engine.IsCjk(c))
                return CjkFace;
            // The halves of a character beyond the first plane cannot be asked for one by one.
            if (char.IsSurrogate(c))
                return BaseFace;
            if (_faces.TryGetValue((c, mono), out int face))
                return face;

            face = BaseFace;
            if (!Has(mono ? "Consolas" : "Segoe UI", c))
            {
                for (int i = 0; i < OtherFaces.Length; i++)
                {
                    if (Has(OtherFaces[i], c))
                    {
                        face = CjkFace + i;
                        break;
                    }
                }
            }
            _faces[(c, mono)] = face;
            return face;
        }

        private bool Has(string faceName, char c)
        {
            if (!_probes.TryGetValue(faceName, out nint probe))
            {
                probe = CreateFontW(-16, 0, 0, 0, 400, 0, 0, 0, 1 /* DEFAULT_CHARSET */, 0, 0, 0, 0, faceName);
                _probes[faceName] = probe;
            }
            nint before = SelectObject(_dc, probe);
            ushort[] glyph = new ushort[1];
            GetGlyphIndicesW(_dc, c.ToString(), 1, glyph, 1 /* GGI_MARK_NONEXISTING_GLYPHS */);
            SelectObject(_dc, before);
            return glyph[0] != 0xFFFF;
        }
        private readonly nint _stock;

        public FontCache() => _stock = GetStockObject(13 /* SYSTEM_FONT */);

        public int Count => _fonts.Count;

        public GdiFont Get(bool mono, int face, int pixels, int weight, bool italic, bool underline, bool strike)
        {
            var key = (mono, face, pixels, weight, italic, underline, strike);
            if (_fonts.TryGetValue(key, out GdiFont? font))
                return font;

            string name = face != BaseFace ? OtherFaces[face - CjkFace] : mono ? "Consolas" : "Segoe UI";
            nint handle = CreateFontW(-pixels, 0, 0, 0, weight, italic ? 1u : 0, underline ? 1u : 0, strike ? 1u : 0,
                1 /* DEFAULT_CHARSET */, 0, 0, 5 /* CLEARTYPE_QUALITY */, 0, name);
            SelectObject(_dc, handle);
            int[] metrics = new int[20];
            GetTextMetricsW(_dc, metrics);
            font = new GdiFont { Handle = handle, Ascent = metrics[1], Descent = metrics[2] };
            _fonts[key] = font;
            return font;
        }

        /// <summary>The width of the text up to each of its characters: one more entry than characters.</summary>
        public int[] Extents(GdiFont font, string text)
        {
            int[] sums = new int[text.Length + 1];
            if (text.Length == 0)
                return sums;

            SelectObject(_dc, font.Handle);
            const int Most = 4000;
            int[] part = new int[Math.Min(text.Length, Most)];
            for (int at = 0; at < text.Length; at += Most)
            {
                int count = Math.Min(Most, text.Length - at);
                string piece = at == 0 && count == text.Length ? text : text.Substring(at, count);
                if (!GetTextExtentExPointW(_dc, piece, count, 0, 0, part, out _))
                    Array.Clear(part);
                for (int i = 0; i < count; i++)
                    sums[at + i + 1] = sums[at] + part[i];
            }
            return sums;
        }

        /// <summary>Lets go of the fonts. What was laid out with them must not be drawn any more.</summary>
        public void Clear()
        {
            SelectObject(_dc, _stock);
            foreach (GdiFont font in _fonts.Values)
                DeleteObject(font.Handle);
            _fonts.Clear();
        }

        public void Dispose()
        {
            Clear();
            foreach (nint probe in _probes.Values)
                DeleteObject(probe);
            _probes.Clear();
            DeleteDC(_dc);
        }
    }

    // ---------------------------------------------------------------- pictures

    /// <summary>
    /// The pictures of the document that is shown. A picture that the next layout no longer asks for is
    /// let go of, so that what is held does not grow with the documents that were looked at.
    /// </summary>
    private sealed class ImageCache(HtmlView view) : IDisposable
    {
        private sealed class Entry
        {
            public Bitmap? Image;
            public bool Pending, Used;
        }

        private const long MostBytes = 30L * 1024 * 1024;
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
        private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
        private bool _disposed;

        public void BeginPass()
        {
            foreach (Entry entry in _entries.Values)
                entry.Used = false;
        }

        public void EndPass()
        {
            foreach (string key in _entries.Where(pair => !pair.Value.Used && !pair.Value.Pending).Select(pair => pair.Key).ToList())
            {
                _entries[key].Image?.Dispose();
                _entries.Remove(key);
            }
        }

        public void Clear()
        {
            BeginPass();
            EndPass();
        }

        public void Dispose()
        {
            _disposed = true;
            foreach (Entry entry in _entries.Values)
                entry.Image?.Dispose();
            _entries.Clear();
        }

        /// <summary>The picture, or null if there is none, or none yet: one from the web comes later.</summary>
        public Bitmap? Get(string? source, string? folder)
        {
            if (string.IsNullOrWhiteSpace(source))
                return null;
            source = source.Trim();

            string key;
            string? path = null;
            Uri? web = null;
            if (source.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                key = source;
            }
            else if (Uri.TryCreate(source, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https")
            {
                (key, web) = (uri.AbsoluteUri, uri);
            }
            else
            {
                try
                {
                    if (uri is { IsFile: true })
                    {
                        path = uri.LocalPath;
                    }
                    else
                    {
                        if (folder is null || uri is not null)
                            return null;
                        string relative = source.Split('?', '#')[0];
                        path = Path.GetFullPath(Path.Combine(folder, Uri.UnescapeDataString(relative)));
                    }
                    if (!File.Exists(path))
                        return null;
                    // With the time it was written, so that a changed picture is read again.
                    key = path + "|" + File.GetLastWriteTimeUtc(path).Ticks;
                }
                catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException or UriFormatException)
                {
                    return null;
                }
            }

            if (_entries.TryGetValue(key, out Entry? entry))
            {
                entry.Used = true;
                return entry.Image;
            }

            entry = new Entry { Used = true };
            _entries[key] = entry;
            if (web is not null)
            {
                entry.Pending = true;
                _ = DownloadAsync(web, entry);
            }
            else if (path is not null)
            {
                try
                {
                    if (new FileInfo(path).Length <= MostBytes)
                        entry.Image = Decode(File.ReadAllBytes(path));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Cannot be read: shown by its name.
                }
            }
            else
            {
                int comma = source.IndexOf(',');
                if (comma > 0 && source[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        entry.Image = Decode(System.Convert.FromBase64String(source[(comma + 1)..]));
                    }
                    catch (FormatException)
                    {
                        // Not a picture after all.
                    }
                }
            }
            return entry.Image;
        }

        private async Task DownloadAsync(Uri address, Entry entry)
        {
            byte[]? bytes = null;
            try
            {
                using HttpResponseMessage response = await Http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead);
                if (response.IsSuccessStatusCode && response.Content.Headers.ContentLength is null or <= MostBytes)
                {
                    bytes = await response.Content.ReadAsByteArrayAsync();
                    if (bytes.Length > MostBytes)
                        bytes = null;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException)
            {
                // Not reachable: shown by its name.
            }

            entry.Pending = false;
            if (_disposed || view.IsDisposed)
                return;
            entry.Image = bytes is null ? null : Decode(bytes);
            // Kept through the layout that follows, which asks for it again if the document still has it.
            entry.Used = true;
            if (entry.Image is not null)
                view.RelayoutSoon();
        }

        private static Bitmap? Decode(byte[] bytes)
        {
            try
            {
                using var stream = new MemoryStream(bytes);
                using Image image = Image.FromStream(stream);
                if ((long)image.Width * image.Height > 60_000_000)
                    return null;
                // A copy that does not need the stream any more.
                return new Bitmap(image);
            }
            catch (Exception ex) when (ex is ArgumentException or ExternalException or OutOfMemoryException)
            {
                // Not a picture this program can read (SVG, for one).
                return null;
            }
        }
    }

    // ---------------------------------------------------------------- Windows

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int Width, Height;
    }

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleDC(nint dc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(nint dc);

    [DllImport("gdi32.dll")]
    private static extern nint GetStockObject(int index);

    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint dc, nint handle);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint handle);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateFontW(int height, int width, int escapement, int orientation, int weight, uint italic,
        uint underline, uint strikeOut, uint charSet, uint outPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, string face);

    [DllImport("gdi32.dll")]
    private static extern bool GetTextMetricsW(nint dc, [Out] int[] metrics);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetGlyphIndicesW(nint dc, string text, int count, [Out] ushort[] glyphs, uint flags);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetTextExtentExPointW(nint dc, string text, int count, int maxExtent, nint fit, [Out] int[] widths, out SIZE size);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern bool ExtTextOutW(nint dc, int x, int y, uint options, nint rect, string text, uint count, nint dx);

    [DllImport("gdi32.dll")]
    private static extern int SetBkMode(nint dc, int mode);

    [DllImport("gdi32.dll")]
    private static extern uint SetTextColor(nint dc, int color);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(nint window, string? app, string? idList);
}
