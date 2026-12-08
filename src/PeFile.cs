using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace uNote;

/// <summary>What a part of a PE file holds, which decides how it can be interpreted.</summary>
internal enum PeNodeKind
{
    Raw,
    Signature,
    FileHeader,
    OptionalHeader,
    SectionHeader,
    /// <summary>A data directory; <see cref="PeNode.Index"/> is its index in the optional header.</summary>
    Directory,
    Certificate,
}

/// <summary>A named part of a PE file: a header, a section, or a table inside a section.</summary>
internal sealed record PeNode(string Name, long Offset, long Length, PeNodeKind Kind = PeNodeKind.Raw, int Index = -1)
{
    public List<PeNode> Children { get; } = [];
}

/// <summary>One line of an interpreted view. Lines that explain the line above (a flag) have no offset.</summary>
internal readonly record struct PeField(long? Offset, string Data, string Description, string Value);

/// <summary>The layout of a PE file (exe, dll, sys), read from its headers.</summary>
internal sealed class PeImage
{
    private const int DosHeaderSize = 64;
    private const int FileHeaderSize = 20;
    private const int SectionHeaderSize = 40;
    private const int MaxSections = 96;
    private const int MaxRows = 30000;
    private const int MaxRead = 8 * 1024 * 1024;
    private const ushort MachineAmd64 = 0x8664;

    private readonly record struct Section(uint VirtualAddress, uint RawOffset, uint RawSize);

    private readonly string _path;
    private readonly List<Section> _sections = [];
    private bool _is64;
    private ushort _machine;
    private long _headersEnd;

    private PeImage(string path, PeNode root)
    {
        _path = path;
        Root = root;
    }

    /// <summary>The structure as a tree. The root is the whole file.</summary>
    public PeNode Root { get; }

