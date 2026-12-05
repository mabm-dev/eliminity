using System.IO;
using System.Text;
using Eliminity.Models;

namespace Eliminity.Services;

internal static class ReviewExportService
{
    public static string BuildMarkdown(
        string? root,
        string? machineName,
        IReadOnlyList<ManualReview> reviews,
        IReadOnlyDictionary<string, Dictionary<string, ImportedAssessment>> projectReviews)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Lista de revisión de Eliminity");
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(machineName))
            sb.AppendLine($"- **Equipo:** {machineName}");
        if (!string.IsNullOrWhiteSpace(root))
            sb.AppendLine($"- **Ubicación:** `{root}`");
        sb.AppendLine($"- **Generado:** {DateTimeOffset.Now.LocalDateTime:g}");
        sb.AppendLine($"- **Elementos:** {reviews.Count:N0}");
        sb.AppendLine();

        if (reviews.Count == 0)
        {
            sb.AppendLine("_No hay elementos en la lista de revisión._");
            return sb.ToString();
        }

        sb.AppendLine("| Estado | Tamaño | Dictamen IA | Ruta | Nota |");
        sb.AppendLine("| --- | --- | --- | --- | --- |");
        foreach (var review in reviews)
        {
            sb.Append("| ").Append(EscapeMarkdown(review.State))
              .Append(" | ").Append(EscapeMarkdown(review.File.SizeDisplay))
              .Append(" | ").Append(EscapeMarkdown(review.ProjectVerdict))
              .Append(" | `").Append(EscapeMarkdown(review.Path)).Append('`')
              .Append(" | ").Append(EscapeMarkdown(review.Note)).AppendLine(" |");
        }

        var withEvidence = reviews
            .Where(r => projectReviews.TryGetValue(r.File.ElementId, out var dict) && dict.Count > 0)
            .ToArray();
        if (withEvidence.Length > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Evidencia importada por proyecto");
            sb.AppendLine();
            foreach (var review in withEvidence)
            {
                sb.AppendLine($"### `{review.Path}`");
                foreach (var assessment in projectReviews[review.File.ElementId].Values
                    .OrderBy(a => a.Project, StringComparer.CurrentCultureIgnoreCase))
                {
                    var refs = assessment.References is { Count: > 0 }
                        ? $" (Refs: {string.Join(", ", assessment.References)})"
                        : "";
                    sb.AppendLine($"- **{assessment.Project}** ({assessment.Dictamen}): {assessment.Evidence}{refs}");
                }
                sb.AppendLine();
            }
        }

        return sb.ToString();
    }

    public static string BuildCsv(IReadOnlyList<ManualReview> reviews)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Estado,TamanoBytes,Tamano,DictamenIA,Ruta,Nota");
        foreach (var review in reviews)
        {
            sb.Append(EscapeCsv(review.State)).Append(',')
              .Append(review.File.SizeBytes).Append(',')
              .Append(EscapeCsv(review.File.SizeDisplay)).Append(',')
              .Append(EscapeCsv(review.ProjectVerdict)).Append(',')
              .Append(EscapeCsv(review.Path)).Append(',')
              .AppendLine(EscapeCsv(review.Note));
        }
        return sb.ToString();
    }

    public static void WriteUtf8File(string path, string content)
    {
        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private static string EscapeMarkdown(string? text) =>
        (text ?? "").Replace("|", "\\|").Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');

    private static string EscapeCsv(string? value)
    {
        var text = value ?? "";
        if (text.IndexOfAny([',', '"', '\r', '\n']) < 0)
            return text;
        return $"\"{text.Replace("\"", "\"\"")}\"";
    }
}
