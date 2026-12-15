using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using MFT.Attributes;
using MFT.Other;
using System.Text;
using NUnit.Framework;

namespace MFT.Test;

public class InventoryMetadataTests
{
    private static byte[] NonResident(ushort flags, ulong vcn, ushort runOffset)
    {
        var b = new byte[96];
        Buffer.BlockCopy(BitConverter.GetBytes(flags), 0, b, 0x0c, 2);
        Buffer.BlockCopy(BitConverter.GetBytes(vcn), 0, b, 0x10, 8);
        Buffer.BlockCopy(BitConverter.GetBytes(runOffset), 0, b, 0x20, 2);
        Buffer.BlockCopy(BitConverter.GetBytes(8192UL), 0, b, 0x28, 8);
        Buffer.BlockCopy(BitConverter.GetBytes(4096UL), 0, b, 0x40, 8);
        b[runOffset] = 0x01; // sparse run: length field only
        b[runOffset + 1] = 2;
        b[runOffset + 2] = 0x11; // allocated run, relative offset zero
        b[runOffset + 3] = 1;
        b[runOffset + 4] = 0;
        b[runOffset + 5] = 0;
        return b;
    }

    [Test]
    public void DistinguishesSparseRunsFromZeroRelativeOffsets()
    {
        var n = new NonResidentData(NonResident(0x8000, 0, 0x48));
        Assert.That(n.TotalAllocatedSize, Is.EqualTo(4096UL));
        Assert.That(n.DataRuns[0].IsSparse, Is.True);
        Assert.That(n.DataRuns[1].IsSparse, Is.False);
    }

    [Test]
    public void DoesNotInterpretAbsentOrNonInitialTotalAllocation()
    {
        Assert.That(new NonResidentData(NonResident(0, 0, 0x48)).TotalAllocatedSize, Is.Null);
        Assert.That(new NonResidentData(NonResident(0x8000, 1, 0x48)).TotalAllocatedSize, Is.Null);
        Assert.That(new NonResidentData(NonResident(0x8000, 0, 0x40)).TotalAllocatedSize, Is.Null);
    }

    [Test]
    public void RetainsUnknownRawReparseTagWithoutParsingProviderPayload()
    {
        var b = new byte[40];
        Buffer.BlockCopy(BitConverter.GetBytes(0xc0), 0, b, 0, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(40), 0, b, 4, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(8), 0, b, 0x10, 4);
        Buffer.BlockCopy(BitConverter.GetBytes((short)24), 0, b, 0x14, 2);
        Buffer.BlockCopy(BitConverter.GetBytes(0x9000f01aU), 0, b, 24, 4);
        var rp = new ReparsePoint(b);
        Assert.That(rp.RawTag, Is.EqualTo(0x9000f01aU));
    }

    private static FileRecord Record(params Data[] streams)
    {
        return Record(FileRecord.EntryFlag.InUse, streams);
    }

    private static FileRecord Directory(params Data[] streams)
    {
        return Record(FileRecord.EntryFlag.InUse | FileRecord.EntryFlag.IsDirectory, streams);
    }

    private static FileRecord Record(FileRecord.EntryFlag flags, Data[] streams)
    {
        var b = new byte[1024];
        Buffer.BlockCopy(BitConverter.GetBytes(0x454c4946), 0, b, 0, 4);
        Buffer.BlockCopy(BitConverter.GetBytes((short)0x30), 0, b, 4, 2);
        Buffer.BlockCopy(BitConverter.GetBytes((short)3), 0, b, 6, 2);
        Buffer.BlockCopy(BitConverter.GetBytes((short)0x38), 0, b, 0x14, 2);
        Buffer.BlockCopy(BitConverter.GetBytes((short)flags), 0, b, 0x16, 2);
        Buffer.BlockCopy(BitConverter.GetBytes(0x40), 0, b, 0x18, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(1024), 0, b, 0x1c, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(-1), 0, b, 0x38, 4);
        var record = new FileRecord(b, 0, false);
        record.Attributes.AddRange(streams);
        return record;
    }

