using System.ComponentModel;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;

namespace uNote;

/// <summary>
/// A tab that shows a PFX (PKCS #12) file: its certificates in a tree on the left, ordered by who issued
/// whom, the fields of the picked certificate at the top right, and the picked field in full below that.
/// Private keys are only loaded into memory, never into a key store of Windows.
/// </summary>
[DesignerCategory("Code")]
internal sealed class PfxPage : TabPage
{
    /// <summary>A PFX file larger than this is not treated as one.</summary>
    private const int MaxFileSize = 16 * 1024 * 1024;

    /// <summary>One line of the field list. <see cref="Full"/> is shown in the box below the list.</summary>
    private sealed record Field(string Name, string Value, string Full);

    private readonly SplitContainer _outer = new() { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
    private readonly SplitContainer _inner = new() { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel2 };
    private readonly TreeView _tree = new() { Dock = DockStyle.Fill, HideSelection = false, BorderStyle = BorderStyle.None };
    private readonly ListView _fields = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        MultiSelect = false,
        HideSelection = false,
        BorderStyle = BorderStyle.None,
        HeaderStyle = ColumnHeaderStyle.Nonclickable,
    };
    private readonly TextBox _detail = new()
    {
        Dock = DockStyle.Fill,
        Multiline = true,
        ReadOnly = true,
        WordWrap = true,
        ScrollBars = ScrollBars.Vertical,
        BorderStyle = BorderStyle.None,
        BackColor = SystemColors.Window,
        Font = new Font("Consolas", 10f),
    };
    private readonly FlowLayoutPanel _lock = new()
    {
        Dock = DockStyle.Top,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        WrapContents = false,
        Padding = new Padding(4, 3, 4, 3),
    };
    private readonly TextBox _password = new() { UseSystemPasswordChar = true, Width = 200, Anchor = AnchorStyles.Left };
    private readonly Button _unlock = new() { Text = "열기", AutoSize = true, Padding = new Padding(8, 0, 8, 0), Anchor = AnchorStyles.Left };
    private readonly Label _lockMessage = new() { AutoSize = true, Anchor = AnchorStyles.Left };

    private readonly byte[] _data;
    private X509Certificate2Collection? _certificates;
    private bool _placed;

    public string FilePath { get; }
    public string DisplayName { get; }
    public long Length => _data.Length;

    /// <summary>The control that takes the focus when the tab is picked.</summary>
    public Control FocusTarget => _lock.Visible ? _password : _tree;

    public PfxPage(string path)
    {
        FilePath = path;
        DisplayName = Path.GetFileName(path);
        _data = File.ReadAllBytes(path);
        Text = DisplayName;
        ToolTipText = path;
        Padding = Padding.Empty;
        UseVisualStyleBackColor = true;

        _fields.Columns.Add("필드");
        _fields.Columns.Add("값");

        _lock.Controls.Add(new Label { Text = "암호:", AutoSize = true, Anchor = AnchorStyles.Left });
        _lock.Controls.Add(_password);
        _lock.Controls.Add(_unlock);
        _lock.Controls.Add(_lockMessage);

        // Docking is laid out from the last control added to the first.
        _inner.Panel1.Controls.Add(_fields);
        _inner.Panel2.Controls.Add(_detail);
        _outer.Panel1.Controls.Add(_tree);
        _outer.Panel2.Controls.Add(_inner);
        Controls.Add(_outer);
        Controls.Add(_lock);

        _unlock.Click += (_, _) => Unlock();
        _password.KeyDown += (_, e) =>
        {
            if (e.KeyData == Keys.Enter)
            {
                e.Handled = e.SuppressKeyPress = true;
                Unlock();
            }
        };
        _tree.AfterSelect += (_, e) => ShowFields(e.Node?.Tag as X509Certificate2);
        _fields.SelectedIndexChanged += (_, _) =>
            _detail.Text = _fields.SelectedItems.Count > 0 && _fields.SelectedItems[0].Tag is Field field ? field.Full : "";
        _fields.KeyDown += (_, e) =>
        {
            // Ctrl+C copies the value of the picked field.
            if (e.KeyData == (Keys.Control | Keys.C) && _fields.SelectedItems.Count > 0 &&
                _fields.SelectedItems[0].Tag is Field { Full.Length: > 0 } field)
            {
                e.Handled = true;
                Clipboard.SetText(field.Full);
            }
        };
        _fields.Resize += (_, _) => FitColumns();

        // Most files need a password. A file without one opens at once.
        if (!TryLoad(null, out _))
            _lockMessage.Text = "이 파일을 열려면 암호가 필요합니다.";
    }

