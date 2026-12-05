using System.IO;
using System.Text.Json;
using Eliminity.Models;

namespace Eliminity.Services;

internal sealed record RecentReport(
    string Path, string Root, DateTimeOffset ScanDate, bool IsPartial, int Pending, string? MachineName = null)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string ScanDateDisplay => ScanDate.LocalDateTime.ToString("g");
    public string Coverage => IsPartial ? "Parcial" : "Completo";
    public string MachineDisplay => string.IsNullOrWhiteSpace(MachineName) ? "—" : MachineName;

    public static RecentReport FromReport(string path, string root, ScanReportData data)
    {
        var pending = (data.ManualReviews ?? [])
            .GroupBy(review => review.File.ElementId)
            .Count(reviews => reviews.Last().Status == ManualReviewStatus.Pending);
        return new RecentReport(path, root, data.ScanDate, data.IsPartial, pending, data.MachineName);
    }
}

internal sealed class RecentReportStore(string path)
{
    internal const int MaximumItems = 12;

    internal static RecentReportStore ForCurrentUser() => new(System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Eliminity", "recent-reports.json"));

    internal RecentReport[] Load()
    {
        try
        {
            using var file = File.OpenRead(path);
            return (JsonSerializer.Deserialize<RecentReport[]>(file) ?? [])
                .Where(report => report is not null && !string.IsNullOrWhiteSpace(report.Root) &&
                    !string.IsNullOrWhiteSpace(report.Path) && report.Pending >= 0 &&
                    System.IO.Path.IsPathFullyQualified(report.Path))
                .DistinctBy(report => report.Path, StringComparer.OrdinalIgnoreCase)
                .Take(MaximumItems)
                .ToArray();
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
    }

    internal RecentReport[] Remember(RecentReport report) => Update(report.Path, report);

    internal RecentReport[] Forget(string reportPath) => Update(reportPath, null);

    private RecentReport[] Update(string reportPath, RecentReport? newest)
    {
        RecentReport[] existing;
        try { existing = Load(); }
        catch (JsonException) { existing = []; }
        var remaining = existing.Where(report => !StringComparer.OrdinalIgnoreCase.Equals(report.Path, reportPath));
        var updated = (newest is null ? remaining : remaining.Prepend(newest)).Take(MaximumItems).ToArray();
        var directory = System.IO.Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = System.IO.Path.Combine(directory, $"recent-{Guid.NewGuid():N}.tmp");
        var created = false;
        try
        {
            using (var file = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write))
            {
                created = true;
                JsonSerializer.Serialize(file, updated);
            }
            File.Move(temporaryPath, path, overwrite: true);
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
        return updated;
    }
}
