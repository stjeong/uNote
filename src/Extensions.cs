using System.Reflection;
using System.Runtime.Loader;
using uNote.Extensibility;

namespace uNote;

/// <summary>A command of an extension, with the keys that run it.</summary>
/// <param name="First">The key that runs the command, or the first of two keys. None: the command has no keys.</param>
/// <param name="Second">The second key, or None if one key runs the command.</param>
/// <param name="FileTypes">The extensions of the file names the command is for, without the dot. Null: every file.</param>
internal sealed record ExtensionCommand(string Extension, string Name, Keys First, Keys Second, Action<IEditor> Execute,
    IReadOnlyList<string>? FileTypes)
{
    /// <summary>Whether the command is for the file. A text without a file is only for commands for every file.</summary>
    public bool AppliesTo(string? path) =>
        FileTypes is null ||
        (path is not null && FileTypes.Contains(Path.GetExtension(path).TrimStart('.'), StringComparer.OrdinalIgnoreCase));

    /// <summary>The keys as shown in the menu, such as "Ctrl+M, 3". Empty for a command without keys.</summary>
    public string KeyText =>
        First == Keys.None ? "" : Second == Keys.None ? ExtensionKeys.Format(First) : $"{ExtensionKeys.Format(First)}, {ExtensionKeys.Format(Second)}";

    /// <summary>Whether the key, pressed after <see cref="First"/>, runs the command.</summary>
    public bool IsSecond(Keys keys)
    {
        // A second key without modifiers may be pressed with Ctrl still held down from the first.
        return Second != Keys.None &&
               (keys == Second || ((Second & Keys.Modifiers) == Keys.None && keys == (Second | Keys.Control)));
    }
}

/// <summary>An extension in the folder of extensions, whether it could be loaded or not.</summary>
/// <param name="File">The assembly of the extension.</param>
/// <param name="Error">Why it could not be loaded, or null if it was.</param>
internal sealed record ExtensionInfo(string Name, string Version, string File, string? Error)
{
    public string Folder => Path.GetDirectoryName(File)!;

    /// <summary>Whether the extension has a folder to itself, rather than lying among others as a single file.</summary>
    public bool HasOwnFolder => !Folder.Equals(Extensions.Folder, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Reads and writes keys in the form "Ctrl+M, 3".</summary>
internal static class ExtensionKeys
{
    /// <summary>The one or two keys of the text. Both are None for an empty text.</summary>
    /// <exception cref="ArgumentException">The text is not understood.</exception>
    public static (Keys First, Keys Second) Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return (Keys.None, Keys.None);

        string[] parts = text.Split(',');
        if (parts.Length > 2)
            throw new ArgumentException($"키는 두 개까지 쓸 수 있습니다: \"{text}\"");

        Keys first = ParseOne(parts[0], text);
        Keys code = first & Keys.KeyCode;
        // A plain key belongs to the text that is typed.
        if ((first & (Keys.Control | Keys.Alt)) == Keys.None && code is < Keys.F1 or > Keys.F24)
            throw new ArgumentException($"첫 번째 키에는 Ctrl이나 Alt가 있어야 합니다(기능 키는 제외): \"{text}\"");

        return (first, parts.Length == 2 ? ParseOne(parts[1], text) : Keys.None);
    }

    private static Keys ParseOne(string part, string whole)
    {
        Keys keys = Keys.None;
        Keys code = Keys.None;
        foreach (string token in part.Split('+', StringSplitOptions.TrimEntries))
        {
            Keys modifier = token.ToLowerInvariant() switch
            {
                "ctrl" or "control" => Keys.Control,
                "shift" => Keys.Shift,
                "alt" => Keys.Alt,
                _ => Keys.None,
            };
            if (modifier != Keys.None)
            {
                keys |= modifier;
                continue;
            }

            if (code != Keys.None || !TryParseCode(token, out code))
                throw new ArgumentException($"키를 알 수 없습니다: \"{whole}\"");
        }

        if (code == Keys.None)
            throw new ArgumentException($"키를 알 수 없습니다: \"{whole}\"");
        return keys | code;
    }

    private static bool TryParseCode(string token, out Keys code)
    {
        code = Keys.None;
        if (token.Length == 1 && char.IsAsciiDigit(token[0]))
        {
            code = Keys.D0 + (token[0] - '0');
            return true;
        }
        if (token.Length == 1 && char.IsAsciiLetter(token[0]))
        {
            code = Keys.A + (char.ToUpperInvariant(token[0]) - 'A');
            return true;
        }
        // Names of the Keys enumeration, such as F9, Insert or OemPeriod. A number is not a name.
        return token.Length > 1 && !char.IsAsciiDigit(token[0]) && token[0] != '-' &&
               Enum.TryParse(token, ignoreCase: true, out code) &&
               (code & Keys.Modifiers) == Keys.None && code != Keys.None &&
               code is not (Keys.ControlKey or Keys.ShiftKey or Keys.Menu);
    }

    public static string Format(Keys keys)
    {
        string text = "";
        if (keys.HasFlag(Keys.Control))
            text += "Ctrl+";
        if (keys.HasFlag(Keys.Alt))
            text += "Alt+";
        if (keys.HasFlag(Keys.Shift))
            text += "Shift+";
        Keys code = keys & Keys.KeyCode;
        return text + (code is >= Keys.D0 and <= Keys.D9 ? ((char)('0' + (code - Keys.D0))).ToString() : code.ToString());
    }
}

/// <summary>
/// The extensions of the user: assemblies in the "Extensions" folder next to the settings, with classes
/// that implement <see cref="IExtension"/>. An extension is either "Extensions\Name\Name.dll", with what
/// it needs next to it, or a single "Extensions\Name.dll".
/// </summary>
internal static class Extensions
{
    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "uNote", "Extensions");

