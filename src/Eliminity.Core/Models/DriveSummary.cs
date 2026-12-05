using Eliminity.Services;

namespace Eliminity.Models;

public sealed record DriveSummary(
    string RootPath,
    string Label,
    string Kind,
    long TotalBytes,
    long FreeBytes)
{
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
    public string TotalDisplay => ByteSizeFormatter.Format(TotalBytes);
    public string FreeDisplay => ByteSizeFormatter.Format(FreeBytes);
    public string DisplayText => string.IsNullOrWhiteSpace(Label)
        ? $"{RootPath} ({Kind}) · Libre: {FreeDisplay} de {TotalDisplay}"
        : $"{RootPath} {Label} ({Kind}) · Libre: {FreeDisplay} de {TotalDisplay}";
}
