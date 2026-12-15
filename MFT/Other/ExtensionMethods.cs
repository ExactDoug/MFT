using System.Collections.Generic;
using System.Linq;
using MFT.Attributes;

namespace MFT.Other;

public static class ExtensionMethods
{
    public static int GetReferenceCount(this FileRecord record)
    {
        var fns = record.Attributes.Where(t => t.AttributeType == AttributeType.FileName);

        var hashes = new HashSet<string>();

        foreach (var attribute in fns)
        {
            var fn = (FileName)attribute;
            if (fn.FileInfo.NameType == NameTypes.Dos)
            {
                continue;
            }

            var key = $"{fn.FileInfo.FileName}-{fn.FileInfo.ParentMftRecord.GetKey()}";

            hashes.Add(key);
        }

        return hashes.Count;
    }

    public static ReparsePoint GetReparsePoint(this FileRecord record)
    {
        var reparseAttr =
            record.Attributes.Where(t =>
                t.AttributeType == AttributeType.ReparsePoint).ToList();

        return (ReparsePoint)reparseAttr.FirstOrDefault();
    }

    public static FileName GetFileNameAttributeFromFileRecord(this FileRecord fr) //, int attributeNumber = -1
    {
//            if (attributeNumber > -1)
//            {
//                var fin = fr.Attributes.SingleOrDefault(t =>
//                    t.AttributeType == AttributeType.FileName && ((FileName) t).AttributeNumber == attributeNumber);
//
//                return (FileName) fin;
//            }
        var fi = fr.Attributes.FirstOrDefault(t =>
            t.AttributeType == AttributeType.FileName && ((FileName)t).FileInfo.NameType == NameTypes.DosWindows);

        if (fi != null)
        {
            return (FileName)fi;
        }

        fi = fr.Attributes.FirstOrDefault(t =>
            t.AttributeType == AttributeType.FileName && ((FileName)t).FileInfo.NameType == NameTypes.Windows);

        if (fi != null)
        {
            return (FileName)fi;
        }


        fi = fr.Attributes.FirstOrDefault(t =>
            t.AttributeType == AttributeType.FileName && ((FileName)t).FileInfo.NameType == NameTypes.Posix);

        if (fi != null)
        {
            return (FileName)fi;
        }


        fi = fr.Attributes.SingleOrDefault(t =>
            t.AttributeType == AttributeType.FileName && ((FileName)t).FileInfo.NameType == NameTypes.Dos);

        return (FileName)fi;
    }

    public static string GetKey(this MftEntryInfo mftInfo, bool asDecimal = false)
    {
        if (asDecimal)
        {
            return $"{mftInfo.MftEntryNumber}-{mftInfo.MftSequenceNumber}";
        }

        return $"{mftInfo.MftEntryNumber:X8}-{mftInfo.MftSequenceNumber:X8}";
    }

    public static string GetKey(this FileRecord record, bool asDecimal = false)
    {
        if (asDecimal)
        {
            if (record.IsDeleted())
            {
                return $"{record.EntryNumber}-{record.SequenceNumber - 1}";
            }

            return $"{record.EntryNumber}-{record.SequenceNumber}";
        }


        if (record.IsDeleted())
        {
            return $"{record.EntryNumber:X8}-{record.SequenceNumber - 1:X8}";
        }

        return $"{record.EntryNumber:X8}-{record.SequenceNumber:X8}";
    }

    public static bool IsDirectory(this FileRecord record)
    {
        if (record == null)
        {
            return false;
        }

        return (record.EntryFlags & FileRecord.EntryFlag.IsDirectory) ==
               FileRecord.EntryFlag.IsDirectory;
    }

    public static bool IsDeleted(this FileRecord record)
    {
        return (record.EntryFlags & FileRecord.EntryFlag.InUse) !=
               FileRecord.EntryFlag.InUse;
    }

    public static bool HasAds(this FileRecord record)
    {
        var dataAttrs =
            record.Attributes.Where(t =>
                t.AttributeType == AttributeType.Data && t.NameSize > 0).ToList();

        return dataAttrs.Count > 0;
    }

    public static List<AdsInfo> GetAlternateDataStreams(this FileRecord record)
    {
        var l = new List<AdsInfo>();

        var dataAttrs =
            record.Attributes.Where(t =>
                t.AttributeType == AttributeType.Data && t.NameSize > 0).ToList();

        foreach (var attribute in dataAttrs)
        {
            var da = (Data)attribute;

            if (da.IsResident == false && da.NonResidentData.StartingVirtualClusterNumber > 0)
            {
                continue;
            }

            ulong size;
            if (da.IsResident)
            {
                size = (ulong)da.AttributeContentLength;
            }
            else
            {
                size = da.NonResidentData.ActualSize;
            }

            var adsi = new AdsInfo(da.Name, size, da.ResidentData, da.NonResidentData, da.AttributeNumber);

            l.Add(adsi);
        }

        return l;
    }

    /// <summary>Return the primary data stream's authoritative logical size, if present.</summary>
    public static ulong? GetPrimaryDataSize(this FileRecord record)
    {
        if (record.IsDirectory())
        {
            return 0;
        }

        var data = GetInitialDataAttribute(record, string.Empty);
        if (data == null)
        {
            return null;
        }

        return data.IsResident
            ? (ulong)data.ResidentData.Data.LongLength
            : data.NonResidentData.ActualSize;
    }

    private static Data GetInitialDataAttribute(FileRecord record, string streamName)
    {
        if (record == null || record.Attributes == null || !record.FixupOk)
        {
            return null;
        }

        Data result = null;
        foreach (var attribute in record.Attributes)
        {
            if (!(attribute is Data data) || !string.Equals(data.Name, streamName, System.StringComparison.Ordinal) ||
                (!data.IsResident && data.NonResidentData.StartingVirtualClusterNumber != 0))
            {
                continue;
            }

            // Duplicate initial extents are ambiguous, not a license to guess.
            if (result != null)
            {
                return null;
            }
            result = data;
        }
        return result;
    }

    /// <summary>
    /// Attributable data-stream allocation, not total unique physical device use.
    /// Resident streams have no separately allocated data clusters. Null denotes
    /// absent, ambiguous, or insufficient metadata. No content access is performed.
    /// </summary>
    public static ulong? GetStreamAllocatedSize(this FileRecord record, string streamName = "")
    {
        if (record.IsDirectory() && string.IsNullOrEmpty(streamName))
        {
            return 0;
        }

        var data = GetInitialDataAttribute(record, streamName);
        if (data == null)
        {
            return null;
        }

        if (data.IsResident)
        {
            return 0;
        }

        var nr = data.NonResidentData;
        var special = (data.AttributeDataFlag & (AttributeDataFlag.Sparse | AttributeDataFlag.Compressed)) != 0;
        return special ? nr.TotalAllocatedSize : nr.AllocatedSize;
    }

    // Preserve legacy return type and fallback for existing consumers. Inventory
    // consumers should use GetPrimaryDataSize to distinguish unknown from zero.
    public static ulong GetFileSize(this FileRecord record)
    {
        var primary = record.GetPrimaryDataSize();
        if (primary.HasValue)
        {
            return primary.Value;
        }

        var fn = record?.Attributes?.FirstOrDefault(t => t.AttributeType == AttributeType.FileName) as FileName;
        return fn == null ? 0UL : fn.FileInfo.LogicalSize;
    }
}