    public static bool HasPeExtension(string path)
    {
        string extension = Path.GetExtension(path);
        return extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".sys", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Returns null if the file is not a valid PE file. Only the headers are read.</summary>
    public static PeImage? Read(string path)
    {
        using FileStream stream = Open(path);
        long fileLength = stream.Length;

        byte[]? dos = ReadBytes(stream, 0, DosHeaderSize);
        if (dos is null || dos[0] != 'M' || dos[1] != 'Z')
            return null;

        long ntOffset = BinaryPrimitives.ReadUInt32LittleEndian(dos.AsSpan(0x3C));
        byte[]? nt = ReadBytes(stream, ntOffset, 4 + FileHeaderSize);
        if (ntOffset < DosHeaderSize || nt is null || nt[0] != 'P' || nt[1] != 'E' || nt[2] != 0 || nt[3] != 0)
            return null;

        int sectionCount = BinaryPrimitives.ReadUInt16LittleEndian(nt.AsSpan(4 + 2));
        int optionalSize = BinaryPrimitives.ReadUInt16LittleEndian(nt.AsSpan(4 + 16));
        long optionalOffset = ntOffset + 4 + FileHeaderSize;
        long sectionTableOffset = optionalOffset + optionalSize;
        byte[]? optional = ReadBytes(stream, optionalOffset, optionalSize);
        byte[]? sectionTable = ReadBytes(stream, sectionTableOffset, sectionCount * SectionHeaderSize);
        if (sectionCount > MaxSections || optional is null || sectionTable is null)
            return null;

        var root = new PeNode(Path.GetFileName(path), 0, fileLength);
        var image = new PeImage(path, root)
        {
            _machine = BinaryPrimitives.ReadUInt16LittleEndian(nt.AsSpan(4)),
            _is64 = optional.Length >= 2 && BinaryPrimitives.ReadUInt16LittleEndian(optional) == 0x20B,
            _headersEnd = sectionTableOffset + sectionCount * SectionHeaderSize,
        };

        root.Children.Add(new PeNode("IMAGE_DOS_HEADER", 0, DosHeaderSize));
        if (ntOffset > DosHeaderSize)
            root.Children.Add(new PeNode("MS-DOS Stub Program", DosHeaderSize, ntOffset - DosHeaderSize));

        var ntNode = new PeNode("IMAGE_NT_HEADERS", ntOffset, 4 + FileHeaderSize + optionalSize);
        ntNode.Children.Add(new PeNode("Signature", ntOffset, 4, PeNodeKind.Signature));
        ntNode.Children.Add(new PeNode("IMAGE_FILE_HEADER", ntOffset + 4, FileHeaderSize, PeNodeKind.FileHeader));
        if (optionalSize > 0)
            ntNode.Children.Add(new PeNode("IMAGE_OPTIONAL_HEADER", optionalOffset, optionalSize, PeNodeKind.OptionalHeader));
        root.Children.Add(ntNode);

        var sectionNodes = new List<(PeNode Node, Section Section)>();
        for (int i = 0; i < sectionCount; i++)
        {
            ReadOnlySpan<byte> header = sectionTable.AsSpan(i * SectionHeaderSize, SectionHeaderSize);
            string name = SectionName(header[..8]);
            uint virtualAddress = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
            uint rawSize = BinaryPrimitives.ReadUInt32LittleEndian(header[16..]);
            uint rawOffset = BinaryPrimitives.ReadUInt32LittleEndian(header[20..]);

            root.Children.Add(new PeNode($"IMAGE_SECTION_HEADER {name}",
                sectionTableOffset + i * SectionHeaderSize, SectionHeaderSize, PeNodeKind.SectionHeader));

            // A section without data in the file (such as .bss) has nothing to show.
            if (rawSize > 0 && rawOffset < fileLength)
            {
                uint size = (uint)Math.Min(rawSize, fileLength - rawOffset);
                var section = new Section(virtualAddress, rawOffset, size);
                image._sections.Add(section);
                sectionNodes.Add((new PeNode($"SECTION {name}", rawOffset, size), section));
            }
        }

        PeNode? certificates = null;
        foreach ((int index, uint address, uint size) in DataDirectories(optional))
        {
            if (address == 0 || size == 0)
                continue;

            if (index == CertificateDirectory)
            {
                // The only directory whose address is a file offset. It lies after the sections.
                if (address < fileLength)
                {
                    certificates = new PeNode("CERTIFICATE Table", address, Math.Min(size, fileLength - address),
                        PeNodeKind.Certificate);
                }
                continue;
            }

            if (index >= DirectoryNames.Length || DirectoryNames[index] is not { } directoryName)
                continue;

            foreach ((PeNode node, Section section) in sectionNodes)
            {
                // The table has to start inside the part of the section that is in the file.
                long delta = (long)address - section.VirtualAddress;
                if (delta < 0 || delta >= section.RawSize)
                    continue;
                node.Children.Add(new PeNode(directoryName, section.RawOffset + delta,
                    Math.Min(size, node.Length - delta), PeNodeKind.Directory, index));
                break;
            }
        }

        foreach ((PeNode node, _) in sectionNodes)
        {
            node.Children.Sort((a, b) => a.Offset.CompareTo(b.Offset));
            root.Children.Add(node);
        }
        if (certificates is not null)
            root.Children.Add(certificates);
        return image;
    }

    /// <summary>
    /// Reads the node's part of the file and explains it field by field. Returns null if this kind
    /// of node has no interpretation, in which case it can only be shown as a dump.
    /// </summary>
    public IReadOnlyList<PeField>? Interpret(PeNode node)
    {
        if (node.Kind == PeNodeKind.Raw)
            return null;

        using FileStream stream = Open(_path);
        byte[]? data = ReadBytes(stream, node.Offset, (int)Math.Min(node.Length, MaxRead));
        if (data is null)
            return null;

        var rows = new List<PeField>();
        var writer = new FieldWriter(data, node.Offset, rows);
        switch (node.Kind)
        {
            case PeNodeKind.Signature:
                writer.Number(4, "Signature", _ => "IMAGE_NT_SIGNATURE PE");
                break;
            case PeNodeKind.FileHeader:
                FileHeader(writer);
                break;
            case PeNodeKind.OptionalHeader:
                OptionalHeader(writer);
                break;
            case PeNodeKind.SectionHeader:
                SectionHeader(writer);
                break;
            case PeNodeKind.Certificate:
                Certificates(writer);
                break;
            case PeNodeKind.Directory:
                Directory(node.Index, writer, stream);
                break;
        }

        if (rows.Count == 0)
            return null;
        if (writer.Full)
            rows.Add(new PeField(null, "", "...", "이후 항목은 생략했습니다."));
        return rows;
    }

    #region Headers

    private static void FileHeader(FieldWriter w)
    {
        w.Number(2, "Machine", v => Lookup(Machines, v, "IMAGE_FILE_MACHINE_"));
        w.Number(2, "Number of Sections");
        w.Number(4, "Time Date Stamp", TimeStamp);
        w.Number(4, "Pointer to Symbol Table");
        w.Number(4, "Number of Symbols");
        w.Number(2, "Size of Optional Header");
        ulong characteristics = w.Number(2, "Characteristics");
        w.Flags(characteristics, 2, FileCharacteristics, "IMAGE_FILE_");
    }

    private void OptionalHeader(FieldWriter w)
    {
        int pointer = _is64 ? 8 : 4;
        w.Number(2, "Magic", v => v switch
        {
            0x10B => "IMAGE_NT_OPTIONAL_HDR32_MAGIC",
            0x20B => "IMAGE_NT_OPTIONAL_HDR64_MAGIC",
            0x107 => "IMAGE_ROM_OPTIONAL_HDR_MAGIC",
            _ => "",
        });
        w.Number(1, "Major Linker Version");
        w.Number(1, "Minor Linker Version");
        w.Number(4, "Size of Code");
        w.Number(4, "Size of Initialized Data");
        w.Number(4, "Size of Uninitialized Data");
        w.Number(4, "Address of Entry Point");
        w.Number(4, "Base of Code");
        if (!_is64)
            w.Number(4, "Base of Data");
        w.Number(pointer, "Image Base");
        w.Number(4, "Section Alignment");
        w.Number(4, "File Alignment");
        w.Number(2, "Major O/S Version");
        w.Number(2, "Minor O/S Version");
        w.Number(2, "Major Image Version");
        w.Number(2, "Minor Image Version");
        w.Number(2, "Major Subsystem Version");
        w.Number(2, "Minor Subsystem Version");
        w.Number(4, "Win32 Version Value");
        w.Number(4, "Size of Image");
        w.Number(4, "Size of Headers");
        w.Number(4, "Checksum");
        w.Number(2, "Subsystem", v => Lookup(Subsystems, v, "IMAGE_SUBSYSTEM_"));
        ulong dllCharacteristics = w.Number(2, "DLL Characteristics");
        w.Flags(dllCharacteristics, 2, DllCharacteristics, "IMAGE_DLLCHARACTERISTICS_");
        w.Number(pointer, "Size of Stack Reserve");
        w.Number(pointer, "Size of Stack Commit");
        w.Number(pointer, "Size of Heap Reserve");
        w.Number(pointer, "Size of Heap Commit");
        w.Number(4, "Loader Flags");
        ulong directories = w.Number(4, "Number of Data Directories");

        for (int i = 0; i < (int)Math.Min(directories, 16) && w.Has(8); i++)
        {
            string table = i < DirectoryTableNames.Length ? DirectoryTableNames[i] : "";
            w.Number(4, i == CertificateDirectory ? "Offset" : "RVA", _ => table);
            w.Number(4, "Size");
        }
    }

    private static void SectionHeader(FieldWriter w)
    {
        w.Bytes(8, "Name", bytes => SectionName(bytes));
        w.Number(4, "Virtual Size");
        w.Number(4, "RVA");
        w.Number(4, "Size of Raw Data");
        w.Number(4, "Pointer to Raw Data");
        w.Number(4, "Pointer to Relocations");
        w.Number(4, "Pointer to Line Numbers");
        w.Number(2, "Number of Relocations");
        w.Number(2, "Number of Line Numbers");
        ulong characteristics = w.Number(4, "Characteristics");
        w.Flags(characteristics, 4, SectionCharacteristics, "IMAGE_SCN_");

        ulong alignment = (characteristics >> 20) & 0xF;
        if (alignment != 0)
            w.Add(null, (alignment << 20).ToString("X8"), "", $"IMAGE_SCN_ALIGN_{1 << (int)(alignment - 1)}BYTES");
    }

    private static void Certificates(FieldWriter w)
    {
        while (w.Has(8) && !w.Full)
        {
            int start = w.Position;
            ulong length = w.Number(4, "Length");
            w.Number(2, "Revision", v => v switch
            {
                0x0100 => "WIN_CERT_REVISION_1_0",
                0x0200 => "WIN_CERT_REVISION_2_0",
                _ => "",
            });
            w.Number(2, "Certificate Type", v => Lookup(CertificateTypes, v, "WIN_CERT_TYPE_"));

            // Entries are aligned to 8 bytes.
            if (length < 8 || length > int.MaxValue)
                break;
            w.Position = start + (int)((length + 7) & ~7UL);
        }
    }

    #endregion

    #region Data directories

    private void Directory(int index, FieldWriter w, FileStream stream)
    {
        switch (index)
        {
            case 0:
                Exports(w, stream);
                break;
            case 1:
                Imports(w, stream);
                break;
            case 2:
                ResourceDirectory(w, 0, 0, []);
                break;
            case 3:
                // The entry layout depends on the processor. Others stay a dump.
                if (_machine == MachineAmd64)
                    RuntimeFunctions(w);
                break;
            case 5:
                Relocations(w);
                break;
            case 6:
                DebugDirectory(w, stream);
                break;
            case 9:
                Tls(w);
                break;
            case 10:
                LoadConfig(w);
                break;
            case 12:
                ImportAddresses(w, stream);
                break;
            case 13:
                DelayImports(w, stream);
                break;
            case 14:
                ClrHeader(w);
                break;
        }
    }

    private void Exports(FieldWriter w, FileStream stream)
    {
        w.Number(4, "Characteristics");
        w.Number(4, "Time Date Stamp", TimeStamp);
        w.Number(2, "Major Version");
        w.Number(2, "Minor Version");
        w.Number(4, "Name RVA", v => ReadAscii(stream, ToOffset(v)));
        w.Number(4, "Ordinal Base");
        w.Number(4, "Number of Functions");
        ulong names = w.Number(4, "Number of Names");
        w.Number(4, "Address Table RVA");
        ulong namePointers = w.Number(4, "Name Pointer Table RVA");
        w.Number(4, "Ordinal Table RVA");

        // The exported names, from the name pointer table.
        if (ToOffset(namePointers) is not { } tableOffset)
            return;
        int count = (int)Math.Min(names, MaxRows);
        byte[]? table = ReadBytes(stream, tableOffset, count * 4);
        if (table is null)
            return;
        for (int i = 0; i < count && !w.Full; i++)
        {
            uint nameRva = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(i * 4));
            w.Add(tableOffset + i * 4, nameRva.ToString("X8"), "Function Name RVA", ReadAscii(stream, ToOffset(nameRva)));
        }
    }

