using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Eliminity.Models;

namespace Eliminity.Services;

internal static class ScanReportStore
{
    private const string Format = "Eliminity/1";

    public static void Save(string path, ScanIndex index, ScanReportData data)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath)
            ?? throw new InvalidDataException("La ruta de guardado no es válida.");
        var temporaryPath = Path.Combine(directory, $".eliminity-{Guid.NewGuid():N}.tmp");
        var created = false;
        try
        {
            using (var file = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write))
            {
                created = true;
                using var compressed = new GZipStream(file, CompressionLevel.Fastest);
                using (var writer = new BinaryWriter(compressed, Encoding.UTF8, leaveOpen: true))
                {
                    writer.Write(Format);
                    index.WriteTo(writer);
                }
                JsonSerializer.Serialize(compressed, data);
            }
            File.Move(temporaryPath, fullPath, overwrite: true);
            created = false;
        }
        finally
        {
            if (created)
            {
                try { File.Delete(temporaryPath); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    public static (ScanIndex Index, ScanReportData Data) Open(string path)
    {
        using var file = File.OpenRead(path);
        using var compressed = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new BinaryReader(compressed, Encoding.UTF8, leaveOpen: true);
        if (reader.ReadString() != Format)
            throw new InvalidDataException("Esta versión del formato de informe no es compatible.");

        var index = ScanIndex.ReadFrom(reader);
        var data = JsonSerializer.Deserialize<ScanReportData>(compressed);
        if (data?.Findings is null || data.Queries is null || data.Reviews is null || data.View is null ||
            data.Findings.Any(item => item is null || string.IsNullOrEmpty(item.Path)) ||
            data.Queries.Any(query => query is null || string.IsNullOrEmpty(query.QueryId) ||
                query.Items is null || query.Items.Any(item => item is null || string.IsNullOrEmpty(item.Path))) ||
            data.Reviews.Any(entry => entry.Value is null) ||
            data.ProjectReviews?.Any(review => review is null || string.IsNullOrEmpty(review.ElementId) ||
                string.IsNullOrWhiteSpace(review.Project)) == true ||
            data.ManualReviews?.Any(review => review?.File is null || string.IsNullOrEmpty(review.File.Path) ||
                !Enum.IsDefined(review.Status) || review.Note is null) == true ||
            data.Issues?.Any(issue => issue is null || string.IsNullOrWhiteSpace(issue.Path) ||
                !Path.IsPathFullyQualified(issue.Path) || issue.Path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ||
                !Enum.IsDefined(issue.Kind)) == true ||
            data.FilesVisited < 0 || data.BytesVisited < 0 ||
            data.Skipped < 0 || data.View.Extension is null || !double.IsFinite(data.View.MinimumMiB) ||
            data.View.MinimumMiB < 0 || data.View.Folder is null || !index.ContainsFolder(data.View.Folder))
            throw new InvalidDataException("Los datos del informe están incompletos o no son válidos.");

        return (index, data);
    }
}

internal sealed record ScanReportData(
    DateTimeOffset ScanDate, bool IsPartial, int FilesVisited, long BytesVisited, int Skipped,
    AnalysisItem[] Findings, PendingQuery[] Queries, Dictionary<string, ImportedAssessment> Reviews,
    ScanReportView View, ImportedAssessment[]? ProjectReviews = null, ManualReview[]? ManualReviews = null,
    ScanIssue[]? Issues = null, string? MachineName = null, string? VolumeLabel = null);

internal sealed record ScanReportView(
    string Folder, string Extension, double MinimumMiB, DateTime? Before, bool ExplorerSelected,
    bool DuplicatesSelected = false, bool ReviewSelected = false, string? SelectedReviewId = null,
    bool CoverageSelected = false, string NameContains = "");
