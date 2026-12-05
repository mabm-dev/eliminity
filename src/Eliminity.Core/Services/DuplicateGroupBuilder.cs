using Eliminity.Models;

namespace Eliminity.Services;

internal static class DuplicateGroupBuilder
{
    public static DuplicateGroup[] Build(
        IEnumerable<AnalysisItem> findings,
        ScanIndex? index = null,
        Action<AnalysisItem>? applyReview = null)
    {
        return findings.Where(item => item.DuplicateOf is not null)
            .GroupBy(item => item.DuplicateOf!, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var copies = group.DistinctBy(copy => copy.Path, StringComparer.OrdinalIgnoreCase).ToList();
                if (!copies.Any(copy => copy.Path.Equals(group.Key, StringComparison.OrdinalIgnoreCase)) &&
                    index?.FindFile(group.Key) is { } original)
                    copies.Insert(0, original);
                if (applyReview is not null)
                {
                    foreach (var copy in copies)
                        applyReview(copy);
                }
                return new DuplicateGroup(group.Key, copies.ToArray());
            })
            .OrderByDescending(group => group.RecoverableBytes ?? -1)
            .ThenByDescending(group => group.FileSizeBytes)
            .ThenBy(group => group.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
