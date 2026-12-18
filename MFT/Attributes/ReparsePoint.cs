using System;
using System.Text;
using Serilog;

namespace MFT.Attributes;

public class ReparsePoint : Attribute
{
    public enum ReparsePointTag
    {
        ReservedZero,
        ReservedOne,
        ReservedTwo,
        DriverExtender,
        HierarchicalStorageManager2,
        SisFilterDriver,
        DistributedFileSystem,
        FilterManagerTestHarness,
        DistributedFileSystemR,
        MountPoint,
        SymbolicLink,
        Wim,
        Csv,
        HierarchicalStorageManager,
        DeDupe,
        Nfs,
        FilePlaceHolder,
        Wof,
        Wci,
        GlobalReparse,
        AppExeCLink,
        Hfs,
        Unhandled,
        OneDrive,
        Cloud,
        CloudRoot,
        CloudOnDemand,
        CloudRootOnDemand,
        Gvfs,
        IisCache,
        LxSymLink,
        WciTombstone,
        GvfsTombstone,
        AppXStrim
    }

    public ReparsePoint(byte[] rawBytes) : base(rawBytes)
    {
        if (IsResident && AttributeContentLength >= 4 && ContentOffset >= 0 &&
            ContentOffset <= rawBytes.Length - 4 && AttributeContentLength <= rawBytes.Length - ContentOffset)
        {
            RawTag = BitConverter.ToUInt32(rawBytes, ContentOffset);
        }

        if (!RawTag.HasValue || AttributeContentLength < 8)
        {
            SubstituteName = string.Empty;
            PrintName = string.Empty;

            return;
        }

        var content = new byte[AttributeContentLength];

        Buffer.BlockCopy(rawBytes, ContentOffset, content, 0, AttributeContentLength);

        var tag = RawTag.Value;

        switch (tag)
        {
            case 0x00000000:
                Tag = ReparsePointTag.ReservedZero;
                break;
            case 0x00000001:
                Tag = ReparsePointTag.ReservedOne;
                break;
            case 0x00000002:
                Tag = ReparsePointTag.ReservedTwo;
                break;
            case 0x80000005:
                Tag = ReparsePointTag.DriverExtender;
                break;
            case 0x80000006:
                Tag = ReparsePointTag.HierarchicalStorageManager2;
                break;
            case 0x80000007:
                Tag = ReparsePointTag.SisFilterDriver;
                break;
            case 0x80000008:
                Tag = ReparsePointTag.Wim;
                break;
            case 0x80000009:
                Tag = ReparsePointTag.Csv;
                break;
            case 0x8000000a:
                Tag = ReparsePointTag.DistributedFileSystem;
                break;
            case 0x8000000b:
                Tag = ReparsePointTag.FilterManagerTestHarness;
                break;
            case 0x80000012:
                Tag = ReparsePointTag.DistributedFileSystemR;
                break;
            case 0xa0000003:
                Tag = ReparsePointTag.MountPoint;
                break;
            case 0xa000000c:
                Tag = ReparsePointTag.SymbolicLink;
                break;
            case 0xc0000004:
                Tag = ReparsePointTag.HierarchicalStorageManager;
                break;
            case 0x80000013:
                Tag = ReparsePointTag.DeDupe;
                break;
            case 0x80000014:
                Tag = ReparsePointTag.Nfs;
                break;
            case 0x80000015:
                Tag = ReparsePointTag.FilePlaceHolder;
                break;

            case 0x80000017:
                Tag = ReparsePointTag.Wof;
                break;
            case 0x80000018:
                Tag = ReparsePointTag.Wci;
                break;
            case 0x80000019:
                Tag = ReparsePointTag.GlobalReparse;
                break;
            case 0x8000001B:
                Tag = ReparsePointTag.AppExeCLink;
                break;
            case 0x8000001E:
                Tag = ReparsePointTag.Hfs;
                break;
            case 0x80000020:
                Tag = ReparsePointTag.Unhandled;
                break;
            case 0x80000021:
                Tag = ReparsePointTag.OneDrive;
                break;
            case 0x9000001A:
                Tag = ReparsePointTag.Cloud;
                break;
            case 0x9000101A:
                Tag = ReparsePointTag.CloudRoot;
                break;
            case 0x9000201A:
                Tag = ReparsePointTag.CloudOnDemand;
                break;

            case 0x9000301A:
                Tag = ReparsePointTag.CloudRootOnDemand;
                break;
            case 0x9000001C:
                Tag = ReparsePointTag.Gvfs;
                break;
            case 0xA0000010:
                Tag = ReparsePointTag.IisCache;
                break;
            case 0xA0000019:
                Tag = ReparsePointTag.GlobalReparse;
                break;
            case 0xA000001D:
                Tag = ReparsePointTag.LxSymLink;
                break;
            case 0xA000001F:
                Tag = ReparsePointTag.WciTombstone;
                break;

            case 0xA0000022:
                Tag = ReparsePointTag.GvfsTombstone;
                break;

            case 0xC0000014:
                Tag = ReparsePointTag.AppXStrim;
                break;
            default:
                Tag = ReparsePointTag.Unhandled;
                break;
        }

        SubstituteName = string.Empty;
        PrintName = string.Empty;

        // Microsoft REPARSE_DATA_BUFFER offsets are relative to PathBuffer,
        // not the header or one another. Other provider payloads are opaque.
        if (Tag != ReparsePointTag.SymbolicLink && Tag != ReparsePointTag.MountPoint)
        {
            return;
        }

        var pathBase = Tag == ReparsePointTag.SymbolicLink ? 20 : 16;
        var dataEnd = 8 + BitConverter.ToUInt16(content, 4);
        if (dataEnd < pathBase || dataEnd > content.Length)
        {
            return;
        }

        if (Tag == ReparsePointTag.SymbolicLink)
        {
            SymlinkFlagRelative = (BitConverter.ToUInt32(content, 16) & 1) != 0;
        }

        SubstituteName = ReadPath(content, pathBase, dataEnd, 8, 10);
        PrintName = ReadPath(content, pathBase, dataEnd, 12, 14);
    }

    private static string ReadPath(byte[] content, int pathBase, int end, int offsetField, int lengthField)
    {
        var offset = BitConverter.ToUInt16(content, offsetField);
        var length = BitConverter.ToUInt16(content, lengthField);
        var start = pathBase + offset;
        if ((offset & 1) != 0 || (length & 1) != 0 || start > end || length > end - start)
        {
            return string.Empty;
        }

        return Encoding.Unicode.GetString(content, start, length);
    }

    public string SubstituteName { get; }
    public string PrintName { get; }
    public ReparsePointTag Tag { get; }
    /// <summary>
    /// The exact tag as stored, including tags this library does not know. Null means UNKNOWN,
    /// not "no tag": NTFS can store the reparse data outside the FILE record, and then the tag is
    /// not in $MFT at all. The file is still a reparse point, and StandardInfo still has the
    /// ReparsePoint flag. Report it as unknown; <see cref="Tag" /> is then only a default value.
    /// </summary>
    public uint? RawTag { get; }

    public bool SymlinkFlagRelative { get; }

    public override string ToString()
    {
        var sb = new StringBuilder();

        sb.AppendLine("**** REPARSE POINT ****");

        sb.AppendLine(base.ToString());

        sb.AppendLine();

        sb.AppendLine($"Substitute Name: {SubstituteName} Print Name: {PrintName} Tag: {Tag}");

        return sb.ToString();
    }
}