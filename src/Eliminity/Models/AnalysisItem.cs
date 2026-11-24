namespace Eliminity.Models;

public sealed record AnalysisItem(
    string Path,
    long SizeBytes,
    DateTime LastWriteTime,
    string Finding,
    string? DuplicateOf = null)
{
    public string SizeDisplay => SizeBytes switch
    {
        >= 1L << 30 => $"{SizeBytes / (double)(1L << 30):N2} GB",
        >= 1L << 20 => $"{SizeBytes / (double)(1L << 20):N1} MB",
        >= 1L << 10 => $"{SizeBytes / (double)(1L << 10):N1} KB",
        _ => $"{SizeBytes:N0} B"
    };
}
