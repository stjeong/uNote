using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace uNote;

/// <summary>A tab control that shows a close button ("x") next to the title of every tab.</summary>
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
            DrawButtons(graphics);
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
            using var pen = new Pen(hot ? Color.White : Color.FromArgb(110, 110, 110), Math.Max(1f, DeviceDpi / 96f * 1.2f));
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
        SetHot(ButtonAt(e.Location));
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
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left)
            return;

        int pressed = _pressed;
        _pressed = -1;
        if (pressed >= 0 && pressed < TabCount && pressed == ButtonAt(e.Location))
        {
            _hot = -1;
            CloseRequested?.Invoke(TabPages[pressed]);
        }
    }
}
