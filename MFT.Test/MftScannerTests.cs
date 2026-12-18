using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using MFT.Attributes;
using MFT.Other;
using NUnit.Framework;

namespace MFT.Test;

public class MftScannerTests
{
    private static readonly HashSet<AttributeType> Listing = new()
    {
        AttributeType.StandardInformation, AttributeType.FileName, AttributeType.Data, AttributeType.ReparsePoint
    };

    // Genuine Windows-written $MFT files already in this repository.
    [TestCase("tdungan")]
    [TestCase("xw")]
    [TestCase("NIST/DFR-16")]
    public void MatchesMftForEveryInUseRecord(string fixture)
    {
        var path = Path.Combine(TestFiles(), fixture, "$MFT");
        var mft = MftFile.Load(path, false, Listing);
        var expected = mft.FileRecords.Values.Where(t => !IsExtension(t)).ToDictionary(t => t.GetKey());

        using var stream = File.OpenRead(path);
        var scanner = new MftScanner(stream, Listing);
        var differences = new List<string>();
        var names = 0;
        var seen = new HashSet<string>();
        foreach (var record in scanner.GetInUseRecords())
        {
            var key = record.GetKey();
            Assert.That(seen.Add(key), Is.True, $"{key} returned twice");
            if (!expected.TryGetValue(key, out var old))
            {
                differences.Add($"{key}: not in Mft");
                continue;
            }

            var before = Describe(old);
            var after = Describe(record);
            if (before != after)
            {
                differences.Add($"{key}: Mft {before} | scanner {after}");
            }

            foreach (var name in record.Attributes.OfType<FileName>().Where(t => t.FileInfo.NameType != NameTypes.Dos))
            {
                var parent = name.FileInfo.ParentMftRecord;
                var want = mft.GetFullParentPath(parent.GetKey());
                var got = scanner.GetFullParentPath(parent.MftEntryNumber, parent.MftSequenceNumber);
                if (want != got)
                {
                    differences.Add($"{key} {name.FileInfo.FileName}: Mft '{want}' | scanner '{got}'");
                }

                names++;
            }
        }

        differences.AddRange(expected.Keys.Where(t => !seen.Contains(t)).Select(t => $"{t}: not returned"));
        Assert.That(differences, Is.Empty);
        Assert.That(scanner.InUseCount, Is.EqualTo(expected.Count));
        Assert.That(scanner.UnreadableRecordCount, Is.Zero);
        Assert.That(scanner.IncompleteRecordCount, Is.Zero);
        Assert.That(names, Is.GreaterThan(expected.Count / 2), "paths were checked");
        TestContext.Out.WriteLine(
            $"{fixture}: {scanner.RecordCount} slots, {scanner.InUseCount} in use, {scanner.FolderCount} folders, " +
            $"{scanner.ExtensionRecordCount} extension records, {names} names, " +
            $"{scanner.UnresolvedFolderCount} unresolved folders");
    }

    [Test]
    public void ReadsTheSameRecordsTwice()
    {
        using var stream = File.OpenRead(Path.Combine(TestFiles(), "xw", "$MFT"));
        var scanner = new MftScanner(stream, Listing);
        var first = scanner.GetInUseRecords().Select(t => t.GetKey()).ToList();
        Assert.That(scanner.GetInUseRecords().Select(t => t.GetKey()), Is.EqualTo(first));
        Assert.That(first.Count, Is.EqualTo(scanner.InUseCount));
    }

    [Test]
    public void RequiresASeekableStream()
    {
        var bytes = Volume(Record(0, 1, InUse, Name("$MFT", 5, 5)));
        Assert.Throws<ArgumentException>(() => new MftScanner(new ForwardOnly(bytes), null));
        Assert.That(new MftScanner(new MemoryStream(bytes), null).InUseCount, Is.EqualTo(1));
    }

