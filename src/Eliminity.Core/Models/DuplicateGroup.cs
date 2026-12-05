using Eliminity.Services;

namespace Eliminity.Models;

internal sealed record DuplicateGroup(string Name, AnalysisItem[] Copies)
{
    public string ShortName => System.IO.Path.GetFileName(Name);
    public int CopyCount => Copies.Length;
    public long FileSizeBytes => Copies[0].SizeBytes;
    public string FileSizeDisplay => Copies[0].SizeDisplay;
    public long? RecoverableBytes => EstimatedRecoverableBytes();
    public string RecoverableDisplay => RecoverableBytes is { } bytes
        ? ByteSizeFormatter.Format(bytes)
        : "Sin confirmar";
    public string Title => $"{Name} · {Copies.Length:N0} rutas · {Copies[0].SizeDisplay} por archivo";

    public long? EstimatedRecoverableBytes()
    {
        if (Copies.Any(copy => copy.PhysicalFile is not { LinkCount: > 0 } identity ||
            string.IsNullOrEmpty(identity.Id)))
            return null;

        var removable = 0;
        var retained = false;
        foreach (var file in Copies.GroupBy(copy => copy.PhysicalFile!.Id))
        {
            var linkCount = file.First().PhysicalFile!.LinkCount;
            var paths = file.Count();
            if (paths > linkCount || file.Any(copy => copy.PhysicalFile!.LinkCount != linkCount))
                return null;
            if (paths < linkCount || file.Any(copy => copy.ReviewStatus == "Conservar" ||
                copy.ManualStatus == ManualReviewStatus.Keep))
                retained = true;
            else
                removable++;
        }

        var removableCopies = Math.Max(0L, removable - (retained ? 0L : 1L));
        var size = Copies[0].SizeBytes;
        return size < 0 || removableCopies > 0 && size > long.MaxValue / removableCopies
            ? null
            : size * removableCopies;
    }
}