    private static Data Resident(string name, int length)
    {
        var nameBytes = Encoding.Unicode.GetBytes(name);
        var contentOffset = 24 + nameBytes.Length;
        var b = new byte[contentOffset + length];
        Buffer.BlockCopy(BitConverter.GetBytes(0x80), 0, b, 0, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(b.Length), 0, b, 4, 4);
        b[9] = (byte)name.Length;
        Buffer.BlockCopy(BitConverter.GetBytes((short)24), 0, b, 0x0a, 2);
        Buffer.BlockCopy(BitConverter.GetBytes(length), 0, b, 0x10, 4);
        Buffer.BlockCopy(BitConverter.GetBytes((short)contentOffset), 0, b, 0x14, 2);
        Buffer.BlockCopy(nameBytes, 0, b, 24, nameBytes.Length);
        return new Data(b);
    }

    private static Data NonResidentStream(ushort flags, ulong vcn, ulong logical, ushort runOffset = 0x48)
    {
        var b = NonResident(flags, vcn, runOffset);
        Buffer.BlockCopy(BitConverter.GetBytes(0x80), 0, b, 0, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(b.Length), 0, b, 4, 4);
        b[8] = 1;
        Buffer.BlockCopy(BitConverter.GetBytes(logical), 0, b, 0x30, 8);
        if (flags == 0)
        {
            b[runOffset] = 0x11; // an ordinary stream has no holes: two mapped clusters
            b[runOffset + 2] = 1;
            b[runOffset + 3] = 0;
        }
        return new Data(b);
    }

    private static Data Named(string name, Data stream)
    {
        // The same stream with a name: the run list moves past it.
        var nameBytes = Encoding.Unicode.GetBytes(name);
        var n = stream.NonResidentData;
        var b = new byte[0x48 + nameBytes.Length + 24];
        Buffer.BlockCopy(BitConverter.GetBytes(0x80), 0, b, 0, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(b.Length), 0, b, 4, 4);
        b[8] = 1;
        b[9] = (byte)name.Length;
        Buffer.BlockCopy(BitConverter.GetBytes((short)0x48), 0, b, 0x0a, 2);
        Buffer.BlockCopy(BitConverter.GetBytes((ushort)stream.AttributeDataFlag), 0, b, 0x0c, 2);
        Buffer.BlockCopy(BitConverter.GetBytes(n.StartingVirtualClusterNumber), 0, b, 0x10, 8);
        var runs = 0x48 + nameBytes.Length;
        Buffer.BlockCopy(BitConverter.GetBytes((ushort)runs), 0, b, 0x20, 2);
        Buffer.BlockCopy(BitConverter.GetBytes(n.AllocatedSize), 0, b, 0x28, 8);
        Buffer.BlockCopy(BitConverter.GetBytes(n.ActualSize), 0, b, 0x30, 8);
        Buffer.BlockCopy(BitConverter.GetBytes(n.TotalAllocatedSize ?? 0), 0, b, 0x40, 8);
        Buffer.BlockCopy(nameBytes, 0, b, 0x48, nameBytes.Length);
        foreach (var run in n.DataRuns)
        {
            b[runs++] = (byte)(run.IsSparse ? 0x01 : 0x11);
            b[runs++] = (byte)run.ClustersInRun;
            if (!run.IsSparse) b[runs++] = 1;
        }
        return new Data(b);
    }

    [Test]
    public void PrimaryStreamIgnoresNamedStreamsAndContinuationExtents()
    {
        var r = Record(Resident("Zone.Identifier", 7), NonResidentStream(0, 1, 999),
            NonResidentStream(0, 0, 6000));
        Assert.That(r.GetPrimaryDataSize(), Is.EqualTo(6000UL));
        Assert.That(r.GetFileSize(), Is.EqualTo(6000UL));
        Assert.That(r.GetStreamAllocatedSize(), Is.EqualTo(8192UL));
        Assert.That(r.GetStreamAllocatedSize("Zone.Identifier"), Is.EqualTo(0UL));
    }

    [Test]
    public void DistinguishesUnknownAndResidentZeroAndSparseAllocation()
    {
        Assert.That(Record(Resident("", 0)).GetPrimaryDataSize(), Is.EqualTo(0UL));
        Assert.That(Record(Resident("", 5)).GetStreamAllocatedSize(), Is.EqualTo(0UL));
        Assert.That(Record(Resident("ads", 3)).GetPrimaryDataSize(), Is.Null);
        Assert.That(Record(Resident("", 1), Resident("", 2)).GetPrimaryDataSize(), Is.Null);
        Assert.That(Record(NonResidentStream(0x8000, 0, 8192)).GetStreamAllocatedSize(), Is.EqualTo(4096UL));
        Assert.That(Record(NonResidentStream(1, 0, 8192)).GetStreamAllocatedSize(), Is.EqualTo(4096UL));
        Assert.That(Record(NonResidentStream(0x8000, 0, 8192, 0x40)).GetStreamAllocatedSize(), Is.Null);
    }

