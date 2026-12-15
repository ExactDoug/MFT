namespace MFT.Other;

public class DataRun
{
    public DataRun(ulong clustersInRun, long clusterOffset) : this(clustersInRun, clusterOffset, false)
    {
    }

    public DataRun(ulong clustersInRun, long clusterOffset, bool isSparse)
    {
        ClustersInRun = clustersInRun;
        ClusterOffset = clusterOffset;
        IsSparse = isSparse;
    }

    public ulong ClustersInRun { get; }
    public long ClusterOffset { get; }
    public bool IsSparse { get; }

    public override string ToString()
    {
        return $"Cluster offset: 0x{ClusterOffset:X}, # clusters: 0x{ClustersInRun:X}";
    }
}