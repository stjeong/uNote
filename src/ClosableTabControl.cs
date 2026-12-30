using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace uNote;

/// <summary>How a tab is shown in the strip. A tab carries it in its Tag.</summary>
internal sealed class TabMarks
{
    /// <summary>Named by the folder of its file, and not by the file.</summary>
    public bool FolderTitle;
    /// <summary>Stands out by its color.</summary>
    public bool Highlight;
}

/// <summary>
/// A tab control that shows a close button ("x") next to the title of every tab, and lets a tab be
/// dragged along the strip to another position, or away from the strip to be taken out.
/// </summary>
[DesignerCategory("Code")]
internal sealed class ClosableTabControl : TabControl
{
    private const int WM_PAINT = 0x000F;

    // Sizes in pixels at 100% scale.
    private const int ButtonSize = 14;
    private const int ButtonGap = 2;
    private const int TextPadding = 6;

    private int _hot = -1;
    private int _pressed = -1;

    // Dragging a tab to another position.
    private TabPage? _dragPage;
    private Point _dragStart;
    private bool _dragging;

    // How far from the strip of tabs a dragged tab has to be for it to be taken out, at 100% scale.
    private const int TearDistance = 40;

    /// <summary>
    /// A tab was dragged away from the strip, to the point given in screen coordinates. Not raised for
    /// the only tab. The dragging has ended when this is raised.
    /// </summary>
    public event Action<TabPage, Point>? TornOff;

    /// <summary>The close button of a tab was clicked.</summary>
    public event Action<TabPage>? CloseRequested;

    private int Scaled(int value) => value * DeviceDpi / 96;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyPadding();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        ApplyPadding();
    }

    /// <summary>Widens the tabs so that the button fits right of the centered title.</summary>
    private void ApplyPadding()
    {
        // Sent directly: setting the Padding property creates the window again.
        int x = Scaled(TextPadding) + Scaled(ButtonSize) - Scaled(ButtonGap);
        int y = Scaled(3);
        SendMessage(Handle, TCM_SETPADDING, 0, (y << 16) | x);
    }

    private const int TCM_SETPADDING = 0x132B;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);

    private Rectangle ButtonRect(int index)
    {
        Rectangle tab = GetTabRect(index);
        int size = Scaled(ButtonSize);
        return new Rectangle(tab.Right - size - Scaled(ButtonGap), tab.Top + (tab.Height - size) / 2, size, size);
    }

    private int ButtonAt(Point point)
    {
        for (int i = 0; i < TabCount; i++)
        {
            if (ButtonRect(i).Contains(point))
                return i;
        }
        return -1;
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);

        // The tabs keep their themed look: the buttons are drawn over what the control has painted.
        if (m.Msg == WM_PAINT && IsHandleCreated)
        {
            using Graphics graphics = CreateGraphics();
            if (Theme.Dark)
                DrawDarkTabs(graphics);
            else
                DrawHighlights(graphics);
            DrawButtons(graphics);
        }
    }

    /// <summary>
    /// In the light theme: the tabs that are to stand out are painted over, inside the frame that the
    /// control has drawn around them.
    /// </summary>
    private void DrawHighlights(Graphics graphics)
    {
        int buttonSpace = Scaled(ButtonSize) + Scaled(ButtonGap);
        for (int i = 0; i < TabCount; i++)
        {
            if (TabPages[i].Tag is not TabMarks { Highlight: true })
                continue;

            Rectangle rect = GetTabRect(i);
            bool current = i == SelectedIndex;
            var inside = Rectangle.FromLTRB(rect.Left + Scaled(2), rect.Top + Scaled(2), rect.Right - Scaled(2), rect.Bottom - (current ? 0 : Scaled(1)));
            using (var back = new SolidBrush(current ? Color.FromArgb(255, 193, 7) : Color.FromArgb(255, 224, 130)))
                graphics.FillRectangle(back, inside);

            var text = new Rectangle(rect.Left + Scaled(2), rect.Top, rect.Width - buttonSpace - Scaled(4), rect.Height);
            TextRenderer.DrawText(graphics, TabPages[i].Text, Font, text, Color.Black,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }
    }

    /// <summary>
    /// The tabs have no dark look of their own: in the dark theme the strip and its tabs are painted
    /// over what the control has drawn.
    /// </summary>
    private void DrawDarkTabs(Graphics graphics)
    {
        if (TabCount == 0)
            return;

        using (var strip = new SolidBrush(SystemColors.Control))
        {
            graphics.FillRectangle(strip, 0, 0, Width, GetTabRect(0).Bottom + Scaled(1));

            // The light frame around the page.
            using var frame = new Region(ClientRectangle);
            frame.Exclude(DisplayRectangle);
            graphics.FillRegion(strip, frame);
        }

        using var selected = new SolidBrush(Color.FromArgb(72, 72, 72));
        using var other = new SolidBrush(Color.FromArgb(45, 45, 45));
        using var accent = new SolidBrush(Color.FromArgb(96, 165, 250));
        // The tabs that are to stand out.
        using var marked = new SolidBrush(Color.FromArgb(255, 193, 7));
        using var markedOther = new SolidBrush(Color.FromArgb(190, 140, 0));
        int buttonSpace = Scaled(ButtonSize) + Scaled(ButtonGap);
        for (int i = 0; i < TabCount; i++)
        {
            Rectangle rect = GetTabRect(i);
            bool current = i == SelectedIndex;
            bool highlight = TabPages[i].Tag is TabMarks { Highlight: true };
            graphics.FillRectangle(highlight ? (current ? marked : markedOther) : current ? selected : other, rect.Left, rect.Top, rect.Width - 1, rect.Height);
            if (current)
                graphics.FillRectangle(accent, rect.Left, rect.Top, rect.Width - 1, Scaled(2));

            var text = new Rectangle(rect.Left + Scaled(2), rect.Top, rect.Width - buttonSpace - Scaled(4), rect.Height);
            TextRenderer.DrawText(graphics, TabPages[i].Text, Font, text,
                highlight ? Color.Black : current ? Color.White : Color.FromArgb(200, 200, 200),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }
    }

    private void DrawButtons(Graphics graphics)
    {
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        for (int i = 0; i < TabCount; i++)
        {
            Rectangle rect = ButtonRect(i);
            bool hot = i == _hot;
            if (hot)
            {
                using var back = new SolidBrush(i == _pressed ? Color.FromArgb(196, 43, 28) : Color.FromArgb(232, 17, 35));
                graphics.FillRectangle(back, rect);
            }

            int inset = Scaled(4);
            using var pen = new Pen(hot ? Color.White : Theme.Pick(Color.FromArgb(110, 110, 110), Color.FromArgb(190, 190, 190)), Math.Max(1f, DeviceDpi / 96f * 1.2f));
            graphics.DrawLine(pen, rect.Left + inset, rect.Top + inset, rect.Right - inset, rect.Bottom - inset);
            graphics.DrawLine(pen, rect.Right - inset, rect.Top + inset, rect.Left + inset, rect.Bottom - inset);
        }
    }

    private void SetHot(int index)
    {
        if (index == _hot)
            return;

        int old = _hot;
        _hot = index;
        foreach (int changed in new[] { old, index })
        {
            if (changed >= 0 && changed < TabCount)
                Invalidate(Rectangle.Inflate(ButtonRect(changed), 1, 1));
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        // Set by pressing a tab and cleared when the button is let go, or the mouse capture is lost.
        if (_dragPage is not null)
        {
            if (!_dragging)
            {
                // A drag starts once the mouse has moved far enough to not be a click.
                Size slack = SystemInformation.DragSize;
                if (Math.Abs(e.X - _dragStart.X) < slack.Width && Math.Abs(e.Y - _dragStart.Y) < slack.Height)
                    return;
                _dragging = true;
                Capture = true;
            }

            if (TornOff is not null && TabCount > 1 && TabPages.Contains(_dragPage))
            {
                var strip = new Rectangle(0, 0, Width, GetTabRect(0).Bottom);
                strip.Inflate(Scaled(TearDistance), Scaled(TearDistance));
                if (!strip.Contains(e.Location))
                {
                    TabPage page = _dragPage;
                    _dragPage = null;
                    _dragging = false;
                    _pressed = -1;
                    Capture = false;
                    TornOff(page, PointToScreen(e.Location));
                    return;
                }
            }
            DragTo(e.X);
            return;
        }

        SetHot(ButtonAt(e.Location));
    }

    /// <summary>Moves the dragged tab, one place at a time, until it is under the mouse.</summary>
    private void DragTo(int x)
    {
        // At most once past every other tab.
        for (int step = TabCount; step > 0 && _dragPage is not null; step--)
        {
            int from = TabPages.IndexOf(_dragPage);
            if (from < 0)
            {
                _dragPage = null;
                return;
            }

            // The tab trades places with a neighbour when the mouse has left it on that side, and only if
            // it then reaches the mouse. Otherwise tabs of different widths would trade back and forth.
            Rectangle rect = GetTabRect(from);
            int to;
            if (from + 1 < TabCount && x >= rect.Right && x >= rect.Left + GetTabRect(from + 1).Width)
                to = from + 1;
            else if (from > 0 && x < rect.Left && x < rect.Right - GetTabRect(from - 1).Width)
                to = from - 1;
            else
                return;
            TabPage other = TabPages[to];
            TabPages[to] = _dragPage;
            TabPages[from] = other;
            SelectedIndex = to;
            Invalidate();
            Update();
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture)
        {
            _dragPage = null;
            _dragging = false;
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        SetHot(-1);
        _pressed = -1;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left)
        {
            _pressed = ButtonAt(e.Location);
            if (_pressed >= 0)
                Invalidate(Rectangle.Inflate(ButtonRect(_pressed), 1, 1));

            // Pressing a tab outside its close button may be the start of dragging it.
            _dragPage = null;
            _dragging = false;
            if (_pressed < 0)
            {
                for (int i = 0; i < TabCount; i++)
                {
                    if (GetTabRect(i).Contains(e.Location))
                    {
                        _dragPage = TabPages[i];
                        _dragStart = e.Location;
                        break;
                    }
                }
            }
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left)
            return;

        bool dragged = _dragging;
        _dragPage = null;
        _dragging = false;
        if (dragged)
        {
            Capture = false;
            _pressed = -1;
            return;
        }

        int pressed = _pressed;
        _pressed = -1;
        if (pressed >= 0 && pressed < TabCount && pressed == ButtonAt(e.Location))
        {
            _hot = -1;
            CloseRequested?.Invoke(TabPages[pressed]);
        }
    }
}