    private void Imports(FieldWriter w, FileStream stream)
    {
        // An all-zero descriptor ends the table.
        while (w.Has(20) && !w.Full && !w.IsZero(20))
        {
            w.Number(4, "Import Name Table RVA");
            w.Number(4, "Time Date Stamp", TimeStamp);
            w.Number(4, "Forwarder Chain");
            w.Number(4, "Name RVA", v => ReadAscii(stream, ToOffset(v)));
            w.Number(4, "Import Address Table RVA");
        }
    }

    private void ImportAddresses(FieldWriter w, FileStream stream)
    {
        int size = _is64 ? 8 : 4;
        ulong ordinalFlag = 1UL << (size * 8 - 1);
        while (w.Has(size) && !w.Full)
        {
            ulong value = w.Peek(size);
            if (value == 0)
            {
                w.Number(size, "End of Imports");
            }
            else if ((value & ordinalFlag) != 0)
            {
                w.Number(size, "Ordinal", v => (v & 0xFFFF).ToString("X4"));
            }
            else
            {
                // In the file, an entry points to a hint and a name. A bound entry holds an address instead.
                string name = "";
                if (value <= uint.MaxValue && ToOffset(value) is { } offset && ReadBytes(stream, offset, 2) is { } hint)
                {
                    string function = ReadAscii(stream, offset + 2);
                    if (function.Length > 0)
                        name = $"{BinaryPrimitives.ReadUInt16LittleEndian(hint):X4}  {function}";
                }
                w.Number(size, name.Length > 0 ? "Hint/Name RVA" : "Virtual Address", _ => name);
            }
        }
    }

    private void DelayImports(FieldWriter w, FileStream stream)
    {
        while (w.Has(32) && !w.Full && !w.IsZero(32))
        {
            // Without this bit the addresses are virtual addresses, not RVAs.
            bool rva = (w.Peek(4) & 1) != 0;
            w.Number(4, "Attributes");
            w.Number(4, "Name RVA", v => rva ? ReadAscii(stream, ToOffset(v)) : "");
            w.Number(4, "Module Handle RVA");
            w.Number(4, "Delay Import Address Table RVA");
            w.Number(4, "Delay Import Name Table RVA");
            w.Number(4, "Bound Delay Import Table RVA");
            w.Number(4, "Unload Delay Import Table RVA");
            w.Number(4, "Time Date Stamp", TimeStamp);
        }
    }

    /// <summary>Walks the resource tree: type, then name, then language, then the data entry.</summary>
    private static void ResourceDirectory(FieldWriter w, int at, int level, HashSet<int> seen)
    {
        w.Position = at;
        if (level > 3 || w.Full || !w.Has(16) || !seen.Add(at))
            return;

        string indent = new(' ', level * 2);
        w.Number(4, indent + "Characteristics");
        w.Number(4, indent + "Time Date Stamp", TimeStamp);
        w.Number(2, indent + "Major Version");
        w.Number(2, indent + "Minor Version");
        int named = (int)w.Number(2, indent + "Number of Named Entries");
        int ids = (int)w.Number(2, indent + "Number of ID Entries");

        var children = new List<uint>();
        for (int i = 0; i < named + ids && w.Has(8) && !w.Full; i++)
        {
            w.Number(4, indent + (i < named ? "Name Offset" : "ID"), v =>
            {
                if ((v & 0x80000000) != 0)
                    return w.Utf16At((int)(v & 0x7FFFFFFF));
                return level switch
                {
                    0 => Lookup(ResourceTypes, v, "RT_"),
                    2 => Language(v),
                    _ => "",
                };
            });
            children.Add((uint)w.Number(4, indent + "Offset to Data",
                v => (v & 0x80000000) != 0 ? "Subdirectory" : "Data Entry"));
        }

        foreach (uint child in children)
        {
            if ((child & 0x80000000) != 0)
            {
                ResourceDirectory(w, (int)(child & 0x7FFFFFFF), level + 1, seen);
                continue;
            }

            w.Position = (int)child;
            if (w.Full || !w.Has(16) || !seen.Add((int)child))
                continue;
            string inner = new(' ', (level + 1) * 2);
            w.Number(4, inner + "Data RVA");
            w.Number(4, inner + "Size");
            w.Number(4, inner + "Code Page");
            w.Number(4, inner + "Reserved");
        }
    }