    [Test]
    public void ReparsePathOffsetsAreRelativeToPathBuffer()
    {
        var b = new byte[64];
        Buffer.BlockCopy(BitConverter.GetBytes(0xc0), 0, b, 0, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(b.Length), 0, b, 4, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(40), 0, b, 0x10, 4);
        Buffer.BlockCopy(BitConverter.GetBytes((short)24), 0, b, 0x14, 2);
        Buffer.BlockCopy(BitConverter.GetBytes(0xa000000cU), 0, b, 24, 4);
        Buffer.BlockCopy(BitConverter.GetBytes((ushort)32), 0, b, 28, 2);
        Buffer.BlockCopy(BitConverter.GetBytes((ushort)8), 0, b, 32, 2);
        Buffer.BlockCopy(BitConverter.GetBytes((ushort)6), 0, b, 34, 2);
        Buffer.BlockCopy(BitConverter.GetBytes((ushort)0), 0, b, 36, 2);
        Buffer.BlockCopy(BitConverter.GetBytes((ushort)4), 0, b, 38, 2);
        Buffer.BlockCopy(BitConverter.GetBytes(1U), 0, b, 40, 4);
        Buffer.BlockCopy(Encoding.Unicode.GetBytes("XY"), 0, b, 44, 4);
        Buffer.BlockCopy(Encoding.Unicode.GetBytes("abc"), 0, b, 52, 6);
        var rp = new ReparsePoint(b);
        Assert.That(rp.RawTag, Is.EqualTo(0xa000000cU));
        Assert.That(rp.SubstituteName, Is.EqualTo("abc"));
        Assert.That(rp.PrintName, Is.EqualTo("XY"));
        Assert.That(rp.SymlinkFlagRelative, Is.True);
        Buffer.BlockCopy(BitConverter.GetBytes((ushort)100), 0, b, 32, 2);
        Assert.That(new ReparsePoint(b).SubstituteName, Is.Empty);
    }

    [Test]
    public void FileAllocationSumsEveryStreamAndKeepsEachOne()
    {
        // A WOF-compressed file: the primary stream is all hole, the content is elsewhere.
        var r = Record(Resident("Zone.Identifier", 26), Named("WofCompressedData", NonResidentStream(0, 0, 5000)),
            NonResidentStream(0x8000, 0, 920000));
        var streams = r.GetDataStreams();
        Assert.That(streams.Select(t => t.Name), Is.EqualTo(new[] { "", "Zone.Identifier", "WofCompressedData" }));
        Assert.That(streams.Select(t => t.LogicalSize), Is.EqualTo(new ulong?[] { 920000, 26, 5000 }));
        Assert.That(streams.Select(t => t.AllocatedSize), Is.EqualTo(new ulong?[] { 4096, 0, 8192 }));
        Assert.That(streams.Select(t => t.IsResident), Is.EqualTo(new[] { false, true, false }));
        Assert.That(streams[0].IsPrimary, Is.True);
        Assert.That(streams[0].Flags, Is.EqualTo(AttributeDataFlag.Sparse));
        Assert.That(r.GetFileAllocatedSize(), Is.EqualTo(4096UL + 0 + 8192));
        Assert.That(r.GetStreamAllocatedSize(), Is.EqualTo(4096UL), "the single-stream API covers one stream only");
        Assert.That(r.GetPrimaryDataSize(), Is.EqualTo(920000UL), "other streams never change the logical size");
    }

    [Test]
    public void OneUnknownStreamMakesTheTotalUnknownButStaysListed()
    {
        var r = Record(NonResidentStream(0, 0, 6000), Named("later", NonResidentStream(0, 1, 1)));
        Assert.That(r.GetFileAllocatedSize(), Is.Null);
        var later = r.GetDataStreams().Single(t => t.Name == "later");
        Assert.That(later.LogicalSize, Is.Null);
        Assert.That(later.AllocatedSize, Is.Null);
        Assert.That(r.GetDataStreams()[0].AllocatedSize, Is.EqualTo(8192UL), "known streams keep their values");
        Assert.That(Record().GetFileAllocatedSize(), Is.Null, "a file with no $DATA is unknown, not empty");
    }