    /// <summary>Whether the file has a PFX extension and holds PKCS #12 data.</summary>
    public static bool IsPfx(string path)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".pfx" or ".p12"))
            return false;

        var info = new FileInfo(path);
        if (info.Length is 0 or > MaxFileSize)
            return false;

        try
        {
            Pkcs12Info.Decode(File.ReadAllBytes(path), out _);
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);

        // The splitters are placed once, when the tab has its real size.
        if (!_placed && Width > 400 * DeviceDpi / 96 && Height > 300 * DeviceDpi / 96)
        {
            _placed = true;
            _outer.SplitterDistance = 260 * DeviceDpi / 96;
            _inner.SplitterDistance = Math.Max(_inner.Panel1MinSize, _inner.Height - 150 * DeviceDpi / 96);
            FitColumns();
        }
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        FitColumns();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Clear();
            _detail.Font.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>The name column gets a fixed width and the value column the rest.</summary>
    private void FitColumns()
    {
        if (_fields.Columns.Count < 2)
            return;
        int name = 170 * DeviceDpi / 96;
        _fields.Columns[0].Width = name;
        _fields.Columns[1].Width = Math.Max(100 * DeviceDpi / 96,
            _fields.ClientSize.Width - name - SystemInformation.GetVerticalScrollBarWidthForDpi(DeviceDpi));
    }

    private void Unlock()
    {
        if (TryLoad(_password.Text, out string? error))
        {
            _tree.Focus();
            return;
        }
        _lockMessage.Text = $"암호가 맞지 않거나 파일을 읽을 수 없습니다. ({error})";
        _password.SelectAll();
        _password.Focus();
    }

    private void Clear()
    {
        if (_certificates is null)
            return;
        foreach (X509Certificate2 certificate in _certificates)
            certificate.Dispose();
        _certificates = null;
    }

    private bool TryLoad(string? password, out string? error)
    {
        error = null;
        X509Certificate2Collection loaded;
        try
        {
            // EphemeralKeySet: the private keys stay in memory and are not written to a key store.
            loaded = X509CertificateLoader.LoadPkcs12Collection(_data, password, X509KeyStorageFlags.EphemeralKeySet);
        }
        catch (CryptographicException ex)
        {
            error = ex.Message.Trim();
            ShowLocked();
            return false;
        }

        Clear();
        _certificates = loaded;
        _password.Text = "";
        _lock.Visible = false;
        FillTree();
        return true;
    }

    /// <summary>Before the password is given: only what the file shows without it.</summary>
    private void ShowLocked()
    {
        _lock.Visible = true;
        _tree.Nodes.Clear();
        _tree.Nodes.Add(new TreeNode(DisplayName));
        ShowFields(null);
    }

    /// <summary>Puts each certificate under the certificate in the file that issued it.</summary>
    private void FillTree()
    {
        var certificates = _certificates!.ToList();
        var nodes = new Dictionary<X509Certificate2, TreeNode>();
        foreach (X509Certificate2 certificate in certificates)
            nodes[certificate] = new TreeNode(Title(certificate)) { Tag = certificate };

        var root = new TreeNode(DisplayName);
        var placed = new HashSet<X509Certificate2>();

        void Place(X509Certificate2 certificate, TreeNode parent)
        {
            if (!placed.Add(certificate))
                return;
            parent.Nodes.Add(nodes[certificate]);
            foreach (X509Certificate2 child in certificates)
            {
                if (child != certificate && IsIssuerOf(certificate, child))
                    Place(child, nodes[certificate]);
            }
        }

        // First the certificates whose issuer is not in the file (or is themselves), then anything left over.
        foreach (X509Certificate2 certificate in certificates)
        {
            if (!certificates.Any(other => other != certificate && IsIssuerOf(other, certificate)))
                Place(certificate, root);
        }
        foreach (X509Certificate2 certificate in certificates)
            Place(certificate, root);

        _tree.BeginUpdate();
        _tree.Nodes.Clear();
        _tree.Nodes.Add(root);
        root.ExpandAll();
        _tree.EndUpdate();

        // Start on the certificate that has the private key, which is what the file is for.
        X509Certificate2? main = certificates.FirstOrDefault(c => c.HasPrivateKey);
        _tree.SelectedNode = main is not null ? nodes[main] : root;
        if (main is null)
            ShowFields(null);
    }

    private static bool IsIssuerOf(X509Certificate2 issuer, X509Certificate2 subject) =>
        subject.IssuerName.RawData.AsSpan().SequenceEqual(issuer.SubjectName.RawData) &&
        !subject.SubjectName.RawData.AsSpan().SequenceEqual(subject.IssuerName.RawData);

    private static string Title(X509Certificate2 certificate)
    {
        string name = certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
        if (name.Length == 0)
            name = certificate.Subject.Length > 0 ? certificate.Subject : certificate.Thumbprint;
        return certificate.HasPrivateKey ? name + " (개인 키)" : name;
    }

    private void ShowFields(X509Certificate2? certificate)
    {
        List<Field> fields = certificate is null ? FileFields() : CertificateFields(certificate);

        _fields.BeginUpdate();
        _fields.Items.Clear();
        foreach (Field field in fields)
            _fields.Items.Add(new ListViewItem([field.Name, field.Value]) { Tag = field });
        _fields.EndUpdate();
        _detail.Text = "";
        if (_fields.Items.Count > 0)
            _fields.Items[0].Selected = true;
    }

    private static Field Line(string name, string value) => new(name, value, value);

    private List<Field> FileFields()
    {
        var fields = new List<Field>
        {
            Line("파일", FilePath),
            Line("크기", $"{_data.Length:N0} 바이트"),
        };

        try
        {
            Pkcs12Info info = Pkcs12Info.Decode(_data, out _);
            fields.Add(Line("형식", "PKCS #12 (PFX)"));
            fields.Add(Line("무결성 보호", info.IntegrityMode switch
            {
                Pkcs12IntegrityMode.Password => "암호 (MAC)",
                Pkcs12IntegrityMode.PublicKey => "공개 키 서명",
                Pkcs12IntegrityMode.None => "없음",
                _ => info.IntegrityMode.ToString(),
            }));
            fields.Add(Line("내용 묶음 수", info.AuthenticatedSafe.Count.ToString()));
        }
        catch (CryptographicException)
        {
            // Shown without these lines.
        }

        if (_certificates is null)
        {
            fields.Add(Line("상태", "잠김 - 암호를 입력하면 인증서를 볼 수 있습니다."));
        }
        else
        {
            fields.Add(Line("인증서 수", _certificates.Count.ToString()));
            fields.Add(Line("개인 키 수", _certificates.Count(c => c.HasPrivateKey).ToString()));
        }
        return fields;
    }

    private static List<Field> CertificateFields(X509Certificate2 certificate)
    {
        DateTime now = DateTime.Now;
        string validity = now < certificate.NotBefore ? "아직 유효하지 않음"
            : now > certificate.NotAfter ? "만료됨"
            : $"유효 (남은 기간 {(certificate.NotAfter - now).Days:N0}일)";

        var fields = new List<Field>
        {
            Line("주체", certificate.Subject),
            Line("발급자", certificate.Issuer),
            Line("자체 서명", certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData) ? "예" : "아니요"),
            Line("일련 번호", certificate.SerialNumber),
            Line("유효 기간 시작", certificate.NotBefore.ToString("yyyy-MM-dd HH:mm:ss")),
            Line("유효 기간 끝", certificate.NotAfter.ToString("yyyy-MM-dd HH:mm:ss")),
            Line("유효 상태", validity),
            Line("버전", $"V{certificate.Version}"),
            Line("서명 알고리즘", OidName(certificate.SignatureAlgorithm)),
            Line("공개 키", DescribeKey(certificate)),
            Line("개인 키", certificate.HasPrivateKey ? "포함" : "없음"),
        };
        if (OperatingSystem.IsWindows() && certificate.FriendlyName.Length > 0)
            fields.Add(Line("이름", certificate.FriendlyName));
        fields.Add(Line("지문 (SHA-1)", certificate.Thumbprint));
        fields.Add(Line("지문 (SHA-256)", certificate.GetCertHashString(HashAlgorithmName.SHA256)));

        foreach (X509Extension extension in certificate.Extensions)
        {
            string name = OidName(extension.Oid) + (extension.Critical ? " (중요)" : "");
            string full, line;
            try
            {
                full = extension.Format(multiLine: true).Trim();
                line = extension.Format(multiLine: false).Trim();
            }
            catch (CryptographicException)
            {
                full = line = "";
            }
            if (full.Length == 0)
                full = line = Convert.ToHexString(extension.RawData);
            fields.Add(new Field(name, line, full));
        }
        return fields;
    }

    private static string OidName(Oid? oid) =>
        oid is null ? "" : string.IsNullOrEmpty(oid.FriendlyName) ? oid.Value ?? "" : $"{oid.FriendlyName} ({oid.Value})";

    private static string DescribeKey(X509Certificate2 certificate)
    {
        try
        {
            using RSA? rsa = certificate.GetRSAPublicKey();
            if (rsa is not null)
                return $"RSA {rsa.KeySize}비트";
            using ECDsa? ecdsa = certificate.GetECDsaPublicKey();
            if (ecdsa is not null)
                return $"ECDSA {ecdsa.KeySize}비트";
            using DSA? dsa = certificate.GetDSAPublicKey();
            if (dsa is not null)
                return $"DSA {dsa.KeySize}비트";
        }
        catch (CryptographicException)
        {
            // Falls back to the algorithm name.
        }
        return OidName(certificate.PublicKey.Oid);
    }
}
