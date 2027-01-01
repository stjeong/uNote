using System.Text;

namespace uNote;

/// <summary>One open document: a tab holding an editor.</summary>
[System.ComponentModel.DesignerCategory("Code")]
internal sealed class DocPage : TabPage
{
    public EditorBox Editor { get; } = new();
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string? FilePath { get; set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string DisplayName { get; set; } = "";
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Encoding Encoding { get; set; } = TextFile.DefaultEncoding;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string NewLine { get; set; } = "\r\n";
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Dirty { get; set; }
    /// <summary>Whether the preview panel is shown while this tab is selected.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool PreviewOn { get; set; }
    /// <summary>With <see cref="PreviewOn"/>: the preview takes the place of the editor, instead of standing next to it.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool PreviewOnly { get; set; }

    /// <summary>Write time and size of the file when it was last read or written here. Null if there is no file.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public (DateTime Written, long Length)? FileStamp { get; set; }
    /// <summary>A changed stamp seen at the last check. The file is reloaded once it is seen twice, so not in the middle of a write.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public (DateTime Written, long Length)? PendingStamp { get; set; }

    /// <summary>The stamp of the file as it is now, or null if it cannot be read.</summary>
    public static (DateTime Written, long Length)? ReadStamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.LastWriteTimeUtc, info.Length) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public DocPage()
    {
        Padding = Padding.Empty;

        // The editor is placed by hand, so that the margin does not depend on how WinForms scales padding.
        BackColor = Editor.BackColor;
        Editor.Dock = DockStyle.None;
        Controls.Add(Editor);
    }

    /// <summary>Space left of and above the text, in pixels at 100% scale.</summary>
    private const int TextMargin = 10;

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);

        int margin = TextMargin * DeviceDpi / 96;
        Size size = ClientSize;
        Editor.Bounds = new Rectangle(margin, margin, Math.Max(0, size.Width - margin), Math.Max(0, size.Height - margin));
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        PerformLayout();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            // The preview panel is the window's, only lent to the tab while it is shown in place of the editor.
            foreach (PreviewPanel preview in Controls.OfType<PreviewPanel>().ToList())
                Controls.Remove(preview);
        }
        base.Dispose(disposing);
    }

    public bool IsMarkdownFile
    {
        get
        {
            string extension = Path.GetExtension(FilePath ?? "");
            return extension.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".markdown", StringComparison.OrdinalIgnoreCase);
        }
    }

    private static readonly HashSet<string> XmlExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".xml", ".xsd", ".xsl", ".xslt", ".xaml", ".config", ".csproj", ".vbproj", ".fsproj", ".vcxproj",
        ".props", ".targets", ".resx", ".svg", ".manifest", ".nuspec", ".appxmanifest", ".wsdl", ".plist",
    };

    public bool IsXmlFile => XmlExtensions.Contains(Path.GetExtension(FilePath ?? ""));

    public bool IsJsonFile
    {
        get
        {
            string extension = Path.GetExtension(FilePath ?? "").ToLowerInvariant();
            return extension is ".json" or ".jsonc" or ".geojson";
        }
    }

    public bool IsHtmlFile
    {
        get
        {
            string extension = Path.GetExtension(FilePath ?? "").ToLowerInvariant();
            return extension is ".html" or ".htm";
        }
    }

    /// <summary>Whether the text can be laid out again by the format button.</summary>
    public bool HasFormat => IsXmlFile || IsJsonFile;

    /// <summary>Whether the file has a preview (Ctrl+Shift+P).</summary>
    public bool HasPreview => IsMarkdownFile || IsXmlFile || IsJsonFile || IsHtmlFile;

    public void UpdateTitle()
    {
        Text = (Dirty ? "*" : "") + (MainForm.FolderTitleOf(this) ?? DisplayName);
        ToolTipText = FilePath ?? DisplayName;
    }
}

[System.ComponentModel.DesignerCategory("Code")]
internal sealed class MainForm : Form
{
    private const string AppName = "uNote";

    /// <summary>The program name with its version, as shown in the title bar.</summary>
    private static readonly string AppTitle = $"{AppName} {AboutForm.Version}";

    /// <summary>Command line argument of a window that is to start empty, without the last session.</summary>
    public const string NewWindowArgument = "--new";
    private readonly string[] _startupFiles;
    private readonly bool _restoreSession;
    private readonly ClosableTabControl _tabs = new() { Dock = DockStyle.Fill, ShowToolTips = true };
    private readonly MenuStrip _menu = new();
    private readonly StatusStrip _status = new();
    private readonly ToolStripStatusLabel _messageLabel = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripStatusLabel _positionLabel = new();
    private readonly ToolStripStatusLabel _fontLabel = new() { Visible = false };
    private readonly ToolStripStatusLabel _modeLabel = new();
    private readonly ToolStripStatusLabel _newLineLabel = new();
    private readonly ContextMenuStrip _newLineMenu = new();
    private readonly ContextMenuStrip _encodingMenu = new();
    /// <summary>The size that the editors and the preview of this window show their text in, in percent.</summary>
    private int _zoom = 100;
    private readonly ToolStripComboBox _zoomBox = new() { AutoSize = false, DropDownStyle = ComboBoxStyle.DropDown, MaxLength = 5 };
    /// <summary>Set while the text of the zoom box is written by the program.</summary>
    private bool _settingZoomText;
    private readonly ToolStripStatusLabel _encodingLabel = new();
    private readonly ContextMenuStrip _tabMenu = new();
    private readonly SplitContainer _split = new() { Dock = DockStyle.Fill, Panel2Collapsed = true };
    private readonly PreviewPanel _preview = new() { Dock = DockStyle.Fill };
    private readonly System.Windows.Forms.Timer _previewTimer = new() { Interval = 300 };
    private readonly Button _previewButton = new() { Visible = false, TabStop = false, FlatStyle = FlatStyle.System };
    private readonly System.Windows.Forms.Timer _watchTimer = new() { Interval = 1000 };
    private bool _askingReload;
    private readonly System.Windows.Forms.Timer _scrollTimer = new() { Interval = 50 };
    /// <summary>Top line of the editor that the preview was last scrolled to. NaN: the preview has to be scrolled again.</summary>
    private double _syncedLine = double.NaN;
    private readonly Button _formatButton = new() { Text = "format", Visible = false, TabStop = false, FlatStyle = FlatStyle.System };
    private bool _splitPlaced;
    private bool _fullScreen;
    private FormWindowState _stateBefore;
    private Rectangle _boundsBefore;
    private ToolStripMenuItem _previewItem = null!;
    private ToolStripMenuItem _markdownItem = null!;
    private ToolStripMenuItem _wordWrapItem = null!;
    private readonly Dictionary<ThemeMode, ToolStripMenuItem> _themeItems = [];
    private static bool _askedDeskInfoTheme;
    private ToolStripMenuItem _hexItem = null!;
    private ToolStripMenuItem _updateItem = null!;
    private readonly CancellationTokenSource _closed = new();
    private bool _closingForUpdate;

    // Says in the status bar that a newer version is out. Looked up after the start, and once a day.
    private readonly ToolStripStatusLabel _newVersionLabel = new()
    {
        Visible = false,
        IsLink = true,
        LinkBehavior = LinkBehavior.HoverUnderline,
        Padding = new Padding(6, 0, 6, 0),
        ToolTipText = "눌러서 업데이트",
    };
    private readonly System.Windows.Forms.Timer _versionTimer = new() { Interval = 24 * 60 * 60 * 1000 };
    private bool _lookingForVersion;

    private bool _wordWrap = true;
    private int _untitledCount;

    /// <summary>The main window, if this is a window that a tab was dragged out into. Null in the main window.</summary>
    private readonly MainForm? _mainWindow;
    /// <summary>Whether this is a window of its own, and not one that a tab was dragged out into.</summary>
    public bool IsRoot => _mainWindow is null;

    /// <summary>
    /// The first of the windows of their own: the one that does what is done once for the whole program,
    /// such as following the theme of DeskInfo.
    /// </summary>
    private bool IsPrimary => Application.OpenForms.OfType<MainForm>().FirstOrDefault(window => window.IsRoot) == this;

    /// <summary>Whether a tab of this window has shown a file.</summary>
    private bool _hadFile;

    /// <summary>Set when the program is ended: the windows were asked about and remembered already.</summary>
    private bool _exiting;

    /// <summary>The tabs that this window shows again, of a window that was open when the program was ended.</summary>
    private Session? _ownSession;

    /// <summary>Where a window that was opened from another one comes up. Null: where the last window was closed.</summary>
    private Rectangle? _startBounds;

    /// <summary>In the main window: the windows that tabs were dragged out into.</summary>
    private readonly List<MainForm> _floats = [];
    private const string DockText = "Docking to Main Window";
    private const int DockCommand = 0x1F10;
    private const int WM_SYSCOMMAND = 0x0112;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 2;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetSystemMenu(nint window, bool revert);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool AppendMenu(nint menu, uint flags, nint id, string? text);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);

    /// <param name="dockTo">The main window, for a window that takes a tab dragged out of it.</param>
    public MainForm(string[] startupFiles, MainForm? dockTo = null)
    {
        _mainWindow = dockTo;
        // A window opened with "새 창" starts empty; one started without files shows the last session again.
        _startupFiles = startupFiles.Where(argument => argument != NewWindowArgument).ToArray();
        _restoreSession = startupFiles.Length == 0 && dockTo is null;

        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1000, 700);
        Text = AppTitle;
        if (Program.LoadIcon() is { } icon)
            Icon = icon;
        AllowDrop = true;

        BuildMenu();

        _status.Items.AddRange(new ToolStripItem[]
        {
            _messageLabel, _newVersionLabel, _positionLabel, _fontLabel, _modeLabel, _newLineLabel, _encodingLabel, _zoomBox,
        });
        foreach (int percent in new[] { 100, 125, 150, 175, 200 })
            _zoomBox.Items.Add($"{percent}%");
        _zoomBox.ToolTipText = "확대/축소 (Ctrl+마우스 휠)";
        _zoomBox.Margin = new Padding(4, 1, 2, 1);
        SizeZoomBox();
        ShowZoom();
        _zoomBox.SelectedIndexChanged += (_, _) =>
        {
            if (!_settingZoomText)
                TakeZoomText(toEditor: true);
        };
        _zoomBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.Handled = e.SuppressKeyPress = true;
                TakeZoomText(toEditor: true);
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.Handled = e.SuppressKeyPress = true;
                ShowZoom();
                FocusContentLater();
            }
        };
        _zoomBox.LostFocus += (_, _) => TakeZoomText(toEditor: false);
        DpiChanged += (_, _) => SizeZoomBox();
        _preview.ZoomWheel += StepZoom;
        _newVersionLabel.Click += (_, _) => CheckForUpdate();
        ColorNewVersionLabel();
        foreach (ToolStripStatusLabel label in new[] { _positionLabel, _fontLabel, _modeLabel, _newLineLabel, _encodingLabel })
        {
            label.BorderSides = ToolStripStatusLabelBorderSides.Left;
            label.Padding = new Padding(6, 0, 6, 0);
        }

        // The line break label opens a menu with the other kind of line break.
        _newLineLabel.Click += (_, _) => ShowNewLineMenu();
        _newLineLabel.MouseEnter += (_, _) => _status.Cursor = Cursors.Hand;
        _newLineLabel.MouseLeave += (_, _) => _status.Cursor = Cursors.Default;
        // The encoding label opens the list of the encodings, for a tab with text.
        _encodingLabel.Click += (_, _) => ShowEncodingMenu();
        _encodingLabel.MouseEnter += (_, _) => _status.Cursor = Current is null ? Cursors.Default : Cursors.Hand;
        _encodingLabel.MouseLeave += (_, _) => _status.Cursor = Cursors.Default;

        // "열기" lists the files next to the tab's file that have the same extension.
        var siblings = new ToolStripMenuItem("열기(&O)");
        _tabMenu.Items.Add(siblings);
        // With nothing to list (a tab without a file, a folder that cannot be read) it asks for the file.
        siblings.Click += (_, _) =>
        {
            if (siblings.DropDownItems.Count == 0 && _tabs.SelectedTab is { } tab)
                BeginInvoke(() => OpenInTabWithDialog(tab));
        };
        var openFolder = new ToolStripMenuItem("Open containing folder", null, (_, _) => OpenContainingFolder(_tabs.SelectedTab));
        _tabMenu.Items.Add(openFolder);
        var copyPath = new ToolStripMenuItem("Copy Full Path", null, (_, _) => CopyFullPath(_tabs.SelectedTab));
        _tabMenu.Items.Add(copyPath);
        var deleteFile = new ToolStripMenuItem("파일 삭제(&D)", null, (_, _) => DeleteFileOf(_tabs.SelectedTab));
        var folderTitle = new ToolStripMenuItem("디렉터리 이름으로 보기(&N)", null, (_, _) =>
        {
            if (_tabs.SelectedTab is { } tab)
                SetFolderTitle(tab, !IsFolderTitled(tab));
        });
        _tabMenu.Opening += (_, _) =>
        {
            FillSiblings(siblings);
            openFolder.Enabled = copyPath.Enabled = deleteFile.Enabled = folderTitle.Enabled = PathOf(_tabs.SelectedTab) is not null;
            folderTitle.Checked = _tabs.SelectedTab is { } tab && IsFolderTitled(tab);
        };
        _tabMenu.Items.Add("닫기(&C)", null, (_, _) => CloseTab(_tabs.SelectedTab));
        _tabMenu.Items.Add(deleteFile);
        _tabMenu.Items.Add(new ToolStripSeparator());
        _tabMenu.Items.Add(folderTitle);
        // The key is taken in ProcessCmdKey: the menu of the tabs is not one that keys are looked up in.
        var highlight = new ToolStripMenuItem("강조(&E)", null, (_, _) =>
        {
            if (_tabs.SelectedTab is { } tab)
                SetHighlight(tab, !IsHighlighted(tab));
        })
        { ShortcutKeyDisplayString = "Ctrl+Shift+T" };
        _tabMenu.Opening += (_, _) => highlight.Checked = _tabs.SelectedTab is { } tab && IsHighlighted(tab);
        _tabMenu.Items.Add(highlight);
        if (dockTo is not null)
        {
            _tabMenu.Items.Add(new ToolStripSeparator());
            _tabMenu.Items.Add(DockText, null, (_, _) => BeginInvoke(DockToMain));
            // The program is updated from the main window, which knows of every window.
            _updateItem.Available = false;
        }
        _tabs.TornOff += TearOff;
        _tabs.SelectedIndexChanged += (_, _) =>
        {
            UpdateUi();
            FocusContentLater();
        };
        _tabs.MouseUp += OnTabsMouseUp;
        _tabs.CloseRequested += page => CloseTab(page);

        // Docking is laid out from the last control added to the first.
        _split.Panel1.Controls.Add(_tabs);
        _split.Panel2.Controls.Add(_preview);

        // The preview button lies over the right end of the tab strip.
        _split.Panel1.Controls.Add(_previewButton);
        _previewButton.BringToFront();
        _split.Panel1.Controls.Add(_formatButton);
        _formatButton.BringToFront();
        _formatButton.Click += (_, _) => FormatText();
        _previewButton.Click += (_, _) => TogglePreview();
        _previewButton.FontChanged += (_, _) => PlacePreviewButton();
        _formatButton.FontChanged += (_, _) => PlacePreviewButton();
        _split.Panel1.Resize += (_, _) => PlacePreviewButton();
        DpiChanged += (_, _) => BeginInvoke(PlacePreviewButton);
        // Keys pressed while the preview has the focus do not reach the form: its shortcuts are run from here.
        _preview.ShortcutPressed += RunShortcut;
        _preview.FileLinkClicked += OpenLinkedFile;
        _previewTimer.Tick += (_, _) => SyncPreview();
        _scrollTimer.Tick += (_, _) => SyncPreviewScroll();
        _preview.LineScrolled += line =>
        {
            // The preview was scrolled by the user: the editor follows, and that is not sent back.
            if (Current is { PreviewOn: true, HasPreview: true } page)
            {
                page.Editor.ScrollToLine(line);
                _syncedLine = page.Editor.TopLine;
            }
        };
        _watchTimer.Tick += (_, _) => CheckFileChanged();
        _watchTimer.Start();
        if (Theme.Dark)
            _status.RenderMode = ToolStripRenderMode.ManagerRenderMode;
        Controls.Add(_split);
        Controls.Add(_status);
        Controls.Add(_menu);
        MainMenuStrip = _menu;
    }

    private DocPage? Current => _tabs.SelectedTab as DocPage;

    private IEnumerable<DocPage> Pages => _tabs.TabPages.OfType<DocPage>();

    /// <summary>The tab that shows the file, as text or as a hex dump.</summary>
    private TabPage? FindTab(string path, TabPage? except = null)
    {
        foreach (TabPage tab in _tabs.TabPages)
        {
            string? tabPath = tab switch
            {
                DocPage page => page.FilePath,
                HexPage hex => hex.FilePath,
                PdfPage pdf => pdf.FilePath,
                SqlitePage sqlite => sqlite.FilePath,
                PfxPage pfx => pfx.FilePath,
                _ => null,
            };
            if (tab != except && string.Equals(tabPath, path, StringComparison.OrdinalIgnoreCase))
                return tab;
        }
        return null;
    }

    private void BuildMenu()
    {
        var file = new ToolStripMenuItem("파일(&F)");
        file.DropDownItems.Add(Item("새 탭(&T)", Keys.Control | Keys.T, () => NewTab()));
        file.DropDownItems.Add(Item("새 창(&N)", Keys.Control | Keys.N, NewWindow));
        file.DropDownItems.Add(Item("열기(&O)...", Keys.Control | Keys.O, OpenWithDialog));
        var recent = new ToolStripMenuItem("최근 열어본 파일(&R)");
        file.DropDownItems.Add(recent);
        file.DropDownOpening += (_, _) => FillRecent(recent);
        file.DropDownItems.Add(Item("저장(&S)", Keys.Control | Keys.S, () => Save(Current)));
        file.DropDownItems.Add(Item("다른 이름으로 저장(&A)...", Keys.Control | Keys.Shift | Keys.S, () => SaveAs(Current)));
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add(Item("탭 닫기(&C)", Keys.Control | Keys.W, () => CloseTab(_tabs.SelectedTab)));
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add(Item("끝내기(&X)", Keys.None, ExitProgram));

        // The editor handles these keys itself, so they are shown but not registered as menu shortcuts.
        ToolStripMenuItem undo = Item("실행 취소(&U)", "Ctrl+Z", () => Current?.Editor.Undo());
        ToolStripMenuItem redo = Item("다시 실행(&R)", "Ctrl+Y", () => Current?.Editor.Redo());
        ToolStripMenuItem cut = Item("잘라내기(&T)", "Ctrl+X", () => Current?.Editor.CutOrLine());
        ToolStripMenuItem copy = Item("복사(&C)", "Ctrl+C", () => Current?.Editor.Copy());
        ToolStripMenuItem paste = Item("붙여넣기(&P)", "Ctrl+V", () => Current?.Editor.PastePlain());
        ToolStripMenuItem selectAll = Item("모두 선택(&A)", "Ctrl+A", () => Current?.Editor.SelectAll());
        var edit = new ToolStripMenuItem("편집(&E)");
        edit.DropDownItems.AddRange(new ToolStripItem[]
        {
            undo, redo, new ToolStripSeparator(), cut, copy, paste, new ToolStripSeparator(), selectAll,
            new ToolStripSeparator(),
            Item("찾기 및 바꾸기(&F)...", Keys.Control | Keys.F, ShowFind),
        });
        edit.DropDownOpening += (_, _) =>
        {
            EditorBox? editor = Current?.Editor;
            undo.Enabled = editor?.CanUndo == true;
            redo.Enabled = editor?.CanRedo == true;
            // Without a selection the line of the caret is cut.
            cut.Enabled = editor is { ReadOnly: false };
            copy.Enabled = editor?.SelectionLength > 0;
            paste.Enabled = editor is not null && Clipboard.ContainsText();
            selectAll.Enabled = editor is not null;
        };

        // Enabled only for the files they are for. A disabled item would let its shortcut through to the
        // editor, so the keys are taken before the menu sees them (ProcessCmdKey).
        _markdownItem = Item("Markdown 서식(&M)", Keys.Control | Keys.Shift | Keys.M, ToggleMarkdown);
        _previewItem = Item("미리 보기(&P)", Keys.Control | Keys.Shift | Keys.P, TogglePreview);
        _wordWrapItem = Item("자동 줄 바꿈(&W)", Keys.None, ToggleWordWrap);
        _wordWrapItem.Checked = _wordWrap;
        var view = new ToolStripMenuItem("보기(&V)");
        view.DropDownItems.Add(_markdownItem);
        view.DropDownItems.Add(_previewItem);
        view.DropDownItems.Add(_wordWrapItem);
        var theme = new ToolStripMenuItem("테마(&T)");
        foreach ((ThemeMode mode, string text) in new[] { (ThemeMode.Light, "Light"), (ThemeMode.Dark, "Dark"), (ThemeMode.Default, "기본") })
        {
            _themeItems[mode] = Item(text, Keys.None, () => ChangeTheme(() => Theme.SetMode(mode)));
            theme.DropDownItems.Add(_themeItems[mode]);
        }
        CheckThemeItem();
        view.DropDownItems.Add(theme);
        view.DropDownItems.Add(Item("글꼴(&F)...", Keys.None, ChooseFont));
        _hexItem = Item("HEX 덤프로 보기(&H)", Keys.None, ToggleHexDump);
        view.DropDownItems.Add(new ToolStripSeparator());
        view.DropDownItems.Add(_hexItem);

        var help = new ToolStripMenuItem("도움말(&H)");
        _updateItem = Item("최신 버전 업데이트(&U)...", Keys.None, CheckForUpdate);
        help.DropDownItems.Add(_updateItem);
        help.DropDownItems.Add(new ToolStripSeparator());
        help.DropDownItems.Add(Item("정보(&A)", Keys.None, ShowAbout));

        // The commands of the extensions. Filled each time it opens: the extensions can be read again.
        var extensions = new ToolStripMenuItem("확장(&X)");
        FillExtensions(extensions);
        extensions.DropDownOpening += (_, _) => FillExtensions(extensions);

        var tools = new ToolStripMenuItem("도구(&T)");
        tools.DropDownItems.Add(Item("설정(&S)...", Keys.None, ShowSettings));

        _menu.Items.AddRange(new ToolStripItem[] { file, edit, view, tools, extensions, help });
    }

    private static ToolStripMenuItem Item(string text, Keys shortcut, Action action)
    {
        var item = new ToolStripMenuItem(text, null, (_, _) => action());
        if (shortcut != Keys.None)
            item.ShortcutKeys = shortcut;
        return item;
    }

    private static ToolStripMenuItem Item(string text, string shortcutText, Action action)
    {
        return new ToolStripMenuItem(text, null, (_, _) => action()) { ShortcutKeyDisplayString = shortcutText };
    }

    private void FillExtensions(ToolStripMenuItem menu)
    {
        while (menu.DropDownItems.Count > 0)
            menu.DropDownItems[0].Dispose();

        // One menu for every extension, named after it, with the commands of that extension.
        foreach (IGrouping<string, ExtensionCommand> extension in Extensions.Commands.GroupBy(command => command.Extension))
        {
            // Disabled while the file of the tab is not one the extension is for.
            string? path = Current?.FilePath;
            bool open = Current is not null;
            var group = new ToolStripMenuItem(extension.Key.Replace("&", "&&"))
            {
                Enabled = open && extension.Any(command => command.AppliesTo(path)),
            };
            // In the order of their keys, so that a key is found by looking down the list. Commands
            // without keys follow, in the order the extension added them.
            foreach (ExtensionCommand command in extension.OrderBy(command => command.KeyText.Length == 0)
                         .ThenBy(command => command.KeyText, StringComparer.OrdinalIgnoreCase))
            {
                ToolStripMenuItem item = Item(command.Name.Replace("&", "&&"), command.KeyText, () => RunExtension(command));
                item.Enabled = open && command.AppliesTo(path);
                group.DropDownItems.Add(item);
            }
            menu.DropDownItems.Add(group);
        }
        if (Extensions.Commands.Count == 0)
            menu.DropDownItems.Add(new ToolStripMenuItem("(확장 명령 없음)") { Enabled = false });

        menu.DropDownItems.Add(new ToolStripSeparator());
        menu.DropDownItems.Add(Item("확장 관리(&M)...", Keys.None, ManageExtensions));
        menu.DropDownItems.Add(Item("확장 다시 읽기(&R)", Keys.None, ReloadExtensions));
        if (Extensions.Errors.Count > 0)
            menu.DropDownItems.Add(Item("읽지 못한 확장(&E)...", Keys.None, ShowExtensionErrors));
    }

    private void ManageExtensions()
    {
        _chord = Keys.None;
        using var form = new ExtensionsForm(OpenFolder);
        form.ShowDialog(this);
    }

    private void ReloadExtensions()
    {
        _chord = Keys.None;
        Extensions.Load();
        _messageLabel.Text = $"확장 명령 {Extensions.Commands.Count}개를 읽었습니다.";
        if (Extensions.Errors.Count > 0)
            ShowExtensionErrors();
    }

    private void ShowExtensionErrors()
    {
        ShowError("읽지 못한 확장이 있습니다.\n\n" + string.Join("\n\n", Extensions.Errors));
    }

    /// <summary>The first key of a command with two keys, while the second is waited for. None otherwise.</summary>
    private Keys _chord;

    /// <summary>
    /// Runs the extension command that the key stands for, or takes the key as the first of two.
    /// Returns false if the key is not for an extension. The editor asks before it handles a key itself.
    /// </summary>
    internal bool RunExtensionKey(Keys keys)
    {
        // Only the commands for the file of the tab: the keys of the others stay what they are without them.
        List<ExtensionCommand> commands = Current is { } current
            ? Extensions.Commands.Where(command => command.AppliesTo(current.FilePath)).ToList() : [];
        if (commands.Count == 0)
        {
            _chord = Keys.None;
            return false;
        }

        // A modifier that goes down on its own, before the key it belongs to.
        Keys code = keys & Keys.KeyCode;
        if (code is Keys.ControlKey or Keys.ShiftKey or Keys.Menu)
            return false;

        if (_chord != Keys.None)
        {
            Keys first = _chord;
            _chord = Keys.None;
            // The input method has taken the key for a character that is being composed.
            if (code == Keys.ProcessKey)
            {
                _messageLabel.Text = "";
                return false;
            }

            if (commands.FirstOrDefault(command => command.First == first && command.IsSecond(keys)) is { } second)
                RunExtension(second);
            else
                _messageLabel.Text = $"({ExtensionKeys.Format(first)}, {ExtensionKeys.Format(keys)}) 키 조합은 명령이 아닙니다.";
            return true;
        }

        if (commands.FirstOrDefault(command => command.First == keys && command.Second == Keys.None) is { } single)
        {
            RunExtension(single);
            return true;
        }
        if (commands.Any(command => command.First == keys && command.Second != Keys.None))
        {
            _chord = keys;
            _messageLabel.Text = $"({ExtensionKeys.Format(keys)}) 키를 눌렀습니다. 명령의 두 번째 키를 기다리는 중...";
            return true;
        }
        return false;
    }

    private void RunExtension(ExtensionCommand command)
    {
        if (Current is not { } page)
        {
            _messageLabel.Text = "확장 명령은 텍스트를 편집하는 탭에서 쓸 수 있습니다.";
            return;
        }

        if (!command.AppliesTo(page.FilePath))
        {
            _messageLabel.Text = $"이 확장 명령은 {string.Join(", ", command.FileTypes!.Select(type => "*." + type))} 파일에서 쓸 수 있습니다.";
            return;
        }

        Extensions.Window = this;
        _messageLabel.Text = "";
        try
        {
            command.Execute(new ExtensionEditor(page, () => Save(page)));
        }
        // Whatever the code of an extension throws is shown, and the program goes on.
        catch (Exception ex)
        {
            ShowError($"확장 명령 \"{command.Name}\"({command.Extension})에서 오류가 났습니다.\n\n{ex.Message}");
        }
    }

    /// <summary>Shows a text of an extension in the status bar.</summary>
    internal void ShowStatus(string text) => _messageLabel.Text = text;

    /// <summary>Opens a file for an extension.</summary>
    internal void OpenFromExtension(string path) => OpenFile(path);

    /// <summary>Smallest window size, in pixels at 100% scale.</summary>
    private static readonly Size SmallestSize = new(600, 400);

    /// <summary>Sets the smallest window size for the current DPI. Set outright each time, not scaled from the last value.</summary>
    private void ApplyMinimumSize()
    {
        MinimumSize = new Size(SmallestSize.Width * DeviceDpi / 96, SmallestSize.Height * DeviceDpi / 96);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Remote.Mark(Handle, main: _mainWindow is null);

        // Once, when the main window is made: DeskInfo is asked for its theme, and answers this window.
        if (_mainWindow is null && !_askedDeskInfoTheme)
        {
            _askedDeskInfoTheme = true;
            Theme.AskDeskInfo(Handle);
        }

        // The menu of the title bar (right click on it) gets the command too.
        if (_mainWindow is not null && GetSystemMenu(Handle, false) is not 0 and var menu)
        {
            AppendMenu(menu, 0x800, 0, null);
            AppendMenu(menu, 0, DockCommand, DockText);
        }
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        Remote.Unmark(Handle);
        base.OnHandleDestroyed(e);
    }

    /// <summary>
    /// Answers "uNote.exe /add file" of another process. A query is for every window of this process:
    /// the one that has the file open shows it. Otherwise this window opens the file in a new tab.
    /// </summary>
    private bool AnswerRemote(int command, string path)
    {
        if (command == Remote.NewWindow)
        {
            string[] files = path.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            // After the answer has been given: the other process waits for it.
            BeginInvoke(() => OpenRootWindow(files));
            return true;
        }
        if (command == Remote.Query)
        {
            foreach (MainForm window in Application.OpenForms.OfType<MainForm>())
            {
                if (window.FindTab(path) is { } tab)
                {
                    // After the answer has been given: the other process waits for it.
                    BeginInvoke(() =>
                    {
                        if (!window.IsDisposed && window._tabs.TabPages.Contains(tab))
                        {
                            window._tabs.SelectedTab = tab;
                            Remote.BringToFront(window.Handle);
                        }
                    });
                    return true;
                }
            }
            return false;
        }

        BeginInvoke(() =>
        {
            Remote.BringToFront(Handle);
            if (path.Length > 0)
                OpenFile(path);
        });
        return true;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Remote.WM_COPYDATA && Remote.Read(m.LParam) is var (command, path))
        {
            m.Result = AnswerRemote(command, path) ? 1 : 0;
            return;
        }
        if (m.Msg == Theme.SetCurrentThemeMessage && m.Msg != 0)
        {
            // DeskInfo sends it to every window: the main window acts on it, for all of them. Not from
            // within the message, as the windows are made again when the theme changes.
            if (IsRoot && IsPrimary)
            {
                // lParam: the window of DeskInfo, which is then told that this program runs.
                DeskInfo.SetWindow(m.LParam);
                bool dark = m.WParam != 0;
                BeginInvoke(() => ChangeTheme(() => Theme.SetDeskInfoTheme(dark)));
            }
            return;
        }
        if (m.Msg == WM_SYSCOMMAND && (int)m.WParam == DockCommand && _mainWindow is not null)
        {
            BeginInvoke(DockToMain);
            return;
        }
        base.WndProc(ref m);
    }

    /// <summary>
    /// A tab was dragged away from the strip: it goes into a window of its own, which opens under the mouse
    /// and is moved along with it until the button is let go.
    /// </summary>
    private void TearOff(TabPage page, Point screen)
    {
        if (_tabs.TabCount < 2 || !_tabs.TabPages.Contains(page))
            return;

        MainForm main = _mainWindow ?? this;
        var window = new MainForm([], main);
        main._floats.Add(window);
        if (window._wordWrap != _wordWrap)
            window.ToggleWordWrap();
        window.SetZoom(_zoom);

        Release(page);
        window.Adopt(page);

        // As large as this window, with its title bar under the mouse.
        Size size = WindowState == FormWindowState.Normal ? Size : RestoreBounds.Size;
        window.StartPosition = FormStartPosition.Manual;
        window.Bounds = new Rectangle(screen.X - 120 * DeviceDpi / 96, screen.Y - 12 * DeviceDpi / 96, size.Width, size.Height);
        window.Show();
        window.Activate();

        // With the button still held, Windows is told that the title bar was pressed: the window follows the mouse.
        if ((MouseButtons & MouseButtons.Left) != 0)
        {
            window.BeginInvoke(() =>
            {
                ReleaseCapture();
                SendMessage(window.Handle, WM_NCLBUTTONDOWN, HTCAPTION, 0);
            });
        }
    }

    /// <summary>
    /// A link to a file was clicked in the preview: the file is shown in a window of its own, with the
    /// preview as this tab has it, at the heading that the link names. A file that is open already is
    /// shown where it is.
    /// </summary>
    private void OpenLinkedFile(string path, string? heading)
    {
        if (!File.Exists(path))
        {
            _messageLabel.Text = $"링크의 파일이 없습니다: {path}";
            return;
        }

        foreach (MainForm open in Application.OpenForms.OfType<MainForm>())
        {
            if (open.FindTab(path) is { } shown)
            {
                open._tabs.SelectedTab = shown;
                if (open != this)
                    Remote.BringToFront(open.Handle);
                open.ShowHeading(shown, heading);
                return;
            }
        }

        MainForm main = _mainWindow ?? this;
        var window = new MainForm([], main);
        TabPage tab;
        try
        {
            tab = window.CreateTab(path, hexDump: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            window.Dispose();
            ShowError($"파일을 열 수 없습니다.\n\n{path}\n\n{ex.Message}");
            return;
        }

        RecentFiles.Add(path);
        main._floats.Add(window);
        if (window._wordWrap != _wordWrap)
            window.ToggleWordWrap();
        window.SetZoom(_zoom);
        if (tab is DocPage { HasPreview: true } document && Current is { PreviewOn: true } from)
            (document.PreviewOn, document.PreviewOnly) = (true, from.PreviewOnly);
        window.Adopt(tab);

        // As large as this window, a little to the right of and below it.
        Rectangle bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        int step = 32 * DeviceDpi / 96;
        window.StartPosition = FormStartPosition.Manual;
        window.Bounds = new Rectangle(bounds.X + step, bounds.Y + step, bounds.Width, bounds.Height);
        window.Show();
        window.Activate();
        // After the window has shown its tab, which it does once it is up.
        window.BeginInvoke(() => window.ShowHeading(tab, heading));
    }

    /// <summary>Scrolls the tab, if it is the current one, to the heading of its Markdown with the id.</summary>
    private void ShowHeading(TabPage tab, string? id)
    {
        if (id is null || IsDisposed || tab is not DocPage { IsMarkdownFile: true } page || Current != page)
            return;

        // The preview knows where it shows the heading, and the editor follows it. Without the preview
        // the editor goes to the line of the heading.
        if (page.PreviewOn && _preview.ScrollToId(id))
            return;
        if (PreviewPanel.HeadingLine(page.Editor.Text, id) is { } line)
        {
            page.Editor.ScrollToLine(line);
            _syncedLine = double.NaN;
        }
    }

    /// <summary>Takes the tab out of this window without closing it.</summary>
    private void Release(TabPage page)
    {
        int index = _tabs.TabPages.IndexOf(page);
        if (index < 0)
            return;

        _tabs.TabPages.Remove(page);
        if (_tabs.TabCount > 0)
        {
            _tabs.SelectedIndex = Math.Min(index, _tabs.TabCount - 1);
            UpdateUi();
        }
        else
        {
            // Takes the preview back if the tab had it, and ends the full screen.
            SyncPreview();
        }
    }

    /// <summary>Puts a tab that came out of another window into this one, and selects it.</summary>
    private void Adopt(TabPage page)
    {
        if (page is DocPage document)
        {
            document.Editor.SetWordWrap(_wordWrap);
            document.Editor.ZoomPercent = _zoom;
        }
        _tabs.TabPages.Add(page);
        _tabs.SelectedTab = page;
        // Before the window is shown there is nothing to update yet: that is done when it is shown.
        if (IsHandleCreated)
            UpdateUi();
    }

    /// <summary>Moves the tabs of this window back into the main window, and closes this window.</summary>
    private void DockToMain()
    {
        if (_mainWindow is not { IsDisposed: false } main || IsDisposed)
            return;

        TabPage? selected = _tabs.SelectedTab;
        foreach (TabPage page in _tabs.TabPages.Cast<TabPage>().ToList())
        {
            Release(page);
            main.Adopt(page);
            // Text sizes are set per character in the editors, for the DPI of the window they were in.
            if (page is DocPage document && main.DeviceDpi != DeviceDpi)
                document.Editor.Restyle();
        }
        if (selected is not null)
            main._tabs.SelectedTab = selected;

        Close();
        if (main.WindowState == FormWindowState.Minimized)
            main.WindowState = FormWindowState.Normal;
        main.Activate();
    }

    /// <summary>Brings the tabs of every window that was dragged out back into this, the main window.</summary>
    private void DockAllFloats()
    {
        foreach (MainForm window in _floats.ToList())
            window.DockToMain();
    }

    private void PageEdited(DocPage page)
    {
        if (page == Current && page.PreviewOn)
        {
            // Refresh the preview once typing pauses.
            _previewTimer.Stop();
            _previewTimer.Start();
        }
    }

    private void PageSelectionChanged(DocPage page)
    {
        if (page == Current)
        {
            _messageLabel.Text = "";
            UpdatePosition();
        }
    }

    private void HexPageChanged(HexPage hex)
    {
        if (_tabs.SelectedTab == hex)
            UpdateUi();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ApplyMinimumSize();

        // A window that a tab was dragged out into is placed by the window it came from.
        if (_mainWindow is not null)
            return;

        if (_startBounds is { } start)
        {
            Location = start.Location;
            ApplyMinimumSize();
            Size = new Size(Math.Max(start.Width, MinimumSize.Width), Math.Max(start.Height, MinimumSize.Height));
            return;
        }

        if (WindowPlacement.Load() is not { } saved)
            return;

        // The place is used only if enough of the window would be on a screen that is still there.
        Rectangle bounds = saved.Bounds;
        bool onScreen = Screen.AllScreens.Any(screen =>
        {
            Rectangle seen = Rectangle.Intersect(screen.WorkingArea, bounds);
            return seen.Width >= 100 && seen.Height >= 50;
        });
        if (onScreen)
            Location = bounds.Location;

        // Moving to a screen with another scale changes the DPI, so the sizes are set after the move.
        ApplyMinimumSize();
        Size = new Size(Math.Max(bounds.Width, MinimumSize.Width), Math.Max(bounds.Height, MinimumSize.Height));
        if (saved.Maximized)
            WindowState = FormWindowState.Maximized;
    }

    /// <summary>The default color of a link cannot be read on a dark status bar.</summary>
    private void ColorNewVersionLabel() =>
        _newVersionLabel.LinkColor = _newVersionLabel.ActiveLinkColor = _newVersionLabel.VisitedLinkColor =
            Theme.Pick(Color.FromArgb(0, 102, 204), Color.FromArgb(108, 182, 255));

    /// <summary>
    /// Asks GitHub for the latest version, without a word if that fails or there is nothing new:
    /// nobody asked. A newer version is named in the status bar until the program is updated.
    /// </summary>
    private async void LookForNewVersion()
    {
        if (_lookingForVersion || IsDisposed)
            return;

        _lookingForVersion = true;
        try
        {
            ReleaseInfo latest = await Updater.GetLatestAsync(_closed.Token);
            if (IsDisposed)
                return;

            bool newer = latest.Version > Updater.CurrentVersion;
            _newVersionLabel.Text = newer ? $"새 버전 {latest.Version}이 있습니다" : "";
            _newVersionLabel.Visible = newer;
        }
        catch (Exception ex) when (ex is UpdateException or OperationCanceledException or ObjectDisposedException)
        {
            // Not reachable now: the next day asks again.
        }
        finally
        {
            _lookingForVersion = false;
        }
    }

    /// <summary>
    /// Gives the keyboard to what the selected tab shows, the editor as a rule, once the messages at hand
    /// are done with. Without it the tabs themselves would have it, and there would be no caret.
    /// </summary>
    private void FocusContentLater()
    {
        if (!IsHandleCreated || IsDisposed)
            return;

        BeginInvoke(() =>
        {
            if (IsDisposed)
                return;

            Control? content = _tabs.SelectedTab switch
            {
                DocPage { PreviewOn: true, PreviewOnly: true, HasPreview: true } => null,
                DocPage page => page.Editor,
                HexPage hex => hex.View,
                PdfPage pdf => pdf.Viewer,
                SqlitePage sqlite => sqlite.QueryBox,
                PfxPage pfx => pfx.FocusTarget,
                _ => null,
            };
            if (content is not null)
                content.Focus();
            else if (_tabs.SelectedTab is DocPage)
                _preview.FocusView();
        });
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);

        // The first tab is selected without a change of the selection: with one tab alone, nothing
        // else would bring the keyboard to the editor when the window comes up.
        FocusContentLater();

        // The main window looks: it is the one the program is updated from.
        if (_mainWindow is null)
        {
            _versionTimer.Tick += (_, _) => LookForNewVersion();
            _versionTimer.Start();
            LookForNewVersion();
        }

        // A window that a tab was dragged out into has its tab already, and nothing of the last session.
        if (_mainWindow is not null)
        {
            if (DeviceDpi != _mainWindow.DeviceDpi)
            {
                foreach (DocPage page in Pages)
                    page.Editor.Restyle();
            }
            UpdateUi();
            return;
        }

        Session? session = _ownSession ?? Session.Load();
        if (session is not null && session.WordWrap != _wordWrap)
            ToggleWordWrap();
        if (_restoreSession && session is not null)
            RestoreSession(session);

        // A file named on the command line is shown the way the last session showed it, if it was open then.
        // That is also how the tabs come back after an update, which starts the program with its files.
        foreach (string path in _startupFiles)
        {
            if (OpenFile(path) is { } tab && !_restoreSession && session is not null && PathOf(tab) is { } opened &&
                session.Files.FirstOrDefault(file => string.Equals(file.Path, opened, StringComparison.OrdinalIgnoreCase)) is { } saved)
            {
                if (saved.HexDump && tab is DocPage)
                {
                    _tabs.SelectedTab = tab;
                    ToggleHexDump();
                    if (_tabs.SelectedTab is { } dump && dump != tab)
                        ApplyView(dump, saved);
                }
                else
                {
                    ApplyView(tab, saved);
                }
            }
        }
        if (_tabs.TabCount == 0)
            NewTab();
        UpdateUi();
        if (Extensions.Errors.Count > 0)
            _messageLabel.Text = "읽지 못한 확장이 있습니다. 확장 메뉴에서 확인할 수 있습니다.";
    }

    /// <summary>Opens the files of the last session that still exist, each shown the way it was.</summary>
    private void RestoreSession(Session session)
    {
        TabPage? selected = null;
        for (int i = 0; i < session.Files.Count; i++)
        {
            SessionFile file = session.Files[i];
            // A file that is gone is left out without a message.
            if (!File.Exists(file.Path))
                continue;
            // Nor a file that another window shows: a file is open once.
            if (Application.OpenForms.OfType<MainForm>().Any(window => window != this && window.FindTab(file.Path) is not null))
                continue;
            if (OpenFile(file.Path, file.HexDump, remember: false) is not { } tab)
                continue;

            ApplyView(tab, file);
            if (i == session.Selected)
                selected = tab;
        }
        if (selected is not null)
            _tabs.SelectedTab = selected;
    }

    /// <summary>Shows the tab's text the way the session had it: Markdown formatting and the preview.</summary>
    private static void ApplyView(TabPage tab, SessionFile file)
    {
        if (file.FolderTitle)
            SetFolderTitle(tab, true);
        if (file.Highlight)
            MarksOf(tab).Highlight = true;
        if (tab is not DocPage page)
            return;

        if (file.Markdown && page.IsMarkdownFile)
            page.Editor.MarkdownMode = true;
        if (file.PreviewOn && page.HasPreview)
            (page.PreviewOn, page.PreviewOnly) = (true, file.PreviewOnly);
    }

    /// <summary>Keeps the files of the tabs, and how each is shown, for the next start.</summary>
    private void SaveSession()
    {
        List<SessionFile> files = SessionFiles(out int selected);
        new Session(files, selected, _wordWrap).Save();
    }

    /// <summary>The files of the tabs, with how each is shown, and which of them is that of the selected tab (-1: none).</summary>
    private List<SessionFile> SessionFiles(out int selected)
    {
        var files = new List<SessionFile>();
        selected = -1;
        foreach (TabPage tab in _tabs.TabPages)
        {
            if (PathOf(tab) is not { } path)
                continue;

            if (tab == _tabs.SelectedTab)
                selected = files.Count;
            DocPage? page = tab as DocPage;
            bool previewOn = page is { PreviewOn: true, HasPreview: true };
            files.Add(new SessionFile(path, tab is HexPage { ByRequest: true }, page?.Editor.MarkdownMode == true,
                previewOn, previewOn && page!.PreviewOnly, IsFolderTitled(tab), IsHighlighted(tab)));
        }
        return files;
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ApplyMinimumSize();

        // Text sizes are set per character in the editors, so they are applied again for the new DPI.
        foreach (DocPage page in Pages)
            page.Editor.Restyle();
    }

    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        if (e.Data?.GetData(DataFormats.FileDrop) is not string[] paths)
            return;

        // Opened after the drop has finished: a message box shown here would freeze the program
        // the files were dragged from until it is closed.
        BeginInvoke(() =>
        {
            Activate();
            foreach (string path in paths)
            {
                if (File.Exists(path))
                    OpenFile(path);
            }
        });
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // The main window ends the program: the tabs that were dragged out come back first, so that they
        // are asked about and remembered with the others.
        if (_mainWindow is null)
            DockAllFloats();

        // Before an update restarts the program, the unsaved changes have already been asked about.
        if (!_closingForUpdate && !_exiting && !ConfirmSaveAll())
            e.Cancel = true;

        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        // Stops an update check or download that is still running.
        _closed.Cancel();
        _versionTimer.Dispose();
        // The program goes on with its other windows: nothing of this one is looked after any more.
        _watchTimer.Dispose();
        _previewTimer.Dispose();
        _scrollTimer.Dispose();

        // Only the main window is remembered.
        if (_mainWindow is not null)
        {
            _mainWindow._floats.Remove(this);
            base.OnFormClosed(e);
            return;
        }

        // When the program is ended, all its windows have been remembered already.
        if (_exiting)
        {
            base.OnFormClosed(e);
            return;
        }

        Placement(out Rectangle bounds, out bool maximized);
        new WindowPlacement(bounds, maximized).Save();
        // A window that never had a file leaves the tabs of the window closed before it to be shown again.
        // Before an update the files of all the windows were kept, with how each is shown, for the program
        // that starts in place of this one: a window that closes then must not put its own in their place.
        if (!_closingForUpdate && (_hadFile || _tabs.TabPages.Cast<TabPage>().Any(tab => PathOf(tab) is not null)))
        {
            SaveSession();
            // The next start shows this window alone.
            Session.ClearOthers();
        }
        base.OnFormClosed(e);
    }

    /// <summary>
    /// Where the window is, for the next start. A maximized or minimized window is remembered with the
    /// bounds it goes back to; a full screen window as it was before.
    /// </summary>
    private void Placement(out Rectangle bounds, out bool maximized)
    {
        bounds = _fullScreen ? _boundsBefore : WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        maximized = (_fullScreen ? _stateBefore : WindowState) == FormWindowState.Maximized;
    }

    /// <summary>
    /// Ends the program: closes all its windows, after asking about what is unsaved in any of them. The
    /// windows with files are remembered, each with its tabs and its place, and come up again at the next start.
    /// </summary>
    private void ExitProgram()
    {
        // This window first: it is the first one of the next start.
        List<MainForm> roots = Application.OpenForms.OfType<MainForm>()
            .Where(window => window.IsRoot && !window.IsDisposed).OrderBy(window => window == this ? 0 : 1).ToList();
        foreach (MainForm root in roots)
        {
            root.DockAllFloats();
            if (!root.ConfirmSaveAll())
                return;
        }

        Placement(out Rectangle bounds, out bool maximized);
        new WindowPlacement(bounds, maximized).Save();
        SaveSession();
        Session.ClearOthers();
        int number = 1;
        foreach (MainForm root in roots.Skip(1))
        {
            List<SessionFile> files = root.SessionFiles(out int selected);
            if (files.Count == 0)
                continue;
            root.Placement(out Rectangle place, out bool large);
            new Session(files, selected, root._wordWrap, place, large).Save(number++);
        }

        foreach (MainForm root in roots)
            root._exiting = true;
        foreach (MainForm root in roots.Skip(1))
            root.Close();
        Close();
    }

    /// <summary>Asks about every tab with unsaved changes. Returns false if the user cancelled.</summary>
    private bool ConfirmSaveAll()
    {
        foreach (DocPage page in Pages.ToList())
        {
            if (!page.Dirty)
                continue;
            _tabs.SelectedTab = page;
            if (!ConfirmSave(page))
                return false;
        }
        return true;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // The keys of extension commands come first: an extension may take a key that the program uses.
        if (RunExtensionKey(keyData))
            return true;

        if (keyData == (Keys.Control | Keys.Shift | Keys.T))
        {
            if (_tabs.SelectedTab is { } tab)
                SetHighlight(tab, !IsHighlighted(tab));
            return true;
        }

        // The menu does not run a disabled item: these say in the status bar why there is nothing to do.
        if (keyData == _markdownItem.ShortcutKeys && !_markdownItem.Enabled)
        {
            ToggleMarkdown();
            return true;
        }
        if (keyData == _previewItem.ShortcutKeys && !_previewItem.Enabled)
        {
            TogglePreview();
            return true;
        }

        // Keys of a preview that stands alone, pressed while the focus is not inside it. With the editor
        // in view these keys belong to the editor.
        if (Current is { PreviewOnly: true } && IsPreviewKey(keyData))
        {
            RunPreviewKey(keyData);
            return true;
        }
        // Ctrl+Page Down and Ctrl+Page Up go to the next and the previous tab, as Ctrl+Tab and Ctrl+Shift+Tab do.
        if (keyData is (Keys.Control | Keys.Tab) or (Keys.Control | Keys.Shift | Keys.Tab)
            or (Keys.Control | Keys.PageDown) or (Keys.Control | Keys.PageUp))
        {
            int count = _tabs.TabCount;
            if (count > 1)
            {
                int step = keyData.HasFlag(Keys.Shift) || keyData == (Keys.Control | Keys.PageUp) ? count - 1 : 1;
                _tabs.SelectedIndex = (_tabs.SelectedIndex + step) % count;
            }
            return true;
        }

        // Repeats the search of the find window, also while that is closed.
        if (keyData is Keys.F3 or (Keys.Shift | Keys.F3) && FindTarget() is not null && _find is { HasText: true })
        {
            _find.Find(backward: keyData.HasFlag(Keys.Shift));
            return true;
        }

        // The menu shows Ctrl+F for the find window; Ctrl+H does the same.
        if (keyData == (Keys.Control | Keys.H))
        {
            ShowFind();
            return true;
        }

        // The menu shows Ctrl+W for closing a tab; Ctrl+F4 does the same.
        if (keyData == (Keys.Control | Keys.F4))
        {
            CloseTab(_tabs.SelectedTab);
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>Most files listed under "열기" of the tab menu, and under each period of it.</summary>
    private const int MaxSiblings = 100;

    private static bool IsFolderTitled(TabPage tab) => tab.Tag is TabMarks { FolderTitle: true };

    private static bool IsHighlighted(TabPage tab) => tab.Tag is TabMarks { Highlight: true };

    /// <summary>What the tab carries (in Tag) about how it is shown in the strip.</summary>
    private static TabMarks MarksOf(TabPage tab)
    {
        if (tab.Tag is not TabMarks marks)
            tab.Tag = marks = new TabMarks();
        return marks;
    }

    /// <summary>Makes the tab stand out in the strip by its color, or shows it as the others again.</summary>
    private void SetHighlight(TabPage tab, bool on)
    {
        MarksOf(tab).Highlight = on;
        _tabs.Invalidate();
    }

    /// <summary>
    /// The name of the folder that the file of the tab is in, if the tab is to be named by it. Null if
    /// it is named by its file, or has none.
    /// </summary>
    public static string? FolderTitleOf(TabPage tab)
    {
        if (!IsFolderTitled(tab) || PathOf(tab) is not { } path || Path.GetDirectoryName(path) is not { Length: > 0 } folder)
            return null;
        // A drive has no name of its own: it is shown as it is written, "C:\".
        return Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) is { Length: > 0 } name ? name : folder;
    }

    /// <summary>Names the tab by the folder of its file, or by the file again.</summary>
    /// <summary>Gives a tab that takes the place of another its name by the folder and its highlight.</summary>
    private static void CarryMarks(TabPage from, TabPage to)
    {
        if (IsHighlighted(from))
            MarksOf(to).Highlight = true;
        if (IsFolderTitled(from))
            SetFolderTitle(to, true);
    }

    private static void SetFolderTitle(TabPage tab, bool on)
    {
        MarksOf(tab).FolderTitle = on;
        if (tab is DocPage page)
            page.UpdateTitle();
        else if (PathOf(tab) is { } path)
            tab.Text = FolderTitleOf(tab) ?? Path.GetFileName(path);
    }

    private static string? PathOf(TabPage? tab) => tab switch
    {
        DocPage page => page.FilePath,
        HexPage hex => hex.FilePath,
        PdfPage pdf => pdf.FilePath,
        SqlitePage sqlite => sqlite.FilePath,
        PfxPage pfx => pfx.FilePath,
        _ => null,
    };

    /// <summary>
    /// Shows the folder of the tab's file: in TinyExplorer ("texp" with the folder) if the Start menu has it,
    /// otherwise in Windows Explorer with the file selected.
    /// </summary>
    private void OpenContainingFolder(TabPage? tab)
    {
        if (PathOf(tab) is { } path)
            OpenFolderOf(path);
    }

    /// <summary>Shows the folder that the file is in, as <see cref="OpenContainingFolder"/> does.</summary>
    private void OpenFolderOf(string path)
    {
        if (Path.GetDirectoryName(path) is { } folder)
            OpenFolder(folder, path);
    }

    /// <summary>
    /// Shows the folder in TinyExplorer if the Start menu has it. Otherwise Windows Explorer shows
    /// <paramref name="path"/>: a file selected in the folder, or the folder itself.
    /// </summary>
    private void OpenFolder(string folder, string path)
    {
        if (!HasTinyExplorer())
        {
            OpenInExplorer(path);
            return;
        }

        try
        {
            // texp may be a batch file, so it is run by the command processor, without a console window.
            var process = new System.Diagnostics.Process
            {
                StartInfo = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c texp \"{folder}\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = folder,
                },
                EnableRaisingEvents = true,
            };
            process.Exited += (_, _) =>
            {
                // 9009: the command processor did not find texp.
                bool missing = process.ExitCode == 9009;
                process.Dispose();
                if (missing && !IsDisposed)
                    BeginInvoke(() => OpenInExplorer(path));
            };
            process.Start();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            OpenInExplorer(path);
        }
    }

    /// <summary>Whether a Start menu folder, of the user or of all users, has a TinyExplorer shortcut.</summary>
    private static bool HasTinyExplorer()
    {
        foreach (Environment.SpecialFolder programs in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
        {
            try
            {
                string folder = Environment.GetFolderPath(programs);
                if (folder.Length > 0 && Directory.Exists(folder) &&
                    Directory.EnumerateFiles(folder, "TinyExplorer*.lnk", SearchOption.AllDirectories).Any())
                    return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A folder that cannot be read counts as not having it.
            }
        }
        return false;
    }

    private void OpenInExplorer(string path)
    {
        try
        {
            // A file that is gone cannot be selected: its folder is opened then.
            string arguments = File.Exists(path) ? $"/select,\"{path}\""
                : Directory.Exists(path) ? $"\"{path}\"" : $"\"{Path.GetDirectoryName(path)}\"";
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", arguments) { UseShellExecute = false })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            ShowError($"폴더를 열 수 없습니다.\n\n{ex.Message}");
        }
    }

    /// <summary>Puts the full path of the tab's file on the clipboard.</summary>
    private void CopyFullPath(TabPage? tab)
    {
        if (PathOf(tab) is not { } path)
            return;

        try
        {
            Clipboard.SetText(path);
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            ShowError("클립보드에 복사할 수 없습니다. 다른 프로그램이 클립보드를 사용 중입니다.");
        }
    }

    /// <summary>
    /// Lists the files in the folder of the current tab's file that have its extension: those changed today
    /// directly, the older ones under the period that they were changed in.
    /// </summary>
    private void FillSiblings(ToolStripMenuItem menu)
    {
        ClearItems(menu);
        menu.Text = "열기(&O)";

        TabPage? tab = _tabs.SelectedTab;
        if (PathOf(tab) is not { } current || Path.GetDirectoryName(current) is not { Length: > 0 } directory)
            return;

        var files = new List<(string Name, DateTime Changed)>();
        string extension = Path.GetExtension(current);
        try
        {
            // Compared here, because the pattern "*.txt" of Windows also finds ".txt2" and the like.
            // The file changed last comes first. Files changed at the same time are in the order of their names.
            files.AddRange(new DirectoryInfo(directory).EnumerateFiles()
                .Where(file => file.Extension.Equals(extension, StringComparison.OrdinalIgnoreCase))
                .Select(file => (file.Name, Changed: file.LastWriteTime))
                .OrderByDescending(file => file.Changed)
                .ThenBy(file => file.Name, StringComparer.CurrentCultureIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The folder is gone or may not be read: nothing to list.
        }

        // The menu and each period say how many files they have, the file of the tab among them.
        if (files.Count > 0)
            menu.Text = $"열기(&O) ({CountText(files.Count)})";

        DateTime today = DateTime.Today;
        var groups = files.ToLookup(file => PeriodOf(file.Changed.Date, today));
        AddSiblings(menu.DropDownItems, groups[0], tab!, current);
        for (int period = 1; period < PeriodNames.Length; period++)
        {
            if (!groups[period].Any())
                continue;

            var group = new ToolStripMenuItem($"{PeriodNames[period]} ({CountText(groups[period].Count())})");
            AddSiblings(group.DropDownItems, groups[period], tab!, current);
            menu.DropDownItems.Add(group);
        }
    }

    private static string CountText(int files) => files == 1 ? "1 file" : $"{files:N0} files";

    /// <summary>Removes the items of the menu, with those of its submenus.</summary>
    private static void ClearItems(ToolStripMenuItem menu)
    {
        while (menu.DropDownItems.Count > 0)
        {
            ToolStripItem item = menu.DropDownItems[0];
            if (item is ToolStripMenuItem sub)
                ClearItems(sub);
            item.Dispose();
        }
    }

    /// <summary>The periods of "열기" of the tab menu. The first one, today, has no submenu.</summary>
    private static readonly string[] PeriodNames = ["오늘", "이번 주", "지난 주", "이번 달", "지난 달", "그 이전"];

    /// <summary>
    /// The index in <see cref="PeriodNames"/> of the first period that has the date. So "이번 달" has the days
    /// of this month before last week, and "지난 달" those of last month before last week.
    /// </summary>
    private static int PeriodOf(DateTime date, DateTime today)
    {
        // A date in the future, of a clock that was wrong, counts as today.
        if (date >= today)
            return 0;

        DayOfWeek first = System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        DateTime week = today.AddDays(-(((int)today.DayOfWeek - (int)first + 7) % 7));
        if (date >= week)
            return 1;
        if (date >= week.AddDays(-7))
            return 2;

        var month = new DateTime(today.Year, today.Month, 1);
        if (date >= month)
            return 3;
        return date >= month.AddMonths(-1) ? 4 : 5;
    }

    /// <summary>Adds the items that open the files, in the folder of <paramref name="current"/>, in place of the tab.</summary>
    private void AddSiblings(ToolStripItemCollection items, IEnumerable<(string Name, DateTime Changed)> files, TabPage tab, string current)
    {
        string directory = Path.GetDirectoryName(current)!;
        string currentName = Path.GetFileName(current);
        int count = 0;
        foreach ((string name, _) in files)
        {
            if (++count > MaxSiblings)
                continue;

            string path = Path.Combine(directory, name);
            var item = new ToolStripMenuItem(name.Replace("&", "&&"), null, (_, _) => OpenSibling(tab, path, ModifierKeys))
            {
                ToolTipText = "Ctrl+클릭: 새 탭에서 열기, Shift+클릭: 새 창에서 열기",
                // The file of the tab itself is shown, marked.
                Checked = name.Equals(currentName, StringComparison.OrdinalIgnoreCase),
            };
            item.Enabled = !item.Checked;
            items.Add(item);
        }
        if (count > MaxSiblings)
            items.Add(new ToolStripMenuItem($"(외 {count - MaxSiblings:N0}개)") { Enabled = false });
    }

    /// <summary>
    /// Opens a file chosen in the list of the tab's folder: in place of the tab, or in a tab of its own
    /// if Ctrl is held, or in a window of its own if Shift is.
    /// </summary>
    private void OpenSibling(TabPage tab, string path, Keys modifiers)
    {
        if ((modifiers & Keys.Shift) != 0)
            OpenLinkedFile(path, heading: null);
        else if ((modifiers & Keys.Control) != 0)
            OpenFile(path);
        else
            OpenInTab(tab, path);
    }

    /// <summary>Asks for a file and opens it in place of the tab.</summary>
    private void OpenInTabWithDialog(TabPage tab)
    {
        if (tab.IsDisposed || !_tabs.TabPages.Contains(tab))
            return;

        string? folder = PathOf(tab) is { } current ? Path.GetDirectoryName(current) : null;
        if (PickFiles(multiselect: false, Directory.Exists(folder) ? folder : null) is [string path, ..])
            OpenInTab(tab, Path.GetFullPath(path));
    }

    /// <summary>Opens the file in place of the tab: the tab is replaced, at the same position.</summary>
    private void OpenInTab(TabPage tab, string path)
    {
        if (tab.IsDisposed || !_tabs.TabPages.Contains(tab))
            return;

        if (FindTab(path, except: tab) is { } open)
        {
            _tabs.SelectedTab = open;
            return;
        }
        if (tab is DocPage document && !ConfirmSave(document))
            return;

        TabPage replacement;
        try
        {
            replacement = CreateTab(path, hexDump: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            ShowError($"파일을 열 수 없습니다.\n\n{path}\n\n{ex.Message}");
            return;
        }
        RecentFiles.Add(path);

        // The new file is shown the way the tab was: with the preview beside it, or as the preview alone.
        if (tab is DocPage { PreviewOn: true, HasPreview: true } before && replacement is DocPage { HasPreview: true } after)
            (after.PreviewOn, after.PreviewOnly) = (true, before.PreviewOnly);

        CarryMarks(tab, replacement);
        _tabs.TabPages.Insert(_tabs.TabPages.IndexOf(tab), replacement);
        _tabs.SelectedTab = replacement;
        _tabs.TabPages.Remove(tab);
        tab.Dispose();
        UpdateUi();
    }

    private void OnTabsMouseUp(object? sender, MouseEventArgs e)
    {
        if (e.Button is not (MouseButtons.Middle or MouseButtons.Right))
            return;

        for (int i = 0; i < _tabs.TabCount; i++)
        {
            if (!_tabs.GetTabRect(i).Contains(e.Location))
                continue;

            if (e.Button == MouseButtons.Middle)
            {
                CloseTab(_tabs.TabPages[i]);
            }
            else
            {
                _tabs.SelectedIndex = i;
                _tabMenu.Show(_tabs, e.Location);
            }
            return;
        }
    }

    private DocPage AddPage()
    {
        DocPage page = CreatePage();
        _tabs.TabPages.Add(page);
        return page;
    }

    /// <summary>Makes an editor tab that is not in the tab strip yet.</summary>
    private DocPage CreatePage()
    {
        var page = new DocPage();
        page.Editor.SetWordWrap(_wordWrap);
        page.Editor.ZoomPercent = _zoom;
        // The tab may be in another window by then.
        page.Editor.ZoomWheel += direction => (page.FindForm() as MainForm)?.StepZoom(direction);
        page.Editor.Edited += (_, _) =>
        {
            if (!page.Dirty)
            {
                page.Dirty = true;
                page.UpdateTitle();
            }
            // The tab may have been moved to another window since: the one it is in now is told.
            (page.FindForm() as MainForm)?.PageEdited(page);
        };
        page.Editor.SelectionChanged += (_, _) => (page.FindForm() as MainForm)?.PageSelectionChanged(page);
        return page;
    }

    private DocPage NewTab()
    {
        DocPage page = AddPage();
        page.DisplayName = $"제목 없음 {++_untitledCount}";
        page.UpdateTitle();
        _tabs.SelectedTab = page;
        UpdateUi();
        return page;
    }

    /// <summary>Opens another uNote window, in this process, with an empty tab.</summary>
    private void NewWindow() => OpenRootWindow([NewWindowArgument]);

    /// <summary>
    /// Opens another window of its own in this process: with the files, with an empty tab for
    /// <see cref="NewWindowArgument"/>, or with the tabs of the window that was closed last if nothing is
    /// named. It comes up as large as this one, a little to the right of and below it, and in front.
    /// </summary>
    /// <param name="at">Where the window is to come up, if enough of that is on a screen.</param>
    /// <param name="session">The tabs for the window to show again, in place of those of the window closed last.</param>
    internal void OpenRootWindow(string[] files, Rectangle? at = null, Session? session = null)
    {
        var window = new MainForm(files) { _ownSession = session };

        Rectangle bounds;
        if (at is { } asked && Screen.AllScreens.Any(screen => Rectangle.Intersect(screen.WorkingArea, asked) is { Width: >= 100, Height: >= 50 }))
        {
            bounds = asked;
        }
        else
        {
            bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            int step = 32 * DeviceDpi / 96;
            bounds.Offset(step, step);
            // Not out of the screen: back to its corner.
            Rectangle area = Screen.FromRectangle(bounds).WorkingArea;
            if (bounds.Right > area.Right || bounds.Bottom > area.Bottom)
                bounds.Location = new Point(area.Left + step, area.Top + step);
        }
        window._startBounds = bounds;
        window.StartPosition = FormStartPosition.Manual;

        window.Show();
        if (session is { Maximized: true })
            window.WindowState = FormWindowState.Maximized;
        Remote.BringToFront(window.Handle);
    }

    private void OpenWithDialog()
    {
        foreach (string path in PickFiles(multiselect: true, folder: null) ?? [])
            OpenFile(path);
    }

    /// <summary>Shows the dialog for opening files. Returns the files chosen, or null if it was cancelled.</summary>
    private string[]? PickFiles(bool multiselect, string? folder)
    {
        using var dialog = new OpenFileDialog
        {
            Title = "열기",
            Multiselect = multiselect,
            InitialDirectory = folder ?? "",
            Filter = "모든 파일 (*.*)|*.*|텍스트 문서 (*.txt)|*.txt|Markdown (*.md)|*.md;*.markdown|XML (*.xml)|*.xml;*.xsd;*.xsl;*.xslt;*.xaml;*.config|JSON (*.json)|*.json;*.jsonc|HTML (*.html)|*.html;*.htm|PDF (*.pdf)|*.pdf|SQLite (*.sqlite)|*.sqlite;*.sqlite3;*.db;*.db3|PFX (*.pfx)|*.pfx;*.p12",
        };
        using (new SlashFixer())
        {
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return null;
        }
        return dialog.FileNames;
    }

    /// <summary>Lists the files opened lately that still exist under the menu item.</summary>
    private void FillRecent(ToolStripMenuItem recent)
    {
        while (recent.DropDownItems.Count > 0)
            recent.DropDownItems[0].Dispose();

        List<string> paths = RecentFiles.ForMenu();
        for (int i = 0; i < paths.Count; i++)
        {
            string path = paths[i];
            // The first nine get their number as the access key. "&" in a path is doubled to show as itself.
            string number = i < 9 ? $"&{i + 1}" : $"{i + 1}";
            recent.DropDownItems.Add(new ToolStripMenuItem($"{number}  {path.Replace("&", "&&")}", null, (_, _) => OpenFile(path)));
        }
        recent.Enabled = paths.Count > 0;
    }

    /// <summary>
    /// Opens the file in a tab and selects it; a file that is open already is only selected.
    /// Returns the tab, or null if the file could not be opened.
    /// </summary>
    private TabPage? OpenFile(string path, bool hexDump = false, bool remember = true)
    {
        TabPage tab;
        try
        {
            path = Path.GetFullPath(path);

            if (FindTab(path) is { } open)
            {
                _tabs.SelectedTab = open;
                if (remember)
                    RecentFiles.Add(path);
                return open;
            }

            tab = CreateTab(path, hexDump);
            if (remember)
                RecentFiles.Add(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            ShowError($"파일을 열 수 없습니다.\n\n{path}\n\n{ex.Message}");
            return null;
        }

        // The file takes the place of the current tab when that is an untitled tab with nothing in it.
        // Of several files opened at once only the first does: the current tab is its file after that.
        if (_tabs.SelectedTab is DocPage { FilePath: null } blank && blank.Editor.TextLength == 0)
        {
            _tabs.TabPages.Insert(_tabs.TabPages.IndexOf(blank), tab);
            _tabs.SelectedTab = tab;
            _tabs.TabPages.Remove(blank);
            blank.Dispose();
        }
        else
        {
            _tabs.TabPages.Add(tab);
            _tabs.SelectedTab = tab;
        }
        UpdateUi();
        return tab;
    }

    /// <summary>
    /// Makes the tab for a file, without adding it to the tab strip. A text file gets an editor,
    /// unless a hex dump is asked for. Other files get a hex dump, with the structure tree if it is a PE file.
    /// </summary>
    private TabPage CreateTab(string path, bool hexDump)
    {
        if (!hexDump && PdfPage.IsPdf(path))
            return new PdfPage(path);
        if (!hexDump && SqlitePage.IsDatabase(path))
            return new SqlitePage(path);
        if (!hexDump && PfxPage.IsPfx(path))
            return new PfxPage(path);

        LoadedText? loaded = hexDump ? null : TextFile.Load(path);
        if (loaded is null)
        {
            PeImage? peImage = !hexDump && PeImage.HasPeExtension(path) ? PeImage.Read(path) : null;
            var hex = new HexPage(path, peImage) { ByRequest = hexDump };
            hex.View.PageChanged += (_, _) => (hex.FindForm() as MainForm)?.HexPageChanged(hex);
            return hex;
        }

        DocPage page = CreatePage();
        page.FilePath = path;
        page.DisplayName = Path.GetFileName(path);
        page.Encoding = loaded.Encoding;
        page.NewLine = loaded.NewLine;
        page.Editor.LoadText(loaded.Text);
        page.FileStamp = DocPage.ReadStamp(path);
        page.UpdateTitle();
        return page;
    }

    /// <summary>
    /// Looks whether the file of the current tab was changed by another program. Without edits here it is
    /// read again at once; with edits the user is asked first.
    /// </summary>
    private void CheckFileChanged()
    {
        if (IsDisposed || Disposing || _askingReload || Current is not { FilePath: { } path } page)
            return;

        // A file that is gone or cannot be read is left alone: the text here is all there is.
        if (DocPage.ReadStamp(path) is not { } now || now == page.FileStamp)
        {
            page.PendingStamp = null;
            return;
        }
        if (now != page.PendingStamp)
        {
            page.PendingStamp = now;
            return;
        }

        if (page.Dirty)
        {
            // The question waits until this window is in front: not asked over another window of the program.
            if (ActiveForm != this)
                return;

            _askingReload = true;
            DialogResult answer;
            try
            {
                answer = MessageBox.Show(this,
                    $"다른 프로그램이 파일을 변경했습니다.\n\n{path}\n\n다시 불러오시겠습니까? 여기서 편집한 내용은 사라집니다.",
                    AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            }
            finally
            {
                _askingReload = false;
            }

            if (answer != DialogResult.Yes)
            {
                // Not asked again until the file changes once more.
                page.FileStamp = DocPage.ReadStamp(path) ?? now;
                page.PendingStamp = null;
                return;
            }
            if (IsDisposed || page.IsDisposed || page.FilePath != path)
                return;
        }

        Reload(page, path);
    }

    private void Reload(DocPage page, string path)
    {
        (DateTime, long)? stamp = DocPage.ReadStamp(path);
        LoadedText? loaded;
        try
        {
            loaded = TextFile.Load(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Probably still being written: tried again at the next check.
            return;
        }

        page.FileStamp = stamp;
        page.PendingStamp = null;
        if (loaded is null)
        {
            if (page == Current)
                _messageLabel.Text = "파일이 변경되었지만 텍스트가 아니어서 다시 불러오지 않았습니다.";
            return;
        }

        page.Encoding = loaded.Encoding;
        page.NewLine = loaded.NewLine;
        page.Editor.ReloadText(loaded.Text);
        page.Dirty = false;
        page.UpdateTitle();
        if (page == Current)
        {
            UpdateUi();
            _messageLabel.Text = "파일이 변경되어 다시 불러왔습니다.";
        }
    }

    /// <summary>Switches the current file between its usual view and a plain hex dump.</summary>
    private void ToggleHexDump()
    {
        TabPage? tab = _tabs.SelectedTab;
        string path;
        bool hexDump;
        switch (tab)
        {
            case DocPage { FilePath: null }:
                _messageLabel.Text = "저장한 파일만 HEX 덤프로 볼 수 있습니다.";
                return;

            case DocPage page:
                // The dump is read from the file, so changes have to be in it first.
                if (page.Dirty)
                {
                    DialogResult answer = MessageBox.Show(this,
                        $"HEX 덤프는 저장된 파일 내용을 보여 줍니다.\n{page.DisplayName}의 변경 내용을 저장하고 계속하시겠습니까?",
                        AppName, MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
                    if (answer != DialogResult.OK || !Save(page))
                        return;
                }
                path = page.FilePath!;
                hexDump = true;
                break;

            case PdfPage pdf:
                path = pdf.FilePath;
                hexDump = true;
                break;

            case SqlitePage sqlite:
                path = sqlite.FilePath;
                hexDump = true;
                break;

            case PfxPage pfx:
                path = pfx.FilePath;
                hexDump = true;
                break;

            case HexPage hex when hex.ByRequest || hex.IsPe:
                path = hex.FilePath;
                hexDump = !hex.ByRequest;
                break;

            case HexPage:
                _messageLabel.Text = "텍스트 파일이 아니어서 HEX 덤프로만 볼 수 있습니다.";
                return;

            default:
                return;
        }

        TabPage replacement;
        try
        {
            replacement = CreateTab(path, hexDump);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            ShowError($"파일을 열 수 없습니다.\n\n{path}\n\n{ex.Message}");
            return;
        }

        CarryMarks(tab, replacement);
        _tabs.TabPages.Insert(_tabs.TabPages.IndexOf(tab), replacement);
        _tabs.SelectedTab = replacement;
        _tabs.TabPages.Remove(tab);
        tab.Dispose();
        UpdateUi();
    }

    private bool Save(DocPage? page)
    {
        if (page is null)
            return false;
        if (page.FilePath is null)
            return SaveAs(page);
        return Write(page, page.FilePath);
    }

    private bool SaveAs(DocPage? page)
    {
        if (page is null)
            return false;

        using var dialog = new SaveFileDialog
        {
            Title = "다른 이름으로 저장",
            Filter = "텍스트 문서 (*.txt)|*.txt|Markdown (*.md)|*.md|XML (*.xml)|*.xml|모든 파일 (*.*)|*.*",
            FilterIndex = page.IsMarkdownFile ? 2 : page.IsXmlFile ? 4 : 1,
            DefaultExt = page.IsMarkdownFile ? "md" : page.IsXmlFile ? "xml" : "txt",
            FileName = page.FilePath is null ? "" : Path.GetFileName(page.FilePath),
            InitialDirectory = page.FilePath is null ? "" : Path.GetDirectoryName(page.FilePath) ?? "",
        };
        using (new SlashFixer())
        {
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return false;
        }

        string path = Path.GetFullPath(dialog.FileName);
        if (FindTab(path, except: page) is not null)
        {
            ShowError($"이 파일은 다른 탭에 열려 있습니다.\n\n{path}");
            return false;
        }

        return Write(page, path);
    }

    private bool Write(DocPage page, string path)
    {
        Encoding written;
        try
        {
            written = TextFile.Save(path, page.Editor.Text, page.Encoding, page.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            ShowError($"파일을 저장할 수 없습니다.\n\n{path}\n\n{ex.Message}");
            return false;
        }

        bool encodingChanged = !Equals(written, page.Encoding);
        page.Encoding = written;
        if (!string.Equals(page.FilePath, path, StringComparison.OrdinalIgnoreCase))
            RecentFiles.Add(path);
        page.FilePath = path;
        page.FileStamp = DocPage.ReadStamp(path);
        page.PendingStamp = null;
        page.DisplayName = Path.GetFileName(path);
        page.Dirty = false;
        page.UpdateTitle();
        if (!page.IsMarkdownFile)
            page.Editor.MarkdownMode = false;
        if (!page.HasPreview)
            page.PreviewOn = false;
        UpdateUi();
        _messageLabel.Text = encodingChanged
            ? "기존 인코딩으로 표현할 수 없는 문자가 있어 UTF-8로 저장했습니다."
            : "저장했습니다.";
        return true;
    }

    /// <summary>Asks about unsaved changes. Returns false if the user cancelled.</summary>
    private bool ConfirmSave(DocPage page)
    {
        if (!page.Dirty)
            return true;

        DialogResult answer = MessageBox.Show(this,
            $"{page.DisplayName}의 변경 내용을 저장하시겠습니까?", AppName,
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        return answer switch
        {
            DialogResult.Yes => Save(page),
            DialogResult.No => true,
            _ => false,
        };
    }

    /// <summary>
    /// Closes the tab and moves its file to the recycle bin, after asking. Unsaved changes are not asked
    /// about: they would go into the file that is being deleted.
    /// </summary>
    private void DeleteFileOf(TabPage? page)
    {
        if (page is null || PathOf(page) is not { } path)
            return;

        _tabs.SelectedTab = page;
        DialogResult answer = MessageBox.Show(this,
            $"탭을 닫고 파일을 휴지통으로 보내시겠습니까?\n\n{path}", AppName,
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes)
            return;

        // The tab goes first: a viewer may keep the file open, which would stop the delete.
        int index = _tabs.TabPages.IndexOf(page);
        _tabs.TabPages.Remove(page);
        page.Dispose();
        if (_tabs.TabCount > 0)
        {
            _tabs.SelectedIndex = Math.Min(index, _tabs.TabCount - 1);
            UpdateUi();
        }

        try
        {
            if (File.Exists(path))
            {
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            ShowError($"파일을 삭제할 수 없습니다.\n\n{path}\n\n{ex.Message}");
        }

        // As when the last tab is closed: the window closes with it, unless it is the main window and
        // tabs dragged out of it are still open.
        if (_tabs.TabCount == 0)
        {
            if (_floats.Count > 0)
                NewTab();
            else
                Close();
        }
    }

    private void CloseTab(TabPage? page)
    {
        if (page is null)
            return;
        _tabs.SelectedTab = page;
        if (page is DocPage document && !ConfirmSave(document))
            return;

        int index = _tabs.TabPages.IndexOf(page);
        _tabs.TabPages.Remove(page);
        page.Dispose();

        if (_tabs.TabCount == 0)
        {
            // The main window stays, with an empty tab, while tabs dragged out of it are still open.
            if (_floats.Count > 0)
            {
                NewTab();
                return;
            }

            // Closing the last tab closes the window. The main window ends the program with it.
            Close();
            return;
        }

        _tabs.SelectedIndex = Math.Min(index, _tabs.TabCount - 1);
        UpdateUi();
    }

    private void ToggleMarkdown()
    {
        if (Current is not { } page)
            return;

        if (!page.IsMarkdownFile)
        {
            _messageLabel.Text = "Markdown 서식은 .md 파일에서만 사용할 수 있습니다.";
            return;
        }

        page.Editor.MarkdownMode = !page.Editor.MarkdownMode;
        UpdateUi();
    }

    private FindForm? _find;

    private void ShowFind()
    {
        if (FindTarget() is null)
        {
            _messageLabel.Text = "찾기는 텍스트 편집 탭, 미리 보기와 HEX 덤프 탭에서만 사용할 수 있습니다.";
            return;
        }

        _find ??= new FindForm(FindTarget);
        _find.Open(this);
    }

    /// <summary>
    /// What the find window searches in the current tab: an editor, a hex dump, the preview, or nothing.
    /// </summary>
    private object? FindTarget() => _tabs.SelectedTab switch
    {
        // While the preview stands in place of the editor, it is the preview that is searched.
        DocPage { PreviewOn: true, PreviewOnly: true, HasPreview: true } => _preview,
        DocPage page => page.Editor,
        HexPage hex => hex,
        _ => null,
    };

    private void ShowAbout()
    {
        using var about = new AboutForm(OpenFolderOf);
        about.ShowDialog(this);
    }

    private async void CheckForUpdate()
    {
        if (!_updateItem.Enabled)
            return;

        _updateItem.Enabled = false;
        try
        {
            _messageLabel.Text = "최신 버전을 확인하는 중...";
            ReleaseInfo latest = await Updater.GetLatestAsync(_closed.Token);
            _messageLabel.Text = "";

            if (latest.Version <= Updater.CurrentVersion)
            {
                MessageBox.Show(this, $"최신 버전을 사용하고 있습니다.\n\n현재 버전: {Updater.CurrentVersion}", AppName,
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string question = Updater.IsPackaged
                ? "다운로드해서 설치하시겠습니까?"
                : "다운로드해서 설치하시겠습니까?\n설치가 끝나면 uNote를 다시 시작합니다.";
            if (MessageBox.Show(this,
                    $"새 버전이 있습니다.\n\n현재 버전: {Updater.CurrentVersion}\n새 버전: {latest.Version}\n\n{question}",
                    AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            var progress = new Progress<int>(percent => _messageLabel.Text = $"새 버전을 다운로드하는 중... {percent}%");
            _messageLabel.Text = "새 버전을 다운로드하는 중...";
            string file = await Updater.DownloadAsync(latest, progress, _closed.Token);
            _messageLabel.Text = "";

            if (Updater.IsPackaged)
            {
                // Windows installs a package itself, and closes the program when it needs to.
                Updater.OpenInstaller(file);
                return;
            }

            // The tabs that were dragged out are asked about and opened again with the others, and so
            // are those of the other windows: the program ends with all of them.
            List<MainForm> roots = Application.OpenForms.OfType<MainForm>().Where(window => window.IsRoot).ToList();
            foreach (MainForm root in roots)
            {
                root.DockAllFloats();
                if (!root.ConfirmSaveAll())
                {
                    _messageLabel.Text = "업데이트를 취소했습니다.";
                    return;
                }
            }

            // The new process opens the files that are open now, those of each window in a window of
            // their own. This window comes first, if it has files: the first window of the new process
            // comes up where the window that is closed last was.
            var groups = new List<(MainForm Window, List<SessionFile> Files, int Selected)>();
            foreach (MainForm root in roots.OrderBy(root => root == this ? 0 : 1))
            {
                List<SessionFile> files = root.SessionFiles(out int selected);
                if (files.Count > 0)
                    groups.Add((root, files, selected));
            }
            var arguments = new List<string>();
            for (int i = 0; i < groups.Count; i++)
            {
                if (i > 0)
                {
                    MainForm window = groups[i].Window;
                    Rectangle bounds = window.WindowState == FormWindowState.Normal ? window.Bounds : window.RestoreBounds;
                    arguments.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                        $"{Program.WindowArgument}={bounds.X},{bounds.Y},{bounds.Width},{bounds.Height}"));
                }
                arguments.AddRange(groups[i].Files.Select(one => one.Path));
            }

            Updater.ApplyZip(file, AppContext.BaseDirectory);
            // Saved before the new program starts, which reads from it how each file was shown: the
            // files of all the windows, as any of the new windows may look for its own there.
            new Session(groups.SelectMany(group => group.Files).ToList(), groups.Count > 0 ? groups[0].Selected : -1, _wordWrap).Save();
            Updater.Restart(AppContext.BaseDirectory, arguments);
            MainForm last = groups.Count > 0 ? groups[0].Window : this;
            foreach (MainForm root in roots)
                root._closingForUpdate = true;
            foreach (MainForm root in roots)
            {
                if (root != last)
                    root.Close();
            }
            last.Close();
        }
        catch (OperationCanceledException)
        {
            // The window was closed meanwhile.
        }
        catch (UpdateException ex)
        {
            if (!IsDisposed)
            {
                _messageLabel.Text = "";
                ShowError(ex.Message);
            }
        }
        finally
        {
            if (!IsDisposed)
                _updateItem.Enabled = true;
        }
    }

    /// <summary>
    /// Runs the menu command or tab shortcut that the keys stand for, a moment later (the caller is in the
    /// middle of handling the key). Returns false if the keys are not a shortcut of the program.
    /// </summary>
    private bool RunShortcut(Keys keys)
    {
        if (IsPreviewKey(keys))
        {
            BeginInvoke(() => RunPreviewKey(keys));
            return true;
        }
        if (keys is (Keys.Control | Keys.Tab) or (Keys.Control | Keys.Shift | Keys.Tab) or (Keys.Control | Keys.F4)
            or Keys.F3 or (Keys.Shift | Keys.F3)
            or (Keys.Control | Keys.PageDown) or (Keys.Control | Keys.PageUp))
        {
            BeginInvoke(() =>
            {
                var message = new Message();
                ProcessCmdKey(ref message, keys);
            });
            return true;
        }

        ToolStripMenuItem? Find(ToolStripItemCollection items)
        {
            foreach (ToolStripMenuItem item in items.OfType<ToolStripMenuItem>())
            {
                if (item.ShortcutKeys == keys)
                    return item;
                if (Find(item.DropDownItems) is { } inner)
                    return inner;
            }
            return null;
        }

        if (keys == Keys.None || Find(_menu.Items) is not { } command)
            return false;
        BeginInvoke(() =>
        {
            if (command.Enabled)
                command.PerformClick();
        });
        return true;
    }

    /// <summary>
    /// Whether the keys are for the preview as it is shown now: Ctrl with + or - or 0 for its size, and,
    /// while the preview stands alone, F for the full screen and Esc to leave it.
    /// </summary>
    private bool IsPreviewKey(Keys keys)
    {
        if (Current is not { PreviewOn: true, HasPreview: true } page)
            return false;

        return keys switch
        {
            Keys.Control | Keys.Oemplus or Keys.Control | Keys.Shift | Keys.Oemplus or Keys.Control | Keys.Add => true,
            Keys.Control | Keys.OemMinus or Keys.Control | Keys.Subtract => true,
            Keys.Control | Keys.D0 or Keys.Control | Keys.NumPad0 => true,
            Keys.F => page.PreviewOnly,
            Keys.Escape => _fullScreen,
            _ => false,
        };
    }

    private void RunPreviewKey(Keys keys)
    {
        if (!IsPreviewKey(keys))
            return;

        switch (keys)
        {
            case Keys.F:
                SetFullScreen(!_fullScreen);
                SyncPreview();
                BeginInvoke(_preview.FocusView);
                break;
            case Keys.Escape:
                SetFullScreen(false);
                SyncPreview();
                BeginInvoke(_preview.FocusView);
                break;
            case Keys.Control | Keys.OemMinus or Keys.Control | Keys.Subtract:
                StepZoom(-1);
                break;
            case Keys.Control | Keys.D0 or Keys.Control | Keys.NumPad0:
                StepZoom(0);
                break;
            default:
                StepZoom(1);
                break;
        }
    }

    /// <summary>
    /// Full screen: the window loses its frame and covers its screen, and only the preview is shown in it
    /// (<see cref="SyncPreview"/> moves the preview). Leaving puts the window back as it was.
    /// </summary>
    private void SetFullScreen(bool on)
    {
        if (_fullScreen == on)
            return;

        _fullScreen = on;
        if (on)
        {
            _stateBefore = WindowState;
            _boundsBefore = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            Rectangle screen = Screen.FromControl(this).Bounds;

            _menu.Visible = _status.Visible = _split.Visible = false;
            // A maximized window without a frame would leave the taskbar free: it is sized by hand instead.
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            Bounds = screen;
        }
        else
        {
            FormBorderStyle = FormBorderStyle.Sizable;
            Bounds = _boundsBefore;
            WindowState = _stateBefore;
            _menu.Visible = _status.Visible = _split.Visible = true;
        }
    }

    /// <summary>Goes to the next of: editor only, editor and preview side by side, preview only.</summary>
    private void TogglePreview()
    {
        if (Current is not { } page)
            return;

        if (!page.HasPreview)
        {
            _messageLabel.Text = "미리 보기는 .md, XML, JSON, HTML 파일에서만 사용할 수 있습니다.";
            return;
        }

        if (!page.PreviewOn)
            (page.PreviewOn, page.PreviewOnly) = (true, false);
        else if (!page.PreviewOnly)
            page.PreviewOnly = true;
        else
            (page.PreviewOn, page.PreviewOnly) = (false, false);

        UpdateUi();
        if (page is { PreviewOn: true, PreviewOnly: true })
            _preview.FocusView();
        else
            page.Editor.Focus();
    }

    /// <summary>Shows or hides the preview panel for the current tab and renders its text.</summary>
    private void SyncPreview()
    {
        _previewTimer.Stop();

        DocPage? page = Current;
        bool show = page is { PreviewOn: true, HasPreview: true };
        bool only = show && page!.PreviewOnly;
        _previewItem.Checked = show;

        // The full screen is for a preview that stands alone: it ends with that.
        if (!only)
            SetFullScreen(false);

        // Preview only: the panel is put into the tab, over the editor, or into the window itself while that
        // is the full screen. Otherwise it is in the right half.
        Control home = only ? (_fullScreen ? this : page!) : _split.Panel2;
        if (_preview.Parent != home)
        {
            if (_preview.Parent is DocPage lender)
                lender.Editor.Visible = true;
            home.Controls.Add(_preview);
            _preview.BringToFront();
        }
        if (page is not null)
            page.Editor.Visible = !only;

        bool side = show && !only;
        if (_split.Panel2Collapsed == side)
        {
            _split.Panel2Collapsed = !side;
            if (side && !_splitPlaced)
            {
                _splitPlaced = true;
                _split.SplitterDistance = _split.Width / 2;
            }
        }

        PlacePreviewButton();

        // After the text is rendered, the preview is scrolled to where the editor is.
        _syncedLine = double.NaN;
        _scrollTimer.Enabled = show;

        if (show)
            _ = _preview.ShowAsync(page!, page!.Editor.Text, Path.GetDirectoryName(page.FilePath),
                page.IsXmlFile ? PreviewKind.Xml : page.IsJsonFile ? PreviewKind.Json
                : page.IsHtmlFile ? PreviewKind.Html : PreviewKind.Markdown);
    }

    /// <summary>Scrolls the preview along when the editor has been scrolled.</summary>
    private void SyncPreviewScroll()
    {
        if (Current is not { PreviewOn: true, HasPreview: true } page)
            return;

        double line = page.Editor.TopLine;
        if (!double.IsNaN(_syncedLine) && Math.Abs(line - _syncedLine) < 0.01)
            return;

        if (_preview.ScrollToLine(line, page.Editor.TextLineCount))
            _syncedLine = line;
    }

    /// <summary>Shows the preview button at the right end of the tab strip, if the current file has a preview.</summary>
    private void PlacePreviewButton()
    {
        DocPage? page = Current;
        bool preview = page is { HasPreview: true };
        // Not while the preview stands in place of the editor: the text it would change is not in view.
        bool format = page is { HasFormat: true } and not { PreviewOn: true, PreviewOnly: true, HasPreview: true };
        _previewButton.Visible = preview;
        _formatButton.Visible = format;
        if (preview)
            _previewButton.Text = !page!.PreviewOn ? "preview" : page.PreviewOnly ? "preview 닫기" : "preview만 보기";

        // From the right end: the preview button, and left of it the format button.
        int right = _split.Panel1.ClientSize.Width;
        foreach (Button button in new[] { _previewButton, _formatButton })
        {
            if (!button.Visible)
                continue;
            Size size = TextRenderer.MeasureText(button.Text, button.Font);
            int width = size.Width + 16 * DeviceDpi / 96;
            int height = _tabs.TabCount > 0 ? _tabs.GetTabRect(0).Bottom : size.Height;
            button.Bounds = new Rectangle(right - width, 0, width, height);
            right -= width;
        }
    }

    /// <summary>Lays the XML or JSON text of the current tab out again, as one change that can be undone.</summary>
    private void FormatText()
    {
        if (Current is not { HasFormat: true } page)
            return;

        EditorBox editor = page.Editor;
        string text = editor.Text;
        string formatted;
        try
        {
            formatted = page.IsXmlFile ? TextFormatter.FormatXml(text) : TextFormatter.FormatJson(text);
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or System.Text.Json.JsonException or InvalidOperationException)
        {
            _messageLabel.Text = $"형식에 맞지 않아 포맷할 수 없습니다: {ex.Message}";
            editor.Focus();
            return;
        }

        if (formatted == text)
        {
            _messageLabel.Text = "이미 포맷된 상태입니다.";
        }
        else
        {
            editor.SelectAll();
            editor.SelectedText = formatted;
            editor.Select(0, 0);
            editor.ScrollToCaret();
            _messageLabel.Text = "포맷했습니다.";
        }
        editor.Focus();
    }

    /// <summary>Shows the menu above the line break label, with the kind of line break the document does not use.</summary>
    private void ShowNewLineMenu()
    {
        if (Current is not { } page)
            return;

        string other = page.NewLine == "\n" ? "\r\n" : "\n";
        _newLineMenu.Items.Clear();
        _newLineMenu.Items.Add(other == "\n" ? "LF" : "CRLF", null, (_, _) => SetNewLine(page, other));
        Rectangle bounds = _newLineLabel.Bounds;
        _newLineMenu.Show(_status, new Point(bounds.Left, bounds.Top), ToolStripDropDownDirection.AboveRight);
    }

    /// <summary>
    /// Shows the text of the editors and the preview of this window in the size of the percentage, and
    /// names it in the zoom box of the status bar.
    /// </summary>
    private void SetZoom(int percent)
    {
        _zoom = Math.Clamp(percent, EditorBox.MinZoom, EditorBox.MaxZoom);
        foreach (DocPage page in Pages)
            page.Editor.ZoomPercent = _zoom;
        _preview.SetZoom(_zoom);
        ShowZoom();
    }

    /// <summary>One step larger (1) or smaller (-1), to the next tenth of the percentage, or the normal size (0).</summary>
    private void StepZoom(int direction) =>
        SetZoom(direction == 0 ? 100 : direction > 0 ? (_zoom / 10 + 1) * 10 : (_zoom + 9) / 10 * 10 - 10);

    private void ShowZoom()
    {
        _settingZoomText = true;
        try
        {
            _zoomBox.Text = $"{_zoom}%";
        }
        finally
        {
            _settingZoomText = false;
        }
    }

    /// <summary>
    /// Takes the percentage that the zoom box names, typed or chosen from its list. What is not a number
    /// is put back to the size as it is.
    /// </summary>
    private void TakeZoomText(bool toEditor)
    {
        if (_settingZoomText)
            return;

        string text = _zoomBox.Text.Replace("%", "").Trim();
        if (double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out double percent) &&
            percent is > 0 and < 100_000)
            SetZoom((int)Math.Round(percent));
        else
            ShowZoom();
        // Not from within the event of the box, which would write its own text after this.
        BeginInvoke(ShowZoom);
        if (toEditor)
            FocusContentLater();
    }

    private void SizeZoomBox() => _zoomBox.Size = new Size(64 * DeviceDpi / 96, _zoomBox.Height);

    /// <summary>Shows the list of the encodings above the encoding label, the one of the document marked.</summary>
    private void ShowEncodingMenu()
    {
        if (Current is not { } page)
            return;

        _encodingMenu.Items.Clear();
        string now = TextFile.DisplayName(page.Encoding);
        foreach (Encoding encoding in TextFile.Choices)
        {
            string name = TextFile.DisplayName(encoding);
            _encodingMenu.Items.Add(new ToolStripMenuItem(name, null, (_, _) => SetEncoding(page, encoding)) { Checked = name == now });
        }
        Rectangle bounds = _encodingLabel.Bounds;
        _encodingMenu.Show(_status, new Point(bounds.Right, bounds.Top), ToolStripDropDownDirection.AboveLeft);
    }

    /// <summary>Changes the encoding the document is saved with. The text in the editor is the same either way.</summary>
    private void SetEncoding(DocPage page, Encoding encoding)
    {
        if (page.IsDisposed || TextFile.DisplayName(page.Encoding) == TextFile.DisplayName(encoding))
            return;

        // Saving would fall back to UTF-8 then, so the choice is not taken.
        if (!TextFile.CanWrite(page.Editor.Text, encoding))
        {
            if (page == Current)
                _messageLabel.Text = $"{TextFile.DisplayName(encoding)}로 나타낼 수 없는 글자가 있어 인코딩을 바꾸지 않았습니다.";
            return;
        }

        page.Encoding = encoding;
        page.Dirty = true;
        page.UpdateTitle();
        if (page == Current)
            UpdateUi();
    }

    /// <summary>Changes the line breaks the document is saved with. The text in the editor is the same either way.</summary>
    private void SetNewLine(DocPage page, string newLine)
    {
        if (page.IsDisposed || page.NewLine == newLine)
            return;

        page.NewLine = newLine;
        page.Dirty = true;
        page.UpdateTitle();
        if (page == Current)
            UpdateUi();
    }

    private void CheckThemeItem()
    {
        foreach ((ThemeMode mode, ToolStripMenuItem item) in _themeItems)
            item.Checked = mode == Theme.Mode;
    }

    /// <summary>
    /// Changes the choice of the theme, or what DeskInfo says the theme is, and brings every window of
    /// this process in line if the theme is another one after that.
    /// </summary>
    /// <param name="change">Makes the change. True if the theme itself changed.</param>
    private void ChangeTheme(Func<bool> change)
    {
        if (IsDisposed)
            return;

        List<MainForm> windows = Application.OpenForms.OfType<MainForm>().ToList();
        // Changing the colors of an editor counts as a change of its text: what was unsaved before is noted.
        var dirty = windows.SelectMany(window => window.Pages).ToDictionary(page => page, page => page.Dirty);

        if (!change())
        {
            foreach (MainForm window in windows)
                window.CheckThemeItem();
            return;
        }
        foreach (MainForm window in windows)
            window.ApplyTheme();

        foreach ((DocPage page, bool was) in dirty)
        {
            if (page.Dirty != was && !page.IsDisposed)
            {
                page.Dirty = was;
                page.UpdateTitle();
            }
        }
        foreach (MainForm window in windows)
            window.UpdateUi();
    }

    /// <summary>Shows the settings, and registers the program for text files or takes that back, as chosen there.</summary>
    private void ShowSettings()
    {
        using var dialog = new SettingsForm();
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        if (dialog.NoFullWidth != Options.NoFullWidth)
        {
            Options.SetNoFullWidth(dialog.NoFullWidth);
            // At once, where the keyboard is: the other editors follow when they get it.
            Current?.Editor.LeaveFullWidth();
        }
        if (dialog.Associate == FileAssociation.IsRegistered)
            return;

        if (dialog.Associate ? FileAssociation.Register() : FileAssociation.Unregister())
            _messageLabel.Text = dialog.Associate ? "연결 프로그램으로 등록했습니다." : "연결 프로그램 등록을 해제했습니다.";
        else
            ShowError("연결 프로그램 등록을 바꿀 수 없습니다. 레지스트리에 쓸 수 없습니다.");
    }

    /// <summary>Asks for the fonts of the editors, and applies them in every window of this process.</summary>
    private void ChooseFont()
    {
        using var dialog = new FontForm();
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        float oldSize = EditorFont.Size;
        EditorFont.Set(dialog.Western, dialog.Hangul, dialog.Points);

        List<MainForm> windows = Application.OpenForms.OfType<MainForm>().ToList();
        // A change of the font is not a change of the text: what was unsaved before is noted.
        var dirty = windows.SelectMany(window => window.Pages).ToDictionary(page => page, page => page.Dirty);
        foreach (DocPage page in dirty.Keys)
            page.Editor.ApplyEditorFont(oldSize);

        foreach ((DocPage page, bool was) in dirty)
        {
            if (page.Dirty != was && !page.IsDisposed)
            {
                page.Dirty = was;
                page.UpdateTitle();
            }
        }
        foreach (MainForm window in windows)
            window.UpdateUi();
    }

    /// <summary>Brings what does not follow the system colors by itself in line with the theme.</summary>
    private void ApplyTheme()
    {
        CheckThemeItem();
        // The title bar, the scroll bars and the looks of the controls are chosen when their windows are
        // made: they are made again.
        if (IsHandleCreated)
        {
            RecreateHandle();
            int dark = Theme.Dark ? 1 : 0;
            DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        }

        // The find window is made again, in the colors of the theme, the next time it is asked for.
        _find?.Dispose();
        _find = null;
        // The status bar is drawn by the visual style, which has no dark look.
        _status.RenderMode = Theme.Dark ? ToolStripRenderMode.ManagerRenderMode : ToolStripRenderMode.System;
        ColorNewVersionLabel();
        // The box of the zoom keeps the brush of the theme it was made in: it is given the colors of the
        // theme by their values, which are others than the ones it has.
        _zoomBox.BackColor = Color.FromArgb(SystemColors.Window.ToArgb());
        _zoomBox.ForeColor = Color.FromArgb(SystemColors.WindowText.ToArgb());
        foreach (DocPage page in Pages)
        {
            page.BackColor = page.Editor.BackColor;
            page.Editor.Restyle();
        }
        Invalidate(true);
        if (IsHandleCreated)
            SyncPreview();
    }

    private void ToggleWordWrap()
    {
        _wordWrap = !_wordWrap;
        _wordWrapItem.Checked = _wordWrap;
        foreach (DocPage page in Pages)
            page.Editor.SetWordWrap(_wordWrap);
    }

    private void UpdateUi()
    {
        if (_tabs.SelectedTab is { } shown && PathOf(shown) is not null)
            _hadFile = true;
        DocPage? page = Current;
        HexPage? hex = _tabs.SelectedTab as HexPage;
        PdfPage? pdf = _tabs.SelectedTab as PdfPage;
        SqlitePage? sqlite = _tabs.SelectedTab as SqlitePage;
        PfxPage? pfx = _tabs.SelectedTab as PfxPage;
        string? name = page?.DisplayName ?? hex?.DisplayName ?? pdf?.DisplayName ?? sqlite?.DisplayName ?? pfx?.DisplayName;
        Text = name is null ? AppTitle : $"{name} - {AppTitle}";
        _markdownItem.Checked = page?.Editor.MarkdownMode == true;
        _markdownItem.Enabled = page is { IsMarkdownFile: true };
        _previewItem.Enabled = page is { HasPreview: true };
        _hexItem.Checked = hex is { IsPe: false };
        _messageLabel.Text = "";
        _modeLabel.Text = pdf is not null ? "PDF" : pfx is not null ? "PFX" : sqlite is not null ? "SQLite" : hex is not null ? (hex.IsPe ? "PE" : "Hex") : page?.Editor.MarkdownMode == true ? "Markdown 서식" : "텍스트";
        _newLineLabel.Text = page is null ? "" : (page.NewLine == "\n" ? "LF" : "CRLF") + " ▾";
        _newLineLabel.ToolTipText = page is null ? "" : "줄 바꿈 형식 변경";
        _encodingLabel.ToolTipText = page is null ? "" : "저장할 인코딩 변경";
        _encodingLabel.Text = page is not null ? TextFile.DisplayName(page.Encoding) + " ▾"
            : hex is not null ? $"{hex.View.Length:N0} 바이트"
            : pdf is not null ? $"{pdf.Length:N0} 바이트"
            : sqlite is not null ? $"{sqlite.Length:N0} 바이트"
            : pfx is not null ? $"{pfx.Length:N0} 바이트" : "";
        UpdatePosition();
        SyncPreview();
    }

    /// <summary>Shows the name of the font in the status bar, or hides its place there if there is none.</summary>
    private void ShowFontName(string name)
    {
        _fontLabel.Text = name;
        _fontLabel.ToolTipText = name.Length > 0 ? "입력 위치의 글꼴" : "";
        _fontLabel.Visible = name.Length > 0;
    }

    private void UpdatePosition()
    {
        if (_tabs.SelectedTab is HexPage hex)
        {
            ShowFontName("");
            _positionLabel.Text = hex.FieldCount is { } fields
                ? $"{fields:N0}줄"
                : $"페이지 {hex.View.PageIndex + 1:N0} / {hex.View.PageCount:N0}";
            return;
        }

        if (Current is not { } page || !page.Editor.IsHandleCreated)
        {
            _positionLabel.Text = "";
            ShowFontName("");
            return;
        }

        EditorBox editor = page.Editor;
        // The font that text typed at the caret gets. A selection in more than one font has none to name.
        using (Font? font = editor.SelectionFont)
            ShowFontName(font?.Name ?? "여러 글꼴");
        int caret = editor.SelectionStart;
        int line = editor.GetLineFromCharIndex(caret);
        int column = caret - editor.GetFirstCharIndexFromLine(line);
        _positionLabel.Text = $"줄 {line + 1}, 열 {column + 1}";
    }

    private void ShowError(string message)
    {
        MessageBox.Show(this, message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
