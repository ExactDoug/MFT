using MFT.Attributes;

namespace MFT.Other;

/// <summary>
/// One $DATA stream of a file, with every extent taken into account. A size that
/// the metadata cannot establish is null, never zero, and the stream is still listed.
/// </summary>
public class DataStreamInfo
{
    public DataStreamInfo(string name, bool isResident, AttributeDataFlag flags, ulong? logicalSize,
        ulong? allocatedSize)
    {
        Name = name;
        IsResident = isResident;
        Flags = flags;
        LogicalSize = logicalSize;
        AllocatedSize = allocatedSize;
    }

    /// <summary>Stream name; empty for the primary stream. "WofCompressedData" holds the
    /// real content of a file compressed by the Windows Overlay Filter.</summary>
    public string Name { get; }

    public bool IsPrimary => Name.Length == 0;

    /// <summary>Content is inside the FILE record, so no clusters are allocated to it.</summary>
    public bool IsResident { get; }

    /// <summary>Compressed, Encrypted and Sparse only.</summary>
    public AttributeDataFlag Flags { get; }

    public ulong? LogicalSize { get; }

    public ulong? AllocatedSize { get; }

    public override string ToString()
    {
        return $"Name: {Name} Logical: {Text(LogicalSize)} Allocated: {Text(AllocatedSize)} Resident: {IsResident}";
    }

    private static string Text(ulong? size)
    {
        return size.HasValue ? $"0x{size.Value:X}" : "unknown";
    }
}
