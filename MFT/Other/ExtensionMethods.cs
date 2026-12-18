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

        return GetInitialExtent(GetExtents(record, streamName));
    }

    private static IEnumerable<Data> GetExtents(FileRecord record, string streamName)
    {
        return record.Attributes.OfType<Data>()
            .Where(t => string.Equals(t.Name, streamName, System.StringComparison.Ordinal));
    }

    private static Data GetInitialExtent(IEnumerable<Data> extents)
    {
        Data result = null;
        foreach (var data in extents)
        {
            if (!data.IsResident && data.NonResidentData.StartingVirtualClusterNumber != 0)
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
    /// Allocation of ONE stream, the primary by default. For a whole file use
    /// <see cref="GetFileAllocatedSize" />: alternate streams and WOF-compressed
    /// content are allocated to other streams and are not included here.
    /// This is attributable allocation, not total unique physical device use.
    /// Resident streams have no separately allocated data clusters. Null denotes
    /// absent, ambiguous, or insufficient metadata. No content access is performed.
    /// </summary>
    public static ulong? GetStreamAllocatedSize(this FileRecord record, string streamName = "")
    {
        if (record.IsDirectory() && string.IsNullOrEmpty(streamName))
        {
            return 0;
        }

        if (record == null || record.Attributes == null || !record.FixupOk)
        {
            return null;
        }

        var extents = GetExtents(record, streamName).ToList();
        return GetAllocatedSize(GetInitialExtent(extents), extents);
    }

    private static ulong? GetAllocatedSize(Data initial, List<Data> extents)
    {
        if (initial == null)
        {
            return null;
        }

        if (initial.IsResident)
        {
            return 0;
        }

        var nr = initial.NonResidentData;
        if ((initial.AttributeDataFlag & (AttributeDataFlag.Sparse | AttributeDataFlag.Compressed)) != 0)
        {
            return nr.TotalAllocatedSize;
        }

        // $BadClus:$Bad spans the volume with holes but carries no sparse flag, so its
        // header claims every cluster. Count the mapped clusters instead.
        var runs = extents.Where(t => !t.IsResident).SelectMany(t => t.NonResidentData.DataRuns).ToList();
        if (!runs.Any(t => t.IsSparse))
        {
            return nr.AllocatedSize;
        }

        ulong total = 0;
        ulong mapped = 0;
        foreach (var run in runs)
        {
            total += run.ClustersInRun;
            mapped += run.IsSparse ? 0 : run.ClustersInRun;
        }

        // The record does not hold the cluster size, but the header and run list imply it.
        // If they do not imply a possible one, extents are missing: unknown, not a guess.
        if (total == 0 || nr.AllocatedSize % total != 0)
        {
            return null;
        }

        var clusterSize = nr.AllocatedSize / total;
        return clusterSize < 512 || (clusterSize & (clusterSize - 1)) != 0 ? (ulong?)null : clusterSize * mapped;
    }

    /// <summary>
    /// Every $DATA stream of the file, primary first, each with its own sizes. Load the
    /// record through <see cref="Mft" /> so that extension records are included.
    /// Directories list only their named streams; index allocation is not data.
    /// </summary>
    public static List<DataStreamInfo> GetDataStreams(this FileRecord record)
    {
        var streams = new List<DataStreamInfo>();
        if (record == null || record.Attributes == null)
        {
            return streams;
        }

        const AttributeDataFlag known =
            AttributeDataFlag.Compressed | AttributeDataFlag.Encrypted | AttributeDataFlag.Sparse;

        foreach (var group in record.Attributes.OfType<Data>().GroupBy(t => t.Name, System.StringComparer.Ordinal))
        {
            var extents = group.ToList();
            var initial = record.FixupOk ? GetInitialExtent(extents) : null;
            ulong? logical = null;
            if (initial != null)
            {
                logical = initial.IsResident
                    ? (ulong)initial.ResidentData.Data.LongLength
                    : initial.NonResidentData.ActualSize;
            }

            var source = initial ?? extents[0];
            var stream = new DataStreamInfo(group.Key, source.IsResident, source.AttributeDataFlag & known, logical,
                GetAllocatedSize(initial, extents));

            if (stream.IsPrimary)
            {
                streams.Insert(0, stream);
            }
            else
            {
                streams.Add(stream);
            }
        }

        return streams;
    }

    /// <summary>
    /// Allocation of the whole file: the sum of <see cref="GetDataStreams" />. Null if any
    /// stream is unknown, or if a file has no $DATA at all, so a partial sum is never
    /// presented as complete. A hard-linked file has one record and one allocation.
    /// </summary>
    public static ulong? GetFileAllocatedSize(this FileRecord record)
    {
        if (record == null || record.Attributes == null || !record.FixupOk)
        {
            return null;
        }

        var streams = record.GetDataStreams();
        if (streams.Count == 0)
        {
            return record.IsDirectory() ? 0 : (ulong?)null;
        }

        ulong total = 0;
        foreach (var stream in streams)
        {
            if (!stream.AllocatedSize.HasValue)
            {
                return null;
            }

            total += stream.AllocatedSize.Value;
        }

        return total;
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
