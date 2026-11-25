using System.Security.Cryptography;
using System.Text;

namespace Eliminity.Models;

public sealed record AnalysisItem(
    string Path,
    long SizeBytes,
    DateTime LastWriteTime,
    string Finding,
    string? DuplicateOf = null)
{
    public string ElementId { get; } = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path))).ToLowerInvariant()[..16];
    public string ReviewStatus { get; set; } = "Sin revisar";
    public string? Evidence { get; set; }
    public ManualReviewStatus? ManualStatus { get; set; }
    public string ManualStatusDisplay => DisplayManualStatus(ManualStatus);

    internal static string DisplayManualStatus(ManualReviewStatus? status) => status switch
    {
        ManualReviewStatus.Pending => "Pendiente",
        ManualReviewStatus.Keep => "Conservar",
        ManualReviewStatus.Reviewed => "Revisado",
        _ => ""
    };
    public PhysicalFile? PhysicalFile { get; init; }
    public string PhysicalLinkDisplay => PhysicalFile switch
    {
        { LinkCount: > 1 } file => $"{file.LinkCount} enlaces físicos",
        { LinkCount: 1 } => "1 ruta",
        _ => "Sin verificar"
    };

    public string SizeDisplay => SizeBytes switch
    {
        >= 1L << 30 => $"{SizeBytes / (double)(1L << 30):N2} GB",
        >= 1L << 20 => $"{SizeBytes / (double)(1L << 20):N1} MB",
        >= 1L << 10 => $"{SizeBytes / (double)(1L << 10):N1} KB",
        _ => $"{SizeBytes:N0} B"
    };
}

public sealed record PhysicalFile(string Id, uint LinkCount);

public enum ManualReviewStatus { Pending, Keep, Reviewed }

internal sealed record ManualReview(AnalysisItem File, ManualReviewStatus Status, string Note)
{
    public string Path => File.Path;
    public string State => AnalysisItem.DisplayManualStatus(Status);
    public string ProjectVerdict => File.ReviewStatus;
}
