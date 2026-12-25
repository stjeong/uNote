namespace uNote;

/// <summary>
/// "확장 > 확장 관리": the extensions that are installed, with their version and where they are. One is
/// added from a DLL, which is copied under the folder of the extensions, or removed. The name of an
/// extension is a link that opens its folder.
/// </summary>
[System.ComponentModel.DesignerCategory("Code")]
internal sealed class ExtensionsForm : Form
{
    private const int NameColumn = 0, VersionColumn = 1, PathColumn = 2, UpdateColumn = 3;

    /// <summary>Shows a folder to the user: the folder, and the file in it to select where that is possible.</summary>
    private readonly Action<string, string> _openFolder;
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        MultiSelect = false,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        AllowUserToResizeColumns = false,
        RowHeadersVisible = false,
        BorderStyle = BorderStyle.None,
        BackgroundColor = SystemColors.Window,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
        ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
        AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells,
        CellBorderStyle = DataGridViewCellBorderStyle.None,
        EnableHeadersVisualStyles = false,
        ShowCellToolTips = true,
        StandardTab = true,
        Margin = new Padding(0),
        AccessibleName = "설치된 확장",
    };
    private readonly LinkLabel _note = new() { AutoSize = true, Margin = new Padding(0, 8, 0, 0), LinkBehavior = LinkBehavior.HoverUnderline };
    private readonly Button _remove = new() { Text = "삭제", AutoSize = true, MinimumSize = new Size(80, 0), Padding = new Padding(8, 2, 8, 2), Margin = new Padding(8, 0, 0, 0), Enabled = false };
    private readonly ToolTip _tips = new();
    private readonly Color _hover = Theme.Pick(Color.FromArgb(238, 242, 248), Color.FromArgb(43, 52, 68));
    private Font? _headerFont;
    private int _hoverRow = -1;

    public ExtensionsForm(Action<string, string> openFolder)
    {
        _openFolder = openFolder;

        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "확장 관리";
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ShowIcon = false;
        StartPosition = FormStartPosition.CenterParent;
        Padding = new Padding(12);
        ClientSize = new Size(744, 341);
        MinimumSize = new Size(480, 240);

        // The rows have text of several colors, a link among them: the selected one gets a pale
        // background, on which all of them can be read.
        DataGridViewCellStyle cells = _grid.DefaultCellStyle;
        cells.SelectionBackColor = Theme.Pick(Color.FromArgb(204, 232, 255), Color.FromArgb(52, 73, 86));
        cells.SelectionForeColor = cells.ForeColor;
        cells.Padding = new Padding(4, 3, 12, 3);
        DataGridViewCellStyle header = _grid.ColumnHeadersDefaultCellStyle;
        header.BackColor = header.SelectionBackColor = SystemColors.Window;
        header.ForeColor = header.SelectionForeColor = SystemColors.WindowText;
        header.Padding = new Padding(4, 3, 12, 3);
        header.Alignment = DataGridViewContentAlignment.MiddleLeft;
        ApplyHeaderFont();

        Color link = Theme.Pick(Color.FromArgb(0, 102, 204), Color.FromArgb(108, 182, 255));
        _grid.Columns.Add(new DataGridViewLinkColumn
        {
            HeaderText = "이름",
            AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells,
            MinimumWidth = 120,
            TrackVisitedState = false,
            LinkColor = link,
            ActiveLinkColor = link,
            LinkBehavior = LinkBehavior.HoverUnderline,
            SortMode = DataGridViewColumnSortMode.NotSortable,
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "버전",
            AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells,
            MinimumWidth = 70,
            SortMode = DataGridViewColumnSortMode.NotSortable,
        });
        var path = new DataGridViewTextBoxColumn
        {
            HeaderText = "경로",
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            SortMode = DataGridViewColumnSortMode.NotSortable,
        };
        path.DefaultCellStyle.ForeColor = path.DefaultCellStyle.SelectionForeColor = SystemColors.GrayText;
        _grid.Columns.Add(path);
        // Only the rows with something newer to install have a button here.
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "",
            AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells,
            SortMode = DataGridViewColumnSortMode.NotSortable,
        });

        _grid.CellContentClick += (_, e) =>
        {
            if (e.RowIndex < 0 || _grid.Rows[e.RowIndex].Tag is not ExtensionInfo extension)
                return;
            if (e.ColumnIndex == NameColumn)
                _openFolder(extension.Folder, extension.File);
            else if (e.ColumnIndex == UpdateColumn && _grid.Rows[e.RowIndex].Cells[UpdateColumn] is DataGridViewButtonCell { Tag: string source })
                BeginInvoke(() => UpdateExtension(extension, source));
        };
        _grid.CellPainting += PaintUpdateButton;
        _grid.SelectionChanged += (_, _) => _remove.Enabled = Selected is not null;
        _grid.CellMouseEnter += (_, e) => Hover(e.RowIndex);
        _grid.MouseLeave += (_, _) => Hover(-1);

        var add = new Button { Text = "추가…", AutoSize = true, MinimumSize = new Size(80, 0), Padding = new Padding(8, 2, 8, 2), Margin = new Padding(0) };
        _tips.SetToolTip(add, "확장 DLL을 골라 확장 폴더에 복사해 설치합니다.");
        var close = new Button { Text = "닫기", DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(80, 0), Padding = new Padding(8, 2, 8, 2), Margin = new Padding(0) };
        add.Click += (_, _) => Add();
        _remove.Click += (_, _) => RemoveSelected();
        _note.LinkColor = _note.ActiveLinkColor = link;
        _note.LinkClicked += (_, _) => OpenExtensionFolder();

        // The buttons that change the list on the left, the one that closes the window on the right.
        var buttons = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            Margin = new Padding(0, 12, 0, 0),
        };
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttons.Controls.Add(add, 0, 0);
        buttons.Controls.Add(_remove, 1, 0);
        buttons.Controls.Add(close, 3, 0);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(_grid, 0, 0);
        layout.Controls.Add(_note, 0, 1);
        layout.Controls.Add(buttons, 0, 2);
        // The note wraps at the width of the window.
        layout.ClientSizeChanged += (_, _) => _note.MaximumSize = new Size(layout.ClientSize.Width, 0);
        Controls.Add(layout);

        AcceptButton = close;
        CancelButton = close;
        Fill(null);
    }

    /// <summary>The header in the font of the rows, a little bolder. The font of the window changes with its DPI.</summary>
    private void ApplyHeaderFont()
    {
        Font? old = _headerFont;
        _headerFont = new Font(Font, FontStyle.Bold);
        _grid.ColumnHeadersDefaultCellStyle.Font = _headerFont;
        old?.Dispose();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        ApplyHeaderFont();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tips.Dispose();
            _headerFont?.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>
    /// Draws the button of a row in the dark theme, which the button of a cell does not follow by itself:
    /// the background of the row, and on it a flat button in the colors of the other buttons.
    /// </summary>
    private void PaintUpdateButton(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (!Theme.Dark || e.RowIndex < 0 || e.ColumnIndex != UpdateColumn || e.Graphics is not { } graphics ||
            _grid.Rows[e.RowIndex].Cells[UpdateColumn] is not DataGridViewButtonCell)
            return;

        e.PaintBackground(e.CellBounds, cellsPaintSelectionBackground: true);
        Padding padding = e.CellStyle?.Padding ?? Padding.Empty;
        var button = new Rectangle(e.CellBounds.X + padding.Left, e.CellBounds.Y + padding.Top,
            e.CellBounds.Width - padding.Horizontal - 1, e.CellBounds.Height - padding.Vertical - 1);
        using (var back = new SolidBrush(SystemColors.Control))
            graphics.FillRectangle(back, button);
        using (var border = new Pen(Color.FromArgb(120, 120, 120)))
            graphics.DrawRectangle(border, button);
        TextRenderer.DrawText(graphics, e.FormattedValue as string, e.CellStyle?.Font ?? Font, button, SystemColors.ControlText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        e.Handled = true;
    }

    private ExtensionInfo? Selected => _grid.SelectedRows.Count > 0 ? _grid.SelectedRows[0].Tag as ExtensionInfo : null;

    /// <summary>Tints the row under the mouse.</summary>
    private void Hover(int row)
    {
        if (row == _hoverRow)
            return;
        if (_hoverRow >= 0 && _hoverRow < _grid.Rows.Count)
            _grid.Rows[_hoverRow].DefaultCellStyle.BackColor = Color.Empty;
        _hoverRow = row >= 0 && row < _grid.Rows.Count ? row : -1;
        if (_hoverRow >= 0)
            _grid.Rows[_hoverRow].DefaultCellStyle.BackColor = _hover;
    }

    /// <summary>Lists the extensions as they were last loaded, and selects the one with the name.</summary>
    private void Fill(string? select)
    {
        _hoverRow = -1;
        _grid.Rows.Clear();
        foreach (ExtensionInfo extension in Extensions.Installed.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
        {
            int index = _grid.Rows.Add(extension.Name, extension.Error is null ? extension.Version : "로드 실패", extension.File, "");
            DataGridViewRow row = _grid.Rows[index];
            row.Tag = extension;
            string tip = extension.Error is { } error ? $"{extension.File}\n로드하지 못했습니다: {error}" : extension.File;
            row.Cells[VersionColumn].ToolTipText = row.Cells[PathColumn].ToolTipText = tip;
            row.Cells[NameColumn].ToolTipText = "설치된 폴더 열기";
            if (Extensions.UpdateOf(extension) is { } source)
            {
                row.Cells[UpdateColumn] = new DataGridViewButtonCell
                {
                    Value = "업데이트",
                    Tag = source,
                    ToolTipText = $"{source}\n버전 {Extensions.VersionOf(source)} · {File.GetLastWriteTime(source):yyyy-MM-dd HH:mm:ss}\n설치했던 곳에 새 버전이 있습니다. 누르면 다시 설치합니다.",
                    Style = { Padding = new Padding(4, 1, 4, 1) },
                };
            }
            row.Selected = extension.Name.Equals(select, StringComparison.OrdinalIgnoreCase);
        }
        if (select is null)
            _grid.ClearSelection();
        _remove.Enabled = Selected is not null;

        string before = Extensions.Installed.Count == 0
            ? "설치된 확장이 없습니다. \"추가…\"로 확장 DLL을 고르면 확장 폴더 아래에 복사해 설치합니다. 확장 폴더: " : "확장 폴더: ";
        _note.Text = before + Extensions.Folder;
        _note.LinkArea = new LinkArea(before.Length, Extensions.Folder.Length);
    }

    private void OpenExtensionFolder()
    {
        try
        {
            Directory.CreateDirectory(Extensions.Folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowError(ex.Message);
            return;
        }
        _openFolder(Extensions.Folder, Extensions.Folder);
    }

    private void Add()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "확장 DLL 선택",
            Filter = "확장 DLL (*.dll)|*.dll",
            CheckFileExists = true,
        };
        using (new SlashFixer())
        {
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;
        }

        string file = Path.GetFullPath(dialog.FileName);
        string name = Path.GetFileNameWithoutExtension(file);
        if (Extensions.Check(file) is { } problem)
        {
            ShowError($"{Path.GetFileName(file)}은(는) uNote 확장이 아닙니다.\n\n{problem}");
            return;
        }

        string target = Extensions.InstallFolder(file);
        if (string.Equals(Path.GetDirectoryName(file), target, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, $"{name}은(는) 이미 확장 폴더에 있는 파일입니다.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (Directory.Exists(target) && !Ask($"{name} 확장이 이미 설치되어 있습니다. 덮어쓸까요?\n\n{target}", yesByDefault: true))
            return;

        Install(file, "확장을 설치할 수 없습니다.");
        Fill(name);
    }

    private void UpdateExtension(ExtensionInfo extension, string source)
    {
        if (Extensions.Check(source) is { } problem)
        {
            ShowError($"{source}은(는) uNote 확장이 아닙니다.\n\n{problem}");
            return;
        }
        Install(source, "확장을 업데이트할 수 없습니다.");
        Fill(extension.Name);
    }

    /// <summary>Installs the file and reads the extensions again, also after a failure: some files may have been copied.</summary>
    private void Install(string file, string failure)
    {
        try
        {
            Extensions.Install(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowError($"{failure}\n\n{ex.Message}");
        }
        Extensions.Load();
    }

    private void RemoveSelected()
    {
        if (Selected is not { } extension)
            return;

        string removed = Extensions.RemovalOf(extension);
        string what = extension.HasOwnFolder ? "이 폴더와 그 안의 파일을 모두 지웁니다." : "이 파일을 지웁니다.";
        if (!Ask($"{extension.Name} 확장을 삭제할까요?\n\n{removed}\n\n{what}", yesByDefault: false))
            return;

        try
        {
            Extensions.Remove(extension);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowError($"확장을 삭제할 수 없습니다.\n\n{ex.Message}");
        }
        Extensions.Load();
        Fill(null);
    }

    private bool Ask(string question, bool yesByDefault) =>
        MessageBox.Show(this, question, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            yesByDefault ? MessageBoxDefaultButton.Button1 : MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private void ShowError(string message)
    {
        MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
