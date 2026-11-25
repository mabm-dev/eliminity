using System.IO;
using Eliminity.Models;

namespace Eliminity.Services;

internal sealed class ScanComparison
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private readonly ScanIndex _before;
    private readonly ScanIndex _after;
    private readonly Coverage _beforeCoverage;
    private readonly Coverage _afterCoverage;
    public ScanReportData Before { get; }
    public ScanReportData After { get; }
    public string Root => _before.Root;
    public bool HasIncompleteCoverage => _beforeCoverage.HasGaps || _afterCoverage.HasGaps;

    public ScanComparison((ScanIndex Index, ScanReportData Data) first, (ScanIndex Index, ScanReportData Data) second)
    {
        if (!Paths.Equals(first.Index.Root, second.Index.Root))
            throw new InvalidDataException("Selecciona dos informes de la misma carpeta o unidad.");
        if (first.Data.ScanDate > second.Data.ScanDate)
            (first, second) = (second, first);
        (_before, Before) = first;
        (_after, After) = second;
        _beforeCoverage = new Coverage(Before);
        _afterCoverage = new Coverage(After);
    }

    public ComparisonRows CompareFolders() => Rank(_before.FolderPaths.Union(_after.FolderPaths, Paths)
        .Where(path => !Paths.Equals(path, Root))
        .Select(path => CreateChange(path, _before.GetFolderSize(path), _after.GetFolderSize(path), folder: true))
        .OfType<SizeChange>(), CancellationToken.None);

    public ComparisonRows CompareFiles(string path, CancellationToken cancellationToken) =>
        Rank(EnumerateFileChanges(path, cancellationToken), cancellationToken);

    private IEnumerable<SizeChange> EnumerateFileChanges(string path, CancellationToken cancellationToken)
    {
        foreach (var folder in _before.GetSubtreePaths(path).Union(_after.GetSubtreePaths(path), Paths))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var remaining = new Dictionary<string, long>(Paths);
            foreach (var file in _before.GetDirectFiles(folder))
            {
                cancellationToken.ThrowIfCancellationRequested();
                remaining[file.Name] = file.Size;
            }

            foreach (var file in _after.GetDirectFiles(folder))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var before = remaining.Remove(file.Name, out var size) ? (long?)size : null;
                if (before != file.Size && CreateChange(Path.Combine(folder, file.Name), before, file.Size) is { } change)
                    yield return change;
            }
            foreach (var file in remaining)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return CreateChange(Path.Combine(folder, file.Key), file.Value, null)!;
            }
        }
    }

    private SizeChange? CreateChange(string path, long? before, long? after, bool folder = false)
    {
        if (before == after)
            return null;
        if (folder && (!_beforeCoverage.IsKnown(path, true) || !_afterCoverage.IsKnown(path, true)))
            return new(path, before, after, null, "Total sin confirmar");
        if (before is null)
            return _beforeCoverage.IsKnown(path, folder)
                ? new(path, null, after, after, "Nuevo")
                : new(path, null, after, null, "Sin confirmar (antes)");
        if (after is null)
            return _afterCoverage.IsKnown(path, folder)
                ? new(path, before, null, -before, "Eliminado")
                : new(path, before, null, null, "Sin confirmar (después)");
        return new(path, before, after, after - before, "Cambio de tamaño");
    }

    private sealed class Coverage
    {
        private readonly bool _unknown;
        private readonly HashSet<string> _paths = new(Paths);
        private readonly HashSet<string> _subtrees = new(Paths);
        private readonly HashSet<string> _affectedTotals = new(Paths);

        public Coverage(ScanReportData report)
        {
            _unknown = report.Issues is null && (report.IsPartial || report.Skipped > 0);
            foreach (var issue in report.Issues ?? [])
            {
                if (issue.DuplicateCheck)
                    continue;
                _paths.Add(issue.Path);
                if (issue.IncludesSubfolders)
                    _subtrees.Add(issue.Path);
                for (var parent = Path.GetDirectoryName(issue.Path); parent is not null; parent = Path.GetDirectoryName(parent))
                    _affectedTotals.Add(parent);
            }
        }

        public bool HasGaps => _unknown || _paths.Count > 0;

        public bool IsKnown(string path, bool folder)
        {
            if (_unknown || _paths.Contains(path) || folder && _affectedTotals.Contains(path))
                return false;
            if (_subtrees.Count > 0)
                for (var parent = Path.GetDirectoryName(path); parent is not null; parent = Path.GetDirectoryName(parent))
                    if (_subtrees.Contains(parent))
                        return false;
            return true;
        }
    }

    private static ComparisonRows Rank(IEnumerable<SizeChange> changes, CancellationToken cancellationToken)
    {
        var largest = new PriorityQueue<SizeChange, long>();
        var count = 0;
        foreach (var change in changes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            count++;
            var weight = Math.Abs(change.Delta ?? change.After ?? change.Before ?? 0);
            if (largest.Count < ScanIndex.MaximumRows)
                largest.Enqueue(change, weight);
            else
                largest.EnqueueDequeue(change, weight);
        }
        return new ComparisonRows(count, largest.UnorderedItems.OrderByDescending(entry => entry.Priority)
            .ThenBy(entry => entry.Element.Path, Paths).Select(entry => entry.Element).ToArray());
    }
}

internal sealed record ComparisonRows(int Count, IReadOnlyList<SizeChange> Rows);

internal sealed record SizeChange(string Path, long? Before, long? After, long? Delta, string Status)
{
    public string BeforeDisplay => FormatSize(Before);
    public string AfterDisplay => FormatSize(After);
    public string DeltaDisplay => Delta is null ? "—" : (Delta >= 0 ? "+" : "−") + FormatSize(Math.Abs(Delta.Value));

    private static string FormatSize(long? bytes) => bytes is null ? "—" : new FolderUsage("", bytes.Value).SizeDisplay;
}
