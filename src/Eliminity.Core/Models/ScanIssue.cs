namespace Eliminity.Models;

public enum ScanIssueKind { Pending, AccessDenied, ReadError, LinkSkipped, Changed, CloudOnly }

public sealed record ScanIssue(string Path, ScanIssueKind Kind, bool IncludesSubfolders, bool DuplicateCheck = false)
{
    public string Reason => Kind switch
    {
        ScanIssueKind.Pending => "Recorrido detenido",
        ScanIssueKind.AccessDenied => "Sin permiso",
        ScanIssueKind.LinkSkipped => "Enlace o punto de montaje",
        ScanIssueKind.Changed => "Archivo modificado durante la comprobación",
        ScanIssueKind.CloudOnly => "Archivo solo en la nube (no descargado)",
        _ => "Error de lectura"
    };

    public string Stage => DuplicateCheck ? "Duplicados" : "Recorrido de archivos";
    public string State => Kind == ScanIssueKind.Pending ? "Pendiente" : "Omitida";
}