    private static void RuntimeFunctions(FieldWriter w)
    {
        while (w.Has(12) && !w.Full)
        {
            w.Number(4, "Begin Address");
            w.Number(4, "End Address");
            w.Number(4, "Unwind Info Address");
        }
    }

    private static void Relocations(FieldWriter w)
    {
        // Each block is a header followed by 2-byte entries, which are only counted here.
        while (w.Has(8) && !w.Full)
        {
            w.Number(4, "RVA of Block");
            ulong size = w.Number(4, "Size of Block", v => v >= 8 ? $"{(v - 8) / 2:N0} entries" : "");
            if (size < 8 || size > int.MaxValue)
                break;
            w.Position += (int)size - 8;
        }
    }

    private void DebugDirectory(FieldWriter w, FileStream stream)
    {
        while (w.Has(28) && !w.Full)
        {
            w.Number(4, "Characteristics");
            w.Number(4, "Time Date Stamp", TimeStamp);
            w.Number(2, "Major Version");
            w.Number(2, "Minor Version");
            ulong type = w.Number(4, "Type", v => Lookup(DebugTypes, v, "IMAGE_DEBUG_TYPE_"));
            w.Number(4, "Size of Data");
            w.Number(4, "Address of Raw Data");
            w.Number(4, "Pointer to Raw Data", v => type == 2 ? PdbPath(stream, (long)v) : "");
        }
    }

    /// <summary>The PDB path of a CodeView record: "RSDS", a GUID, an age, then the path.</summary>
    private static string PdbPath(FileStream stream, long offset)
    {
        return ReadBytes(stream, offset, 4) is [(byte)'R', (byte)'S', (byte)'D', (byte)'S']
            ? ReadAscii(stream, offset + 24)
            : "";
    }

    private void Tls(FieldWriter w)
    {
        int pointer = _is64 ? 8 : 4;
        w.Number(pointer, "Start Address of Raw Data");
        w.Number(pointer, "End Address of Raw Data");
        w.Number(pointer, "Address of Index");
        w.Number(pointer, "Address of Callbacks");
        w.Number(4, "Size of Zero Fill");
        w.Number(4, "Characteristics");
    }

    private void LoadConfig(FieldWriter w)
    {
        // The structure has grown over the years. Its first field says how much of it is there.
        // Only the fields up to the Control Flow Guard ones are named.
        int pointer = _is64 ? 8 : 4;
        long declared = (long)w.Peek(4);
        (int Size, string Name)[] fields =
        [
            (4, "Size"), (4, "Time Date Stamp"), (2, "Major Version"), (2, "Minor Version"),
            (4, "Global Flags Clear"), (4, "Global Flags Set"), (4, "Critical Section Default Timeout"),
            (pointer, "De-commit Free Block Threshold"), (pointer, "De-commit Total Free Threshold"),
            (pointer, "Lock Prefix Table"), (pointer, "Maximum Allocation Size"), (pointer, "Virtual Memory Threshold"),
            // These two are in the opposite order in the 32-bit structure.
            _is64 ? (8, "Process Affinity Mask") : (4, "Process Heap Flags"),
            _is64 ? (4, "Process Heap Flags") : (4, "Process Affinity Mask"),
            (2, "CSD Version"), (2, "Dependent Load Flags"), (pointer, "Edit List"), (pointer, "Security Cookie"),
            (pointer, "SE Handler Table"), (pointer, "SE Handler Count"),
            (pointer, "Guard CF Check Function Pointer"), (pointer, "Guard CF Dispatch Function Pointer"),
            (pointer, "Guard CF Function Table"), (pointer, "Guard CF Function Count"), (4, "Guard Flags"),
        ];

        foreach ((int size, string name) in fields)
        {
            if (w.Position + size > declared || !w.Has(size))
                break;
            w.Number(size, name, name == "Time Date Stamp" ? TimeStamp : null);
        }
    }

