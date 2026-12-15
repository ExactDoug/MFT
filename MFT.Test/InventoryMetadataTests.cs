using System;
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
        var b = new byte[1024];
        Buffer.BlockCopy(BitConverter.GetBytes(0x454c4946), 0, b, 0, 4);
        Buffer.BlockCopy(BitConverter.GetBytes((short)0x30), 0, b, 4, 2);
        Buffer.BlockCopy(BitConverter.GetBytes((short)3), 0, b, 6, 2);
        Buffer.BlockCopy(BitConverter.GetBytes((short)0x38), 0, b, 0x14, 2);
        Buffer.BlockCopy(BitConverter.GetBytes((short)1), 0, b, 0x16, 2);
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

}
