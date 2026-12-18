using System;
using System.Collections.Generic;
using System.IO;
using MFT.Attributes;
using Serilog;

namespace MFT;

/// <summary>
/// Lists the in-use files of an $MFT without holding its records in memory.
/// </summary>
/// <remarks>
/// <see cref="Mft" /> keeps every record and two maps built from them, which for a volume of a few million
/// records takes gigabytes. This reads the stream twice instead. The first pass keeps only each folder's name
/// and parent, for building paths, and the extension records that hold part of another record's attributes.
/// The second pass parses one in-use record at a time, adds its extension records' attributes, and hands it to
/// the caller, which must finish with it before asking for the next.
/// <para>
/// Deleted records are skipped, and so are deleted extension records: they can still name an in-use record as
/// their base, and their attributes are stale. The stream must be seekable. Paths have the same form as
/// <see cref="Mft.GetFullParentPath" />.
/// </para>
/// </remarks>
public sealed class MftScanner
{
    private const int FileSignature = 0x454c4946;
    private const int BaadSignature = 0x44414142;
    private const uint RootEntry = 5;
    private const ushort RootSequence = 5;

    /// <summary>NTFS paths are at most 32,767 characters, so no real chain of folders is deeper than this.</summary>
    private const int MaxDepth = 16384;

    private const int PathCacheLimit = 100_000;
    private const int RecordsPerRead = 256;

    private static readonly HashSet<AttributeType> NamesOnly = new() { AttributeType.FileName };

    private readonly HashSet<AttributeType> _attributesToParse;
    private readonly Dictionary<uint, Folder> _folders = new();
    private readonly Dictionary<uint, List<byte[]>> _extensions = new();
    private readonly Dictionary<ulong, string> _paths = new();
    private readonly byte[] _record;
    private readonly Stream _stream;
    private readonly HashSet<ulong> _unresolved = new();
    private readonly HashSet<ulong> _visited = new();

    /// <summary>
    /// Reads the stream once to collect folder names and extension records.
    /// </summary>
    /// <param name="stream">The $MFT. It must be seekable, because <see cref="GetInUseRecords" /> reads it again.</param>
    /// <param name="attributesToParse">
    /// Attribute types that <see cref="GetInUseRecords" /> parses; null parses all of them. Folder names are
    /// collected whatever this holds.
    /// </param>
    public MftScanner(Stream stream, HashSet<AttributeType> attributesToParse)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        if (!stream.CanSeek)
        {
            throw new ArgumentException("The stream must be seekable: it is read twice.", nameof(stream));
        }

        _attributesToParse = attributesToParse;

        var header = new byte[0x20];
        stream.Seek(0, SeekOrigin.Begin);
        if (ReadFully(stream, header) < header.Length || BitConverter.ToInt32(header, 0) != FileSignature)
        {
            throw new Exception("Invalid header! Expected 'FILE' Signature.");
        }

        RecordSize = BitConverter.ToInt32(header, 0x1c);
        if (RecordSize < 512 || RecordSize > 65536 || (RecordSize & (RecordSize - 1)) != 0)
        {
            throw new InvalidDataException($"Unsupported FILE record size {RecordSize}.");
        }

        _record = new byte[RecordSize];

        var unnamed = new List<(uint Entry, ushort Sequence)>();
        foreach (var (buffer, start, offset) in Slots())
        {
            RecordCount++;
            var signature = BitConverter.ToInt32(buffer, start);
            if (signature != FileSignature)
            {
                if (signature == BaadSignature)
                {
                    BadRecordCount++;
                }

                continue;
            }

            var flags = (FileRecord.EntryFlag)BitConverter.ToInt16(buffer, start + 0x16);
            if ((flags & FileRecord.EntryFlag.InUse) == 0)
            {
                continue;
            }

            var baseEntry = Reference(buffer, start + 0x20, out var baseSequence);
            if (IsExtension(baseEntry, baseSequence))
            {
                var copy = new byte[RecordSize];
                Buffer.BlockCopy(buffer, start, copy, 0, RecordSize);
                if (!_extensions.TryGetValue(baseEntry, out var parts))
                {
                    _extensions.Add(baseEntry, parts = new List<byte[]>(1));
                }

                parts.Add(copy);
                ExtensionRecordCount++;
                continue;
            }

            InUseCount++;
            if ((flags & FileRecord.EntryFlag.IsDirectory) == 0)
            {
                continue;
            }

            var record = Parse(buffer, start, offset, NamesOnly);
            if (record != null && !AddFolder(record.EntryNumber, record.SequenceNumber, record))
            {
                unnamed.Add((record.EntryNumber, record.SequenceNumber));
            }
        }

