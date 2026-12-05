using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Eliminity.Models;

namespace Eliminity.Services;

public sealed class ProjectConsultationService
{
    private static readonly JsonSerializerOptions SerializerOptions = new() { PropertyNameCaseInsensitive = true };

    public (PendingQuery Query, string PromptText) CreateQuery(
        string project, IReadOnlyList<AnalysisItem> items, string? machineName = null)
    {
        var query = new PendingQuery(Guid.NewGuid().ToString("N"), project, items);
        var text = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(machineName))
            text.AppendLine($"Equipo: {machineName}");
        text.AppendLine($"Proyecto: {project}");
        text.AppendLine($"Consulta ID: {query.QueryId}");
        text.AppendLine("Revisa si este proyecto depende de cada elemento. Busca referencias en configuraciones, workflows, scripts y dependencias; no modifiques el proyecto.");
        foreach (var item in items)
            text.AppendLine($"- ID: {item.ElementId}\n  Ruta: {item.Path}\n  Tamaño: {item.SizeDisplay}\n  Motivo: {item.Finding}");
        text.AppendLine(items.Count > 1
            ? "Devuelve un array JSON con un objeto por elemento (o un objeto JSON por elemento): [{\"version\":1,\"consulta_id\":\"...\",\"elemento_id\":\"...\",\"proyecto\":\"...\",\"dictamen\":\"necesario|posible dependencia|sin referencias encontradas|indeterminado\",\"evidencia\":\"...\",\"referencias\":[\"...\"]}]"
            : "Devuelve un JSON con este formato: {\"version\":1,\"consulta_id\":\"...\",\"elemento_id\":\"...\",\"proyecto\":\"...\",\"dictamen\":\"necesario|posible dependencia|sin referencias encontradas|indeterminado\",\"evidencia\":\"...\",\"referencias\":[\"...\"]}");
        return (query, text.ToString());
    }

    public ImportedAssessment Import(string rawText, IReadOnlyDictionary<string, PendingQuery> pending)
    {
        var items = ImportMany(rawText, pending);
        return items.Count == 1
            ? items[0]
            : throw new JsonException("Se esperaba una única respuesta JSON.");
    }

    public IReadOnlyList<ImportedAssessment> ImportMany(string rawText, IReadOnlyDictionary<string, PendingQuery> pending)
    {
        var json = StripCodeFence(rawText);
        if (json.Length == 0)
            throw new JsonException("No se encontró una respuesta JSON.");

        using var document = JsonDocument.Parse(json);
        List<ImportedAssessment> parsed;
        if (document.RootElement.ValueKind == JsonValueKind.Array)
        {
            parsed = document.RootElement.Deserialize<List<ImportedAssessment>>(SerializerOptions)
                ?? throw new JsonException("No se encontró una lista de respuestas JSON válida.");
            if (parsed.Count == 0)
                throw new JsonException("La lista de respuestas JSON está vacía.");
        }
        else if (document.RootElement.ValueKind == JsonValueKind.Object)
        {
            var single = document.RootElement.Deserialize<ImportedAssessment>(SerializerOptions)
                ?? throw new JsonException("No se encontró una respuesta JSON.");
            parsed = [single];
        }
        else
        {
            throw new JsonException("La respuesta debe ser un objeto JSON o un array de objetos JSON.");
        }

        foreach (var response in parsed)
            ValidateAndNormalize(response, pending);

        return parsed;
    }

    private static void ValidateAndNormalize(ImportedAssessment response, IReadOnlyDictionary<string, PendingQuery> pending)
    {
        if (response is null)
            throw new JsonException("La lista contiene una entrada vacía.");
        response.QueryId = response.QueryId?.Trim() ?? "";
        response.ElementId = response.ElementId?.Trim() ?? "";
        response.Project = response.Project?.Trim() ?? "";
        response.Dictamen = response.Dictamen?.Trim().ToLowerInvariant() ?? "";
        response.Evidence = response.Evidence?.Trim() ?? "";
        response.References ??= [];

        if (response.Version != 1 || string.IsNullOrWhiteSpace(response.QueryId) || string.IsNullOrWhiteSpace(response.ElementId))
            throw new JsonException("Faltan version, consulta_id o elemento_id.");
        if (!pending.TryGetValue(response.QueryId, out var query))
            throw new JsonException("La consulta no pertenece a esta sesión.");
        if (!string.Equals(query.Project, response.Project, StringComparison.OrdinalIgnoreCase))
            throw new JsonException("El proyecto no coincide con la consulta.");
        if (!query.Items.Any(item => item.ElementId == response.ElementId))
            throw new JsonException("El elemento no pertenece a esta consulta.");
        if (response.Dictamen is not ("necesario" or "posible dependencia" or "sin referencias encontradas" or "indeterminado"))
            throw new JsonException("El dictamen no es válido.");
        response.Project = query.Project;
    }

    private static string StripCodeFence(string input)
    {
        var text = input.Trim();
        if (!text.StartsWith("```", StringComparison.Ordinal))
            return text;
        var firstNewLine = text.IndexOf('\n');
        if (firstNewLine < 0)
            return text;
        var closingFence = text.LastIndexOf("```", StringComparison.Ordinal);
        if (closingFence <= firstNewLine)
            return text;
        return text[(firstNewLine + 1)..closingFence].Trim();
    }
}

public sealed class ImportedAssessment
{
    public DateTimeOffset? ReviewedAt { get; set; }
    public int Version { get; set; }
    [JsonPropertyName("consulta_id")]
    public string QueryId { get; set; } = "";
    [JsonPropertyName("elemento_id")]
    public string ElementId { get; set; } = "";
    [JsonPropertyName("proyecto")]
    public string Project { get; set; } = "";
    public string Dictamen { get; set; } = "";
    [JsonPropertyName("evidencia")]
    public string Evidence { get; set; } = "";
    [JsonPropertyName("referencias")]
    public List<string> References { get; set; } = [];
}