    [Test]
    public void ContinuationExtentsAreOneStreamCountedOnce()
    {
        var r = Record(NonResidentStream(0, 0, 6000), NonResidentStream(0, 2, 0));
        Assert.That(r.GetDataStreams().Count, Is.EqualTo(1));
        Assert.That(r.GetFileAllocatedSize(), Is.EqualTo(8192UL));
    }

    [Test]
    public void DirectoryAllocationIsItsNamedStreams()
    {
        var r = Directory(Named("meta", NonResidentStream(0, 0, 6000)));
        Assert.That(r.IsDirectory(), Is.True);
        Assert.That(r.GetFileAllocatedSize(), Is.EqualTo(8192UL));
        Assert.That(r.GetDataStreams().Single().Name, Is.EqualTo("meta"));
        Assert.That(Directory().GetFileAllocatedSize(), Is.EqualTo(0UL));
    }

    [TestCase(2, 2, 8192UL, 4096UL)] // half mapped, 2048-byte clusters
    [TestCase(4, 0, 16384UL, 0UL)] // $BadClus:$Bad on a healthy volume
    [TestCase(2, 1, 8192UL, null)] // 8192 / 3: the run list is incomplete
    [TestCase(4, 4, 24576UL, null)] // 3072 is not a possible cluster size
    public void HolesWithoutASparseFlagAreNotCounted(int holes, int mapped, ulong headerAllocated, ulong? expected)
    {
        var b = NonResident(0, 0, 0x40);
        Buffer.BlockCopy(BitConverter.GetBytes(0x80), 0, b, 0, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(b.Length), 0, b, 4, 4);
        b[8] = 1;
        Buffer.BlockCopy(BitConverter.GetBytes(headerAllocated), 0, b, 0x28, 8);
        Array.Clear(b, 0x40, b.Length - 0x40);
        b[0x40] = 0x01;
        b[0x41] = (byte)holes;
        if (mapped > 0)
        {
            b[0x42] = 0x11;
            b[0x43] = (byte)mapped;
            b[0x44] = 1;
        }

        var r = Record(new Data(b));
        Assert.That(r.GetStreamAllocatedSize(), Is.EqualTo(expected));
        Assert.That(r.GetFileAllocatedSize(), Is.EqualTo(expected));
    }

    // Genuine Windows-written $MFT files already in this repository.
    [TestCase("tdungan", 4096UL, 35000)]
    [TestCase("xw", 2048UL, 400)]
    [TestCase("NIST/DFR-16", 512UL, 60)]
    public void RealMftAllocationMatchesMappedClusters(string fixture, ulong clusterSize, int minimumStreams)
    {
        var mft = MftFile.Load(Path.Combine(TestFiles(), fixture, "$MFT"), false);
        var checkedStreams = 0;
        foreach (var r in mft.FileRecords.Values.Where(t => t.MftRecordToBaseRecord.MftEntryNumber == 0))
        {
            ulong sum = 0;
            foreach (var stream in r.GetDataStreams())
            {
                ulong mapped = 0;
                foreach (var run in r.Attributes.OfType<Data>().Where(t => t.Name == stream.Name && !t.IsResident)
                             .SelectMany(t => t.NonResidentData.DataRuns).Where(t => !t.IsSparse))
                {
                    mapped += run.ClustersInRun * clusterSize;
                }

                Assert.That(stream.AllocatedSize, Is.EqualTo(mapped), $"entry {r.EntryNumber} stream '{stream.Name}'");
                Assert.That(stream.AllocatedSize, Is.EqualTo(r.IsDirectory() && stream.IsPrimary
                    ? mapped
                    : r.GetStreamAllocatedSize(stream.Name)));
                sum += mapped;
                checkedStreams++;
            }

            if (r.GetDataStreams().Count > 0)
            {
                Assert.That(r.GetFileAllocatedSize(), Is.EqualTo(sum), $"entry {r.EntryNumber}");
            }
        }

        Assert.That(checkedStreams, Is.GreaterThan(minimumStreams));
    }

    private static string TestFiles([CallerFilePath] string source = "")
    {
        return Path.Combine(Path.GetDirectoryName(source), "TestFiles");
    }
}
