using System;
using MFT.Attributes;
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
}