    [Test]
    public void FoldersThatAreEachOthersParentsEndAsUnknown()
    {
        var scanner = new MftScanner(new MemoryStream(Volume(
            Record(0, 1, InUse, Name("$MFT", 5, 5)),
            Record(5, 5, Folder, Name(".", 5, 5)),
            Record(6, 1, Folder, Name("A", 7, 1)),
            Record(7, 1, Folder, Name("B", 6, 1)),
            Record(8, 1, Folder, Name("C", 5, 5)))), null);

        Assert.That(scanner.GetFullParentPath(6, 1), Is.EqualTo(@".\PathUnknown\Directory with ID 0x00000006-00000001\B\A"));
        Assert.That(scanner.GetFullParentPath(8, 1), Is.EqualTo(@".\C"));
        Assert.That(scanner.GetFullParentPath(5, 5), Is.EqualTo("."));
        Assert.That(scanner.GetFullParentPath(8, 2), Is.EqualTo(@".\PathUnknown\Directory with ID 0x00000008-00000002"),
            "a reused entry number is a different folder");
        Assert.That(scanner.UnresolvedFolderCount, Is.EqualTo(2));
    }

    [Test]
    public void UsesInUseExtensionRecordsAndIgnoresDeletedOnes()
    {
        var scanner = new MftScanner(new MemoryStream(Volume(
            Record(0, 1, InUse, Name("$MFT", 5, 5)),
            Record(5, 5, Folder, Name(".", 5, 5)),
            // A folder whose name is only in its extension record.
            Record(6, 1, Folder),
            Record(7, 1, InUse, (6, 1), Name("Deep", 5, 5)),
            Record(8, 1, InUse, Name("file.txt", 6, 1), Stream("", 3)),
            Record(9, 1, InUse, (8, 1), Stream("kept", 4)),
            // Deleted, but it still names entry 8 as its base: its attributes are stale.
            Record(10, 1, 0, (8, 1), Stream("stale", 5)),
            // An extension record of an earlier use of entry 8.
            Record(11, 1, InUse, (8, 2), Stream("old", 6)))), null);

        var records = scanner.GetInUseRecords().ToDictionary(t => t.EntryNumber);
        Assert.That(records.Keys, Is.EquivalentTo(new uint[] { 0, 5, 6, 8 }));
        Assert.That(records[8].GetDataStreams().Select(t => t.Name), Is.EqualTo(new[] { "", "kept" }));
        Assert.That(scanner.GetFullParentPath(6, 1), Is.EqualTo(@".\Deep"));
        Assert.That(scanner.FolderCount, Is.EqualTo(2));
        Assert.That(scanner.ExtensionRecordCount, Is.EqualTo(3));
        Assert.That(scanner.InUseCount, Is.EqualTo(4));
    }

    [Test]
    public void SkipsRecordsItCannotReadAndCountsThem()
    {
        var broken = Record(8, 1, InUse, Name("broken", 5, 5));
        // An attribute type the parser does not know makes it throw.
        Buffer.BlockCopy(BitConverter.GetBytes(0x77), 0, broken, 0x38, 4);
        var scanner = new MftScanner(new MemoryStream(Volume(
            Record(0, 1, InUse, Name("$MFT", 5, 5)),
            Record(5, 5, Folder, Name(".", 5, 5)),
            broken,
            Record(9, 1, InUse, Name("fine", 5, 5)))), null);

        Assert.That(scanner.GetInUseRecords().Select(t => t.EntryNumber), Is.EqualTo(new uint[] { 0, 5, 9 }));
        Assert.That(scanner.UnreadableRecordCount, Is.EqualTo(1));
        Assert.That(scanner.InUseCount, Is.EqualTo(4));
    }

    private const FileRecord.EntryFlag InUse = FileRecord.EntryFlag.InUse;
    private const FileRecord.EntryFlag Folder = FileRecord.EntryFlag.InUse | FileRecord.EntryFlag.IsDirectory;

    private static string Describe(FileRecord r)
    {
        var sb = new StringBuilder();
        sb.Append(string.Join(",", r.Attributes.Select(t => t.AttributeType)));
        foreach (var s in r.GetDataStreams())
        {
            sb.Append($" [{s.Name} {s.LogicalSize} {s.AllocatedSize}]");
        }

        sb.Append($" total {r.GetFileAllocatedSize()} tag {r.Attributes.OfType<ReparsePoint>().FirstOrDefault()?.RawTag}");
        return sb.ToString();
    }

    private static bool IsExtension(FileRecord r)
    {
        return r.MftRecordToBaseRecord.MftEntryNumber > 0 && r.MftRecordToBaseRecord.MftSequenceNumber > 0;
    }

