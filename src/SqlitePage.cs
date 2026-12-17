using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace uNote;

/// <summary>
/// A tab that shows a SQLite database: its tables in a tree on the left, a query box at the top right,
/// and the rows the query gave below that. The database is opened read-only.
/// </summary>
[DesignerCategory("Code")]
internal sealed class SqlitePage : TabPage
{
    /// <summary>Rows kept from one query. The rest is not read.</summary>
    private const int MaxRows = 10000;

    /// <summary>Rows asked for when a table is picked in the tree.</summary>
    private const int TableRows = 1000;

    private sealed record QueryResult(string[] Columns, List<object?[]> Rows, bool Truncated, int Affected);

    private readonly SplitContainer _outer = new() { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
    private readonly SplitContainer _inner = new() { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel1 };
    private readonly TreeView _tree = new() { Dock = DockStyle.Fill, HideSelection = false, BorderStyle = BorderStyle.None };
    private readonly TextBox _query = new()
    {
        Dock = DockStyle.Fill,
        Multiline = true,
        AcceptsReturn = true,
        AcceptsTab = true,
        WordWrap = false,
        ScrollBars = ScrollBars.Both,
        BorderStyle = BorderStyle.None,
        Font = new Font("Consolas", 10f),
    };
    private readonly Button _run = new() { Text = "실행 (F5)", AutoSize = true, Padding = new Padding(8, 1, 8, 1), Margin = new Padding(4, 3, 8, 3) };
    private readonly Label _status = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill,
        VirtualMode = true,
        ReadOnly = true,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        AllowUserToOrderColumns = true,
        RowHeadersVisible = false,
        BorderStyle = BorderStyle.None,
        BackgroundColor = SystemColors.Window,
        SelectionMode = DataGridViewSelectionMode.CellSelect,
        ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText,
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
    };

    private List<object?[]> _rows = [];
    private bool _running;
    private bool _placed;

    public string FilePath { get; }
    public string DisplayName { get; }
    public long Length { get; }
    public Control QueryBox => _query;

    public SqlitePage(string path)
    {
        FilePath = path;
        DisplayName = Path.GetFileName(path);
        Length = new FileInfo(path).Length;
        Text = DisplayName;
        ToolTipText = path;
        Padding = Padding.Empty;
        UseVisualStyleBackColor = true;

        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
        };
        bar.Controls.Add(_run);
        bar.Controls.Add(_status);

        // Docking is laid out from the last control added to the first.
        _inner.Panel1.Controls.Add(_query);
        _inner.Panel1.Controls.Add(bar);
        _inner.Panel2.Controls.Add(_grid);
        _outer.Panel1.Controls.Add(_tree);
        _outer.Panel2.Controls.Add(_inner);
        Controls.Add(_outer);