    private static void ClrHeader(FieldWriter w)
    {
        w.Number(4, "Size of Header");
        w.Number(2, "Major Runtime Version");
        w.Number(2, "Minor Runtime Version");
        w.Number(4, "RVA", _ => "MetaData");
        w.Number(4, "Size");
        ulong flags = w.Number(4, "Flags");
        w.Flags(flags, 4, ClrFlags, "COMIMAGE_FLAGS_");
        w.Number(4, "Entry Point Token");
        foreach (string table in new[]
                 {
                     "Resources", "Strong Name Signature", "Code Manager Table", "VTable Fixups",
                     "Export Address Table Jumps", "Managed Native Header",
                 })
        {
            w.Number(4, "RVA", _ => table);
            w.Number(4, "Size");
        }
    }

    #endregion

    #region Reading

    /// <summary>Collects fields while moving through the bytes of one node.</summary>
    private sealed class FieldWriter(byte[] data, long baseOffset, List<PeField> rows)
    {
        public int Position { get; set; }

        /// <summary>No more rows are taken: the view would get too long.</summary>
        public bool Full => rows.Count >= MaxRows;

        public bool Has(int size) => Position >= 0 && size >= 0 && Position <= data.Length - size;

        public bool IsZero(int size) => Has(size) && data.AsSpan(Position, size).IndexOfAnyExcept((byte)0) < 0;

        /// <summary>The little-endian number at the position, without moving. 0 if it is not there.</summary>
        public ulong Peek(int size)
        {
            if (!Has(size))
                return 0;
            ulong value = 0;
            for (int i = size - 1; i >= 0; i--)
                value = (value << 8) | data[Position + i];
            return value;
        }

        /// <summary>Adds a field for the number at the position and moves past it.</summary>
        public ulong Number(int size, string description, Func<ulong, string>? value = null)
        {
            if (!Has(size))
            {
                // The structure is cut short. Nothing after this point can be read either.
                Position = data.Length;
                return 0;
            }

            ulong number = Peek(size);
            rows.Add(new PeField(baseOffset + Position, number.ToString("X" + size * 2), description,
                value?.Invoke(number) ?? ""));
            Position += size;
            return number;
        }

        /// <summary>Adds a field for bytes that are not a number, shown in file order.</summary>
        public void Bytes(int size, string description, Func<ReadOnlySpan<byte>, string> value)
        {
            if (!Has(size))
            {
                Position = data.Length;
                return;
            }

            ReadOnlySpan<byte> bytes = data.AsSpan(Position, size);
            rows.Add(new PeField(baseOffset + Position, Convert.ToHexString(bytes), description, value(bytes)));
            Position += size;
        }

        /// <summary>Adds one line for each named bit that is set.</summary>
        public void Flags(ulong value, int size, (ulong Bit, string Name)[] names, string prefix)
        {
            foreach ((ulong bit, string name) in names)
            {
                if ((value & bit) != 0)
                    rows.Add(new PeField(null, bit.ToString("X" + size * 2), "", prefix + name));
            }
        }

        public void Add(long? offset, string dataText, string description, string value)
        {
            rows.Add(new PeField(offset, dataText, description, value));
        }

