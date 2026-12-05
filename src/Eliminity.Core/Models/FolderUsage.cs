using Eliminity.Services;

namespace Eliminity.Models;

public sealed record FolderUsage(string Path, long SizeBytes)
{
    public string Name => System.IO.Path.GetFileName(Path);

    public string SizeDisplay => ByteSizeFormatter.Format(SizeBytes);
}