        _run.Click += (_, _) => Run();
        _query.KeyDown += (_, e) =>
        {
            if (e.KeyData is Keys.F5 or (Keys.Control | Keys.Enter))
            {
                e.Handled = e.SuppressKeyPress = true;
                Run();
            }
        };
        _tree.AfterSelect += (_, e) =>
        {
            if (e.Node?.Tag is string table)
            {
                _query.Text = $"SELECT * FROM {Quote(table)} LIMIT {TableRows};";
                Run();
            }
        };
        _grid.CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex < _rows.Count && e.ColumnIndex < _rows[e.RowIndex].Length)
                e.Value = Format(_rows[e.RowIndex][e.ColumnIndex]);
        };
        _grid.CellFormatting += (_, e) =>
        {
            // NULL and BLOB cells show a description, not data.
            if (e.CellStyle is not null && e.RowIndex >= 0 && e.RowIndex < _rows.Count &&
                e.ColumnIndex < _rows[e.RowIndex].Length && _rows[e.RowIndex][e.ColumnIndex] is null or byte[])
                e.CellStyle.ForeColor = SystemColors.GrayText;
        };
        _grid.FontChanged += (_, _) => FitRows();

        LoadSchema();
    }

    /// <summary>Whether the file has an extension used for SQLite and starts like a SQLite database.</summary>
    public static bool IsDatabase(string path)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".sqlite" or ".sqlite3" or ".db" or ".db3"))
            return false;

        var head = new byte[16];
        int count;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            count = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        return head.AsSpan(0, count).SequenceEqual("SQLite format 3\0"u8);
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);

        // The splitters are placed once, when the tab has its real size.
        if (!_placed && Width > 400 * DeviceDpi / 96 && Height > 300 * DeviceDpi / 96)
        {
            _placed = true;
            _outer.SplitterDistance = 230 * DeviceDpi / 96;
            _inner.SplitterDistance = 130 * DeviceDpi / 96;
        }
    }

    /// <summary>Row heights follow the font, which changes with the DPI.</summary>
    private void FitRows()
    {
        _grid.RowTemplate.Height = _grid.Font.Height + 8 * DeviceDpi / 96;
        int count = _grid.RowCount;
        _grid.RowCount = 0;
        _grid.RowCount = count;
    }

    private SqliteConnection Open()
    {
        // Not pooled: the file is let go as soon as a query has finished.
        var settings = new SqliteConnectionStringBuilder
        {
            DataSource = FilePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        };
        var connection = new SqliteConnection(settings.ToString());
        connection.Open();
        return connection;
    }

    private static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    private void LoadSchema()
    {
        var root = new TreeNode(DisplayName);
        _tree.Nodes.Add(root);
        try
        {
            using SqliteConnection connection = Open();
            var tables = new TreeNode("테이블");
            var views = new TreeNode("뷰");

            var items = new List<(string Type, string Name)>();
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = "SELECT type, name FROM sqlite_master WHERE type IN ('table', 'view') ORDER BY name";
                using SqliteDataReader reader = command.ExecuteReader();
                while (reader.Read())
                    items.Add((reader.GetString(0), reader.GetString(1)));
            }

            foreach ((string type, string name) in items)
            {
                var node = new TreeNode(name) { Tag = name };
                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.CommandText = $"PRAGMA table_info({Quote(name)})";
                    using SqliteDataReader reader = command.ExecuteReader();
                    while (reader.Read())
                    {
                        string column = reader.GetString(1);
                        string declared = reader.IsDBNull(2) ? "" : reader.GetString(2);
                        bool key = !reader.IsDBNull(5) && reader.GetInt64(5) > 0;
                        node.Nodes.Add(new TreeNode($"{column}  {declared}{(key ? "  (PK)" : "")}".TrimEnd()));
                    }
                }
                (type == "view" ? views : tables).Nodes.Add(node);
            }

            tables.Text = $"테이블 ({tables.Nodes.Count:N0})";
            views.Text = $"뷰 ({views.Nodes.Count:N0})";
            root.Nodes.Add(tables);
            if (views.Nodes.Count > 0)
                root.Nodes.Add(views);
            root.Expand();
            tables.Expand();
        }
        catch (SqliteException ex)
        {
            root.Nodes.Add(new TreeNode("(구조를 읽을 수 없습니다)"));
            root.Expand();
            ShowStatus(ex.Message, error: true);
        }
    }

    private async void Run()
    {
        string sql = _query.SelectionLength > 0 ? _query.SelectedText : _query.Text;
        if (_running || string.IsNullOrWhiteSpace(sql))
            return;

        _running = true;
        _run.Enabled = false;
        ShowStatus("실행 중...", error: false);
        var watch = Stopwatch.StartNew();
        try
        {
            QueryResult result = await Task.Run(() => Execute(sql));
            if (IsDisposed)
                return;

            ShowRows(result);
            string time = $"{watch.Elapsed.TotalMilliseconds:N0} ms";
            ShowStatus(result.Columns.Length == 0 ? $"실행했습니다. ({time})"
                : result.Truncated ? $"처음 {MaxRows:N0}행만 표시합니다. ({time})"
                : $"{result.Rows.Count:N0}행 ({time})", error: false);
        }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException or IOException)
        {
            if (!IsDisposed)
                ShowStatus(ex.Message, error: true);
        }
        finally
        {
            _running = false;
            if (!IsDisposed)
                _run.Enabled = true;
        }
    }

    /// <summary>Runs the statements and keeps the rows of the last one that gives rows.</summary>
    private QueryResult Execute(string sql)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        using SqliteDataReader reader = command.ExecuteReader();

        QueryResult? last = null;
        do
        {
            if (reader.FieldCount == 0)
                continue;

            var columns = new string[reader.FieldCount];
            for (int i = 0; i < columns.Length; i++)
                columns[i] = reader.GetName(i);

            var rows = new List<object?[]>();
            bool truncated = false;
            while (reader.Read())
            {
                if (rows.Count >= MaxRows)
                {
                    truncated = true;
                    break;
                }

                var row = new object?[columns.Length];
                for (int i = 0; i < row.Length; i++)
                    row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                rows.Add(row);
            }
            last = new QueryResult(columns, rows, truncated, 0);
        }
        while (reader.NextResult());

        return last ?? new QueryResult([], [], false, reader.RecordsAffected);
    }

    private void ShowRows(QueryResult result)
    {
        _grid.RowCount = 0;
        _grid.Columns.Clear();
        _rows = result.Rows;

        foreach (string name in result.Columns)
        {
            _grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                // An empty header would make the column hard to see.
                HeaderText = name.Length == 0 ? " " : name,
                SortMode = DataGridViewColumnSortMode.NotSortable,
            });
        }

        _grid.RowTemplate.Height = _grid.Font.Height + 8 * DeviceDpi / 96;
        if (result.Columns.Length > 0)
            _grid.RowCount = _rows.Count;

        // Sized by the rows in view, within limits: one long value must not push the others away.
        _grid.AutoResizeColumns(DataGridViewAutoSizeColumnsMode.DisplayedCells);
        int widest = 400 * DeviceDpi / 96;
        foreach (DataGridViewColumn column in _grid.Columns)
        {
            if (column.Width > widest)
                column.Width = widest;
        }
    }

    private static string Format(object? value) => value switch
    {
        null => "NULL",
        byte[] bytes => $"BLOB ({bytes.Length:N0} 바이트)",
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };

    private void ShowStatus(string text, bool error)
    {
        // Kept on one line in the bar.
        _status.Text = text.ReplaceLineEndings(" ");
        _status.ForeColor = error ? Theme.Pick(Color.Firebrick, Color.FromArgb(255, 130, 130)) : SystemColors.ControlText;
    }
}