        /// <summary>A string stored as a 16-bit length followed by UTF-16 characters.</summary>
        public string Utf16At(int at)
        {
            if (at < 0 || at > data.Length - 2)
                return "";
            int length = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));
            return at + 2 + length * 2 <= data.Length ? Encoding.Unicode.GetString(data, at + 2, length * 2) : "";
        }
    }

    private static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>Reads exactly <paramref name="count"/> bytes, or returns null if the file does not have them.</summary>
    private static byte[]? ReadBytes(FileStream stream, long offset, int count)
    {
        if (offset < 0 || count < 0 || offset > stream.Length - count)
            return null;

        var buffer = new byte[count];
        stream.Seek(offset, SeekOrigin.Begin);
        return stream.ReadAtLeast(buffer, count, throwOnEndOfStream: false) == count ? buffer : null;
    }

    /// <summary>A zero-terminated name. Empty if the offset is missing or the bytes are not printable ASCII.</summary>
    private static string ReadAscii(FileStream stream, long? offset)
    {
        const int MaxLength = 512;
        if (offset is not { } start || start < 0 || start >= stream.Length)
            return "";

        var buffer = new byte[(int)Math.Min(MaxLength, stream.Length - start)];
        stream.Seek(start, SeekOrigin.Begin);
        int read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        int end = buffer.AsSpan(0, read).IndexOf((byte)0);
        if (end <= 0)
            return "";
        foreach (byte b in buffer.AsSpan(0, end))
        {
            if (b is < 0x20 or > 0x7E)
                return "";
        }
        return Encoding.ASCII.GetString(buffer, 0, end);
    }

    /// <summary>File offset of a relative virtual address, or null if it is not in the file.</summary>
    private long? ToOffset(ulong rva)
    {
        foreach (Section section in _sections)
        {
            if (rva >= section.VirtualAddress && rva - section.VirtualAddress < section.RawSize)
                return section.RawOffset + (long)(rva - section.VirtualAddress);
        }
        // The headers are mapped at the start of the image as they are in the file.
        return rva < (ulong)_headersEnd ? (long)rva : null;
    }

    /// <summary>The (index, address, size) entries of the data directory table in the optional header.</summary>
    private static IEnumerable<(int Index, uint Address, uint Size)> DataDirectories(byte[] optional)
    {
        if (optional.Length < 2)
            yield break;

        // PE32 and PE32+ differ in where the table starts.
        int countOffset = BinaryPrimitives.ReadUInt16LittleEndian(optional) switch
        {
            0x10B => 92,
            0x20B => 108,
            _ => -1,
        };
        if (countOffset < 0 || optional.Length < countOffset + 4)
            yield break;

        uint count = Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(optional.AsSpan(countOffset)), 16);
        for (int i = 0; i < count; i++)
        {
            int entry = countOffset + 4 + i * 8;
            if (entry + 8 > optional.Length)
                yield break;
            yield return (i,
                BinaryPrimitives.ReadUInt32LittleEndian(optional.AsSpan(entry)),
                BinaryPrimitives.ReadUInt32LittleEndian(optional.AsSpan(entry + 4)));
        }
    }

    private static string SectionName(ReadOnlySpan<byte> raw)
    {
        int end = raw.IndexOf((byte)0);
        string name = Encoding.ASCII.GetString(end < 0 ? raw : raw[..end]);
        return name.Length == 0 ? "(이름 없음)" : name;
    }

    #endregion

    #region Names

    private static string Lookup((ulong Value, string Name)[] names, ulong value, string prefix)
    {
        foreach ((ulong candidate, string name) in names)
        {
            if (candidate == value)
                return prefix + name;
        }
        return "";
    }

    private static string TimeStamp(ulong seconds)
    {
        // 0 and FFFFFFFF mean "not set".
        return seconds is 0 or uint.MaxValue
            ? ""
            : DateTimeOffset.FromUnixTimeSeconds((long)seconds).UtcDateTime
                .ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);
    }

    private static string Language(ulong id)
    {
        if (id == 0)
            return "Neutral";
        try
        {
            return CultureInfo.GetCultureInfo((int)id).Name;
        }
        catch (Exception ex) when (ex is CultureNotFoundException or ArgumentOutOfRangeException)
        {
            return "";
        }
    }

    private const int CertificateDirectory = 4;

    // Tree node names of the data directories, by index. The certificate table is handled apart,
    // and the last one is reserved.
    private static readonly string?[] DirectoryNames =
    [
        "IMAGE_EXPORT_DIRECTORY",
        "IMPORT Directory Table",
        "IMAGE_RESOURCE_DIRECTORY",
        "IMAGE_RUNTIME_FUNCTION_ENTRY",
        null,
        "IMAGE_BASE_RELOCATION",
        "IMAGE_DEBUG_DIRECTORY",
        "Architecture Data",
        "Global Pointer",
        "IMAGE_TLS_DIRECTORY",
        "IMAGE_LOAD_CONFIG_DIRECTORY",
        "BOUND IMPORT Directory Table",
        "IMPORT Address Table",
        "DELAY IMPORT Descriptors",
        "IMAGE_COR20_HEADER",
        null,
    ];

    // What the entries of the data directory table in the optional header point to.
    private static readonly string[] DirectoryTableNames =
    [
        "EXPORT Table", "IMPORT Table", "RESOURCE Table", "EXCEPTION Table", "CERTIFICATE Table",
        "BASE RELOCATION Table", "DEBUG Directory", "Architecture Specific Data", "GLOBAL POINTER Register",
        "TLS Table", "LOAD CONFIGURATION Table", "BOUND IMPORT Table", "IMPORT Address Table",
        "DELAY IMPORT Descriptors", "CLI Header", "",
    ];

    private static readonly (ulong, string)[] Machines =
    [
        (0x014C, "I386"), (0x0200, "IA64"), (0x8664, "AMD64"), (0x01C0, "ARM"), (0x01C4, "ARMNT"),
        (0xAA64, "ARM64"), (0x0EBC, "EBC"),
    ];

    private static readonly (ulong, string)[] FileCharacteristics =
    [
        (0x0001, "RELOCS_STRIPPED"), (0x0002, "EXECUTABLE_IMAGE"), (0x0004, "LINE_NUMS_STRIPPED"),
        (0x0008, "LOCAL_SYMS_STRIPPED"), (0x0010, "AGGRESIVE_WS_TRIM"), (0x0020, "LARGE_ADDRESS_AWARE"),
        (0x0080, "BYTES_REVERSED_LO"), (0x0100, "32BIT_MACHINE"), (0x0200, "DEBUG_STRIPPED"),
        (0x0400, "REMOVABLE_RUN_FROM_SWAP"), (0x0800, "NET_RUN_FROM_SWAP"), (0x1000, "SYSTEM"),
        (0x2000, "DLL"), (0x4000, "UP_SYSTEM_ONLY"), (0x8000, "BYTES_REVERSED_HI"),
    ];

    private static readonly (ulong, string)[] Subsystems =
    [
        (1, "NATIVE"), (2, "WINDOWS_GUI"), (3, "WINDOWS_CUI"), (5, "OS2_CUI"), (7, "POSIX_CUI"),
        (9, "WINDOWS_CE_GUI"), (10, "EFI_APPLICATION"), (11, "EFI_BOOT_SERVICE_DRIVER"),
        (12, "EFI_RUNTIME_DRIVER"), (13, "EFI_ROM"), (14, "XBOX"), (16, "WINDOWS_BOOT_APPLICATION"),
    ];

    private static readonly (ulong, string)[] DllCharacteristics =
    [
        (0x0020, "HIGH_ENTROPY_VA"), (0x0040, "DYNAMIC_BASE"), (0x0080, "FORCE_INTEGRITY"),
        (0x0100, "NX_COMPAT"), (0x0200, "NO_ISOLATION"), (0x0400, "NO_SEH"), (0x0800, "NO_BIND"),
        (0x1000, "APPCONTAINER"), (0x2000, "WDM_DRIVER"), (0x4000, "GUARD_CF"),
        (0x8000, "TERMINAL_SERVER_AWARE"),
    ];

    private static readonly (ulong, string)[] SectionCharacteristics =
    [
        (0x00000020, "CNT_CODE"), (0x00000040, "CNT_INITIALIZED_DATA"), (0x00000080, "CNT_UNINITIALIZED_DATA"),
        (0x00000200, "LNK_INFO"), (0x00000800, "LNK_REMOVE"), (0x00001000, "LNK_COMDAT"),
        (0x00008000, "GPREL"), (0x01000000, "LNK_NRELOC_OVFL"), (0x02000000, "MEM_DISCARDABLE"),
        (0x04000000, "MEM_NOT_CACHED"), (0x08000000, "MEM_NOT_PAGED"), (0x10000000, "MEM_SHARED"),
        (0x20000000, "MEM_EXECUTE"), (0x40000000, "MEM_READ"), (0x80000000, "MEM_WRITE"),
    ];

    private static readonly (ulong, string)[] CertificateTypes =
    [
        (1, "X509"), (2, "PKCS_SIGNED_DATA"), (3, "RESERVED_1"), (4, "TS_STACK_SIGNED"),
    ];

    private static readonly (ulong, string)[] ResourceTypes =
    [
        (1, "CURSOR"), (2, "BITMAP"), (3, "ICON"), (4, "MENU"), (5, "DIALOG"), (6, "STRING"), (7, "FONTDIR"),
        (8, "FONT"), (9, "ACCELERATOR"), (10, "RCDATA"), (11, "MESSAGETABLE"), (12, "GROUP_CURSOR"),
        (14, "GROUP_ICON"), (16, "VERSION"), (17, "DLGINCLUDE"), (19, "PLUGPLAY"), (20, "VXD"),
        (21, "ANICURSOR"), (22, "ANIICON"), (23, "HTML"), (24, "MANIFEST"),
    ];

    private static readonly (ulong, string)[] DebugTypes =
    [
        (0, "UNKNOWN"), (1, "COFF"), (2, "CODEVIEW"), (3, "FPO"), (4, "MISC"), (5, "EXCEPTION"), (6, "FIXUP"),
        (7, "OMAP_TO_SRC"), (8, "OMAP_FROM_SRC"), (9, "BORLAND"), (10, "RESERVED10"), (11, "CLSID"),
        (12, "VC_FEATURE"), (13, "POGO"), (14, "ILTCG"), (15, "MPX"), (16, "REPRO"),
        (20, "EX_DLLCHARACTERISTICS"),
    ];

    private static readonly (ulong, string)[] ClrFlags =
    [
        (0x00000001, "ILONLY"), (0x00000002, "32BITREQUIRED"), (0x00000004, "IL_LIBRARY"),
        (0x00000008, "STRONGNAMESIGNED"), (0x00000010, "NATIVE_ENTRYPOINT"), (0x00010000, "TRACKDEBUGDATA"),
        (0x00020000, "32BITPREFERRED"),
    ];

    #endregion
}