    private static byte[] Volume(params byte[][] records)
    {
        var count = records.Max(t => BitConverter.ToUInt32(t, 0x2c)) + 1;
        var volume = new byte[count * 1024];
        foreach (var r in records)
        {
            Buffer.BlockCopy(r, 0, volume, (int)BitConverter.ToUInt32(r, 0x2c) * 1024, 1024);
        }

        return volume;
    }

    private static byte[] Record(uint entry, ushort sequence, FileRecord.EntryFlag flags, params byte[][] attributes)
    {
        return Record(entry, sequence, flags, (0, 0), attributes);
    }

    private static byte[] Record(uint entry, ushort sequence, FileRecord.EntryFlag flags, (uint Entry, ushort Sequence) baseRecord,
        params byte[][] attributes)
    {
        // Fixups at 0x30 are all zero, as are the last two bytes of each sector, so they check out.
        var b = new byte[1024];
        Buffer.BlockCopy(BitConverter.GetBytes(0x454c4946), 0, b, 0, 4);
        Buffer.BlockCopy(BitConverter.GetBytes((short)0x30), 0, b, 4, 2);
        Buffer.BlockCopy(BitConverter.GetBytes((short)3), 0, b, 6, 2);
        Buffer.BlockCopy(BitConverter.GetBytes(sequence), 0, b, 0x10, 2);
        Buffer.BlockCopy(BitConverter.GetBytes((short)0x38), 0, b, 0x14, 2);
        Buffer.BlockCopy(BitConverter.GetBytes((short)flags), 0, b, 0x16, 2);
        Buffer.BlockCopy(BitConverter.GetBytes(1024), 0, b, 0x1c, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(baseRecord.Entry), 0, b, 0x20, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(baseRecord.Sequence), 0, b, 0x26, 2);
        Buffer.BlockCopy(BitConverter.GetBytes(entry), 0, b, 0x2c, 4);
        var at = 0x38;
        foreach (var a in attributes)
        {
            Buffer.BlockCopy(a, 0, b, at, a.Length);
            at += a.Length;
        }

        Buffer.BlockCopy(BitConverter.GetBytes(-1), 0, b, at, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(at + 8), 0, b, 0x18, 4);
        return b;
    }

    private static byte[] Name(string name, uint parentEntry, ushort parentSequence)
    {
        var content = new byte[0x42 + name.Length * 2];
        Buffer.BlockCopy(BitConverter.GetBytes(parentEntry), 0, content, 0, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(parentSequence), 0, content, 6, 2);
        content[0x40] = (byte)name.Length;
        content[0x41] = (byte)NameTypes.Windows;
        Buffer.BlockCopy(Encoding.Unicode.GetBytes(name), 0, content, 0x42, name.Length * 2);
        return Resident(AttributeType.FileName, string.Empty, content);
    }

    private static byte[] Stream(string name, int length)
    {
        return Resident(AttributeType.Data, name, new byte[length]);
    }

    private static byte[] Resident(AttributeType type, string name, byte[] content)
    {
        var contentOffset = (0x18 + name.Length * 2 + 7) & ~7;
        var b = new byte[(contentOffset + content.Length + 7) & ~7];
        Buffer.BlockCopy(BitConverter.GetBytes((int)type), 0, b, 0, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(b.Length), 0, b, 4, 4);
        b[9] = (byte)name.Length;
        Buffer.BlockCopy(BitConverter.GetBytes((short)0x18), 0, b, 0x0a, 2);
        Buffer.BlockCopy(BitConverter.GetBytes(content.Length), 0, b, 0x10, 4);
        Buffer.BlockCopy(BitConverter.GetBytes((short)contentOffset), 0, b, 0x14, 2);
        Buffer.BlockCopy(Encoding.Unicode.GetBytes(name), 0, b, 0x18, name.Length * 2);
        Buffer.BlockCopy(content, 0, b, contentOffset, content.Length);
        return b;
    }

    private sealed class ForwardOnly : MemoryStream
    {
        public ForwardOnly(byte[] bytes) : base(bytes)
        {
        }

        public override bool CanSeek => false;
    }

    private static string TestFiles([CallerFilePath] string source = "")
    {
        return Path.Combine(Path.GetDirectoryName(source), "TestFiles");
    }
}