    private static readonly List<ExtensionCommand> _commands = [];
    private static readonly List<string> _errors = [];
    private static readonly List<ExtensionInfo> _installed = [];

    /// <summary>Every extension found by the last <see cref="Load"/>.</summary>
    public static IReadOnlyList<ExtensionInfo> Installed => _installed;

    public static IReadOnlyList<ExtensionCommand> Commands => _commands;

    /// <summary>One text for every extension that could not be loaded.</summary>
    public static IReadOnlyList<string> Errors => _errors;

    /// <summary>The window that a command last ran in: where an extension shows messages and opens files.</summary>
    public static MainForm? Window { get; set; }

    /// <summary>
    /// Loads the extensions, in place of those loaded before. The assemblies are read into memory, so the
    /// files can be written again while the program runs; the code loaded before stays in memory unused.
    /// </summary>
    public static void Load()
    {
        _commands.Clear();
        _errors.Clear();
        _installed.Clear();

        List<string> files = [];
        try
        {
            if (!Directory.Exists(Folder))
                return;
            files.AddRange(Directory.GetFiles(Folder, "*.dll"));
            foreach (string folder in Directory.GetDirectories(Folder))
            {
                string file = Path.Combine(folder, Path.GetFileName(folder) + ".dll");
                if (File.Exists(file))
                    files.Add(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _errors.Add($"{Folder}: {ex.Message}");
        }

        files.Sort(StringComparer.OrdinalIgnoreCase);
        foreach (string file in files)
        {
            string name = Path.GetFileNameWithoutExtension(file);
            // The types of an extension come from the copy that uNote itself uses.
            if (name.Equals(typeof(IExtension).Assembly.GetName().Name, StringComparison.OrdinalIgnoreCase))
                continue;

            int count = _commands.Count;
            string? error = null;
            try
            {
                var context = new Context(Path.GetDirectoryName(file)!);
                Assembly assembly = context.LoadFile(file);
                foreach (Type type in assembly.GetExportedTypes().Where(IsExtension))
                {
                    var extension = (IExtension)Activator.CreateInstance(type)!;
                    extension.Initialize(new Host(name, ParseFileTypes(extension.FileExtensions)));
                }
            }
            // Whatever an extension throws must not keep the program from starting.
            catch (Exception ex)
            {
                if (ex is TargetInvocationException { InnerException: { } inner })
                    ex = inner;
                // An extension that failed half way is left out as a whole.
                _commands.RemoveRange(count, _commands.Count - count);
                _errors.Add($"{name}: {ex.Message}");
                error = ex.Message;
            }
            _installed.Add(new ExtensionInfo(name, VersionOf(file), file, error));
        }
    }

    /// <summary>The file types of "txt;md", also written as "*.txt" or ".txt". Null for every file: "*", or nothing.</summary>
    private static IReadOnlyList<string>? ParseFileTypes(string? text)
    {
        List<string> types = [];
        foreach (string part in (text ?? "").Split([';', ',', '|', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string type = part.StartsWith("*.", StringComparison.Ordinal) ? part[2..] : part.TrimStart('.');
            if (type is "*" or "")
                return null;
            types.Add(type);
        }
        return types.Count == 0 ? null : types;
    }

    private static bool IsExtension(Type type) =>
        type is { IsClass: true, IsAbstract: false } && typeof(IExtension).IsAssignableFrom(type) &&
        type.GetConstructor(Type.EmptyTypes) is not null;

    /// <summary>The version in the file, without what a build adds after "+". Empty if the file has none.</summary>
    public static string VersionOf(string file)
    {
        try
        {
            if (System.Diagnostics.FileVersionInfo.GetVersionInfo(file).ProductVersion is { Length: > 0 } product)
                return product.Split('+')[0];
            return AssemblyName.GetAssemblyName(file).Version?.ToString() ?? "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or ArgumentException)
        {
            return "";
        }
    }

    /// <summary>In the folder of an installed extension: the full path of the file it was installed from.</summary>
    private const string SourceFile = ".source";

    /// <summary>
    /// The file that the extension was installed from, if that is newer now than what is installed: a
    /// higher version, or the same version written later. Null if there is nothing newer to install.
    /// </summary>
    public static string? UpdateOf(ExtensionInfo extension)
    {
        try
        {
            string note = Path.Combine(extension.Folder, SourceFile);
            if (!extension.HasOwnFolder || !File.Exists(note))
                return null;
            string source = File.ReadAllText(note).Trim();
            if (source.Length == 0 || !File.Exists(source) || !File.Exists(extension.File))
                return null;

            (Version theirs, Version ours) = (Number(source), Number(extension.File));
            if (theirs > ours)
                return source;
            return theirs == ours && File.GetLastWriteTimeUtc(source) > File.GetLastWriteTimeUtc(extension.File) ? source : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }

        // Without what follows the numbers, as "-beta" of "1.2.0-beta".
        static Version Number(string file) =>
            Version.TryParse(new string(VersionOf(file).TakeWhile(letter => char.IsAsciiDigit(letter) || letter == '.').ToArray()), out Version? version)
                ? version : new Version(0, 0);
    }

    /// <summary>
    /// Says why the file cannot be installed as an extension: it is not a .NET assembly that can be loaded,
    /// or it has no public class that implements <see cref="IExtension"/>. Null if it can. The code of the
    /// file is not run.
    /// </summary>
    public static string? Check(string file)
    {
        var context = new Context(Path.GetDirectoryName(file)!, collectible: true);
        try
        {
            return context.LoadFile(file).GetExportedTypes().Any(IsExtension)
                ? null
                : "IExtension을 구현하고 매개 변수 없는 생성자가 있는 공개 클래스가 없습니다.";
        }
        // Whatever loading a file of unknown kind throws.
        catch (Exception ex)
        {
            return ex is BadImageFormatException ? ".NET 어셈블리가 아닙니다." : ex.Message;
        }
        finally
        {
            context.Unload();
        }
    }

    /// <summary>Where <see cref="Install"/> puts the extension of the file.</summary>
    public static string InstallFolder(string file) => Path.Combine(Folder, Path.GetFileNameWithoutExtension(file));

    /// <summary>
    /// Copies the assembly into a folder of its own under <see cref="Folder"/>, with its symbols and with
    /// the assemblies next to it that it refers to. Files that are there already are overwritten.
    /// </summary>
    /// <exception cref="IOException">Also if the file is in that folder already.</exception>
    public static void Install(string file)
    {
        file = Path.GetFullPath(file);
        string source = Path.GetDirectoryName(file)!;
        string target = InstallFolder(file);
        if (source.Equals(target, StringComparison.OrdinalIgnoreCase))
            throw new IOException("이미 확장 폴더에 있는 파일입니다.");

        Directory.CreateDirectory(target);
        foreach (string assembly in WithReferences(file))
        {
            File.Copy(assembly, Path.Combine(target, Path.GetFileName(assembly)), overwrite: true);
            string symbols = Path.ChangeExtension(assembly, ".pdb");
            if (File.Exists(symbols))
                File.Copy(symbols, Path.Combine(target, Path.GetFileName(symbols)), overwrite: true);
        }
        // Where it came from, to look there for a newer one later.
        File.WriteAllText(Path.Combine(target, SourceFile), file);
    }

    /// <summary>The assembly, and the assemblies in its folder that it refers to, directly or through those.</summary>
    private static List<string> WithReferences(string file)
    {
        string folder = Path.GetDirectoryName(file)!;
        string own = typeof(IExtension).Assembly.GetName().Name!;
        List<string> files = [file];
        for (int i = 0; i < files.Count; i++)
        {
            try
            {
                using var stream = File.OpenRead(files[i]);
                using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
                if (!pe.HasMetadata)
                    continue;
                var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
                foreach (var handle in reader.AssemblyReferences)
                {
                    string name = reader.GetString(reader.GetAssemblyReference(handle).Name);
                    string path = Path.Combine(folder, name + ".dll");
                    if (!name.Equals(own, StringComparison.OrdinalIgnoreCase) && File.Exists(path) &&
                        !files.Contains(path, StringComparer.OrdinalIgnoreCase))
                        files.Add(path);
                }
            }
            catch (BadImageFormatException)
            {
                // A file that is not an assembly after all refers to nothing.
            }
        }
        return files;
    }

    /// <summary>What <see cref="Remove"/> deletes: the folder of the extension, or its file if it has no folder of its own.</summary>
    public static string RemovalOf(ExtensionInfo extension) => extension.HasOwnFolder ? extension.Folder : extension.File;

    /// <summary>Deletes the files of the extension: its folder, or the single file if it has no folder of its own.</summary>
    public static void Remove(ExtensionInfo extension)
    {
        if (extension.HasOwnFolder)
        {
            Directory.Delete(extension.Folder, recursive: true);
            return;
        }
        File.Delete(extension.File);
        File.Delete(Path.ChangeExtension(extension.File, ".pdb"));
    }

    /// <summary>Loads an extension and the assemblies next to it, apart from those of other extensions.</summary>
    private sealed class Context(string folder, bool collectible = false) : AssemblyLoadContext(null, collectible)
    {
        public Assembly LoadFile(string path)
        {
            using var assembly = new MemoryStream(File.ReadAllBytes(path));
            // With the symbols a debugger shows the source of the extension.
            string symbols = Path.ChangeExtension(path, ".pdb");
            if (!File.Exists(symbols))
                return LoadFromStream(assembly);
            using var symbolStream = new MemoryStream(File.ReadAllBytes(symbols));
            return LoadFromStream(assembly, symbolStream);
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            // Null: the assembly of the program or of .NET is used.
            if (assemblyName.Name is not { } name ||
                name.Equals(typeof(IExtension).Assembly.GetName().Name, StringComparison.OrdinalIgnoreCase))
                return null;

            string path = Path.Combine(folder, name + ".dll");
            return File.Exists(path) ? LoadFile(path) : null;
        }
    }

    private sealed class Host(string extension, IReadOnlyList<string>? fileTypes) : IExtensionHost
    {
        public void AddCommand(string name, string keys, Action<IEditor> execute)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentNullException.ThrowIfNull(execute);
            (Keys first, Keys second) = ExtensionKeys.Parse(keys ?? "");
            _commands.Add(new ExtensionCommand(extension, name, first, second, execute, fileTypes));
        }

        public void ShowMessage(string text)
        {
            if (Window is { IsDisposed: false } window)
                window.ShowStatus(text ?? "");
        }

        public void OpenFile(string path)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            if (Window is { IsDisposed: false } window)
                window.OpenFromExtension(path);
        }
    }
}

/// <summary>The editor of a tab, as an extension sees it.</summary>
/// <param name="save">Saves the page as the menu does, and tells whether it was saved.</param>
internal sealed class ExtensionEditor(DocPage page, Func<bool> save) : IEditor
{
    private readonly EditorBox _editor = page.Editor;

    public string? FilePath => page.FilePath;

    public string Text
    {
        get => _editor.Text;
        set
        {
            if (Normalize(value) is not { } text || text == _editor.Text)
                return;
            _editor.SelectAll();
            _editor.SelectedText = text;
            _editor.Select(0, 0);
            _editor.ScrollToCaret();
        }
    }

    public string SelectedText
    {
        get => _editor.SelectedText;
        set
        {
            if (Normalize(value) is { } text && (text.Length > 0 || _editor.SelectionLength > 0))
                _editor.SelectedText = text;
        }
    }

    public int SelectionStart => _editor.SelectionStart;

    public int SelectionLength => _editor.SelectionLength;

    public void Select(int start, int length)
    {
        int end = _editor.TextLength;
        start = Math.Clamp(start, 0, end);
        _editor.Select(start, Math.Clamp(length, 0, end - start));
        _editor.ScrollToCaret();
    }

    public bool Save() => save();

    /// <summary>The text with the line breaks of the editor. Null if the editor cannot be changed.</summary>
    private string? Normalize(string? text) =>
        _editor.ReadOnly ? null : (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
}