        // A folder with many names or a long attribute list can keep its name in an extension record.
        foreach (var (entry, sequence) in unnamed)
        {
            foreach (var part in ExtensionsOf(entry, sequence))
            {
                var record = Parse(part, 0, -1, NamesOnly);
                if (record != null && AddFolder(entry, sequence, record))
                {
                    break;
                }
            }
        }
    }

    /// <summary>Size of one FILE record, from the first record's header.</summary>
    public int RecordSize { get; }

    /// <summary>Record slots read, whatever they hold.</summary>
    public long RecordCount { get; }

    /// <summary>In-use base records: every file and folder <see cref="GetInUseRecords" /> can return.</summary>
    public long InUseCount { get; }

    /// <summary>Slots marked BAAD: NTFS found them damaged.</summary>
    public long BadRecordCount { get; }

    /// <summary>In-use extension records kept in memory for the second pass.</summary>
    public int ExtensionRecordCount { get; }

    /// <summary>Folders whose name is known, for building paths.</summary>
    public int FolderCount => _folders.Count;

    /// <summary>In-use records the parser could not read during the last <see cref="GetInUseRecords" />.</summary>
    public long UnreadableRecordCount { get; private set; }

    /// <summary>
    /// Records returned by the last <see cref="GetInUseRecords" /> that are missing attributes, because one of
    /// their extension records could not be read.
    /// </summary>
    public long IncompleteRecordCount { get; private set; }

    /// <summary>
    /// Distinct parent folders that <see cref="GetFullParentPath" /> could not find, so that paths below them
    /// start with <c>.\PathUnknown</c>.
    /// </summary>
    public int UnresolvedFolderCount => _unresolved.Count;

    /// <summary>
    /// Reads the stream again and returns each in-use base record with its extension records' attributes added.
    /// Records the parser cannot read are counted in <see cref="UnreadableRecordCount" /> and skipped.
    /// </summary>
    public IEnumerable<FileRecord> GetInUseRecords()
    {
        UnreadableRecordCount = 0;
        IncompleteRecordCount = 0;

        foreach (var (buffer, start, offset) in Slots())
        {
            if (BitConverter.ToInt32(buffer, start) != FileSignature ||
                ((FileRecord.EntryFlag)BitConverter.ToInt16(buffer, start + 0x16) & FileRecord.EntryFlag.InUse) == 0)
            {
                continue;
            }

            var baseEntry = Reference(buffer, start + 0x20, out var baseSequence);
            if (IsExtension(baseEntry, baseSequence))
            {
                continue;
            }

            var record = Parse(buffer, start, offset, _attributesToParse);
            if (record == null)
            {
                UnreadableRecordCount++;
                continue;
            }

            var complete = true;
            foreach (var part in ExtensionsOf(record.EntryNumber, record.SequenceNumber))
            {
                var extension = Parse(part, 0, -1, _attributesToParse);
                if (extension == null)
                {
                    complete = false;
                    continue;
                }

                record.Attributes.AddRange(extension.Attributes);
            }

            if (!complete)
            {
                IncompleteRecordCount++;
            }

            yield return record;
        }
    }

    /// <summary>
    /// The full path of a folder, as <see cref="Mft.GetFullParentPath" /> gives it: <c>.</c> is the root, and a
    /// folder that cannot be found becomes <c>.\PathUnknown\Directory with ID 0x{entry:X8}-{sequence:X8}</c>.
    /// </summary>
    public string GetFullParentPath(uint entry, ushort sequence)
    {
        if (_paths.TryGetValue(Key(entry, sequence), out var cached))
        {
            return cached;
        }

        // Climb to a folder whose path is cached, the root, or a folder that is not known. Damaged metadata can
        // make folders each other's parents, so a folder seen twice ends the climb as unknown.
        var chain = new List<(ulong Key, string Name)>();
        string top = null;
        _visited.Clear();
        while (true)
        {
            var key = Key(entry, sequence);
            if (chain.Count > 0 && _paths.TryGetValue(key, out top))
            {
                break;
            }

            var isRoot = entry == RootEntry && sequence == RootSequence;
            var looped = !_visited.Add(key) || chain.Count == MaxDepth;
            if (looped || !_folders.TryGetValue(entry, out var folder) || folder.Sequence != sequence)
            {
                // Mft.GetFullParentPath leaves an unknown root out rather than calling it unknown.
                if (!isRoot || looped)
                {
                    _unresolved.Add(key);
                    top = $".\\PathUnknown\\Directory with ID 0x{entry:X8}-{sequence:X8}";
                }

                break;
            }

            chain.Add((key, folder.Name));
            if (isRoot)
            {
                break;
            }

            entry = folder.ParentEntry;
            sequence = folder.ParentSequence;
        }

        var path = top;
        for (var i = chain.Count - 1; i >= 0; i--)
        {
            path = path == null ? chain[i].Name : path + "\\" + chain[i].Name;
            if (_paths.Count >= PathCacheLimit)
            {
                _paths.Clear();
            }

            _paths[chain[i].Key] = path;
        }

        return path ?? string.Empty;
    }

    private bool AddFolder(uint entry, ushort sequence, FileRecord record)
    {
        foreach (var attribute in record.Attributes)
        {
            if (attribute is not FileName name || name.FileInfo.NameType == NameTypes.Dos)
            {
                continue;
            }

            // Like Mft, the first record seen for an entry number keeps it.
            if (!_folders.ContainsKey(entry))
            {
                var parent = name.FileInfo.ParentMftRecord;
                _folders.Add(entry,
                    new Folder(sequence, parent.MftEntryNumber, parent.MftSequenceNumber, name.FileInfo.FileName));
            }

            return true;
        }

        return false;
    }

    private IEnumerable<byte[]> ExtensionsOf(uint entry, ushort sequence)
    {
        if (!_extensions.TryGetValue(entry, out var parts))
        {
            yield break;
        }

        foreach (var part in parts)
        {
            Reference(part, 0x20, out var baseSequence);
            if (baseSequence == sequence)
            {
                yield return part;
            }
        }
    }

    private FileRecord Parse(byte[] source, int start, long offset, HashSet<AttributeType> attributes)
    {
        // FileRecord applies the fixups in place, so parse a copy: extension records are parsed more than once.
        Buffer.BlockCopy(source, start, _record, 0, RecordSize);
        try
        {
            return new FileRecord(_record, unchecked((int)offset), false, attributes);
        }
        catch (Exception e)
        {
            Log.Warning(e, "Skipping FILE record at offset 0x{Offset:X}: it could not be read", offset);
            return null;
        }
    }

    private IEnumerable<(byte[] Buffer, int Start, long Offset)> Slots()
    {
        _stream.Seek(0, SeekOrigin.Begin);
        var buffer = new byte[RecordSize * RecordsPerRead];
        long offset = 0;
        while (true)
        {
            var read = ReadFully(_stream, buffer);
            for (var start = 0; start + RecordSize <= read; start += RecordSize, offset += RecordSize)
            {
                yield return (buffer, start, offset);
            }

            // A partial record at the end of the stream is not a record.
            if (read < buffer.Length)
            {
                yield break;
            }
        }
    }

    private static int ReadFully(Stream stream, byte[] buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer, total, buffer.Length - total);
            if (read <= 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    /// <summary>Reads a file reference the way <see cref="Other.MftEntryInfo" /> does.</summary>
    private static uint Reference(byte[] buffer, int at, out ushort sequence)
    {
        sequence = BitConverter.ToUInt16(buffer, at + 6);
        var low = BitConverter.ToUInt32(buffer, at);
        uint high = BitConverter.ToUInt16(buffer, at + 4);
        return high == 0 ? low : low + high * 16777216;
    }

    /// <summary>The test <see cref="Mft" /> uses for an extension record.</summary>
    private static bool IsExtension(uint baseEntry, ushort baseSequence)
    {
        return baseEntry > 0 && baseSequence > 0;
    }

    private static ulong Key(uint entry, ushort sequence)
    {
        return entry | (ulong)sequence << 32;
    }

    private readonly struct Folder
    {
        public Folder(ushort sequence, uint parentEntry, ushort parentSequence, string name)
        {
            Sequence = sequence;
            ParentEntry = parentEntry;
            ParentSequence = parentSequence;
            Name = name;
        }

        public ushort Sequence { get; }
        public uint ParentEntry { get; }
        public ushort ParentSequence { get; }
        public string Name { get; }
    }
}
