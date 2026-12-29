using System.ComponentModel;
using System.Drawing.Imaging;
using System.Net;

namespace uNote;

// The commands for a diagram that was drawn from Mermaid: saving it as a picture, and showing it large.
internal sealed partial class HtmlView
{
    /// <summary>What the pieces and shapes of one diagram have in common: the text it was drawn from.</summary>
    private sealed class DiagramTag(string source)
    {
        public readonly string Source = source;
    }

    /// <summary>
    /// Whether a diagram that is wider than the page is drawn smaller, to fit. Without it the diagram
    /// keeps its size and the view scrolls.
    /// </summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool FitDiagrams { get; set; } = true;

    /// <summary>Whether the menu of a diagram offers to show it large: not in the window that does so.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool OffersLargeDiagram { get; set; } = true;

    /// <summary>The box around all that belongs to the diagram, in the document. Empty if nothing does.</summary>
    private Rectangle BoundsOf(DiagramTag tag)
    {
        Rectangle bounds = Rectangle.Empty;
        foreach (Shape shape in _shapes)
        {
            if (shape.Diagram == tag && shape.Rect is { Width: > 0, Height: > 0 })
                bounds = bounds.IsEmpty ? shape.Rect : Rectangle.Union(bounds, shape.Rect);
        }
        foreach (Frag frag in _frags)
        {
            if (frag.Diagram != tag)
                continue;
            var rect = new Rectangle(frag.X, frag.Y, frag.Width, frag.Height);
            bounds = bounds.IsEmpty ? rect : Rectangle.Union(bounds, rect);
        }
        return bounds;
    }

    /// <summary>The diagram at the place of the document. Null if there is none.</summary>
    private DiagramTag? DiagramAt(Point point)
    {
        var seen = new HashSet<DiagramTag>();
        foreach (Shape shape in _shapes)
        {
            if (shape.Diagram is { } tag && seen.Add(tag) && BoundsOf(tag).Contains(point))
                return tag;
        }
        return null;
    }

    /// <summary>The document that is nothing but the diagram.</summary>
    private static HtmlNode DiagramDocument(string source) =>
        HtmlParser.Parse($"<pre><code class=\"language-mermaid\">{WebUtility.HtmlEncode(source)}</code></pre>");

    /// <summary>
    /// The diagram as a picture, twice the size it has at the normal zoom on a screen of 96 DPI, in the
    /// colors of the theme. Null if the text is not a diagram that can be drawn.
    /// </summary>
    private static Bitmap? DiagramBitmap(string source, string? folder)
    {
        // A view of its own that is never shown lays the diagram out, in its full size.
        using var view = new HtmlView { FitDiagrams = false, Size = new Size(1200, 800) };
        view.CreateControl();
        view._zoom = 2 * 96.0 / view.DeviceDpi;
        view.SetContent(DiagramDocument(source), folder, reset: true);

        DiagramTag? tag = view._shapes.Select(shape => shape.Diagram).FirstOrDefault(found => found is not null);
        if (tag is null)
            return null;
        Rectangle bounds = view.BoundsOf(tag);
        if (bounds.IsEmpty)
            return null;
        bounds.Inflate(32, 32);
        // More than a picture can hold, or than anyone would want to open.
        if (bounds.Width > 16000 || bounds.Height > 16000)
            return null;

        // Without the part that says how clear a point is: the text is drawn by GDI, which leaves that part empty.
        var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        bitmap.SetResolution(192, 192);
        using (Graphics g = Graphics.FromImage(bitmap))
            view.PaintDocument(g, bounds, -bounds.X, -bounds.Y);
        return bitmap;
    }

    private void SaveDiagram(DiagramTag tag)
    {
        using var dialog = new SaveFileDialog
        {
            Title = "PNG 파일로 저장",
            Filter = "PNG 파일 (*.png)|*.png",
            DefaultExt = "png",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = "diagram.png",
        };
        if (_folder is not null && Directory.Exists(_folder))
            dialog.InitialDirectory = _folder;
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
            return;

        try
        {
            using Bitmap? bitmap = DiagramBitmap(tag.Source, _folder);
            if (bitmap is null)
            {
                MessageBox.Show(FindForm(), "다이어그램을 그림으로 만들 수 없습니다.", "uNote", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            bitmap.Save(dialog.FileName, ImageFormat.Png);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException or ArgumentException)
        {
            MessageBox.Show(FindForm(), $"파일을 저장할 수 없습니다.\n\n{dialog.FileName}\n\n{ex.Message}", "uNote", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ShowDiagramLarge(DiagramTag tag)
    {
        var window = new DiagramForm(tag.Source, _folder);
        window.Show(FindForm());
    }

    /// <summary>
    /// A window that shows one diagram, twice its size at first, with scroll bars when it does not fit.
    /// Ctrl with the wheel makes it larger and smaller.
    /// </summary>
    [DesignerCategory("Code")]
    private sealed class DiagramForm : Form
    {
        private readonly HtmlView _view = new() { Dock = DockStyle.Fill, FitDiagrams = false, OffersLargeDiagram = false };
        private int _percent = 200;

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

        public DiagramForm(string source, string? folder)
        {
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            if (Program.LoadIcon() is { } icon)
                Icon = icon;
            Controls.Add(_view);
            _view.SetZoom(_percent / 100.0);
            _view.ZoomWheel += direction =>
            {
                _percent = Math.Clamp(direction > 0 ? (_percent / 10 + 1) * 10 : (_percent + 9) / 10 * 10 - 10, 20, 500);
                _view.SetZoom(_percent / 100.0);
                ShowTitle();
            };
            _view.ShortcutPressed += keys =>
            {
                if (keys != Keys.Escape)
                    return false;
                BeginInvoke(Close);
                return true;
            };
            ShowTitle();
            Shown += (_, _) => _view.SetContent(DiagramDocument(source), folder, reset: true);
        }

        private void ShowTitle() => Text = $"다이어그램 - {_percent}%";

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int dark = Theme.Dark ? 1 : 0;
            DwmSetWindowAttribute(Handle, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref dark, sizeof(int));
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            // Four fifths of the screen that the window it comes from is on, in the middle of it.
            Rectangle area = Screen.FromControl(Owner ?? this).WorkingArea;
            Size = new Size(area.Width * 4 / 5, area.Height * 4 / 5);
            Location = new Point(area.X + (area.Width - Width) / 2, area.Y + (area.Height - Height) / 2);
        }
    }
}
