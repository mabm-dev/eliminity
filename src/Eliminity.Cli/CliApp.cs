using System.Globalization;
using System.IO;
using System.Text.Json;
using Eliminity.Models;
using Eliminity.Services;

namespace Eliminity.Cli;

internal static class CliApp
{
    private const string CliVersion = "0.5.0";

    private static readonly JsonSerializerOptions CompactJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false
    };

    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true
    };

    public static async Task<int> RunAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        TextReader? stdin = null,
        CancellationToken cancellationToken = default)
    {
        var pretty = args.Any(a => a == "--pretty");
        var filteredArgs = args.Where(a => a != "--pretty").ToArray();
        var options = pretty ? PrettyJson : CompactJson;

        if (filteredArgs.Length == 0 || filteredArgs[0] is "help" or "-h" or "--help")
        {
            WriteJson(stdout, options, BuildHelpPayload());
            return 0;
        }
        if (filteredArgs[0] is "--version" or "-v" or "version")
        {
            WriteJson(stdout, options, new { tool = "eliminity-cli", version = CliVersion, machine = Environment.MachineName });
            return 0;
        }

        var command = filteredArgs[0].ToLowerInvariant();
        var rest = filteredArgs[1..];

        try
        {
            object payload = command switch
            {
                "drives" => RunDrives(),
                "apps" => RunApps(rest),
                "scan" => await RunScanAsync(rest, forceDuplicates: false, cancellationToken),
                "duplicates" => await RunScanAsync(rest, forceDuplicates: true, cancellationToken),
                "inspect" => RunInspect(rest, cancellationToken),
                "compare" => RunCompare(rest, cancellationToken),
                "assess" => RunAssess(rest, stdin),
                _ => throw new UsageException($"Comando desconocido: '{command}'. Usa 'help' para ver los comandos disponibles.")
            };

            WriteJson(stdout, options, payload);
            return 0;
        }
        catch (UsageException ex)
        {
            WriteJson(stderr, options, new { error = ex.Message, code = "usage_error" });
            return 2;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or ArgumentException or NotSupportedException or FormatException)
        {
            WriteJson(stderr, options, new { error = ex.Message, code = "error" });
            return 1;
        }
    }

    private static object BuildHelpPayload() => new
    {
        tool = "eliminity-cli",
        version = CliVersion,
        read_only = true,
        commands = new object[]
        {
            new { name = "drives", usage = "eliminity-cli drives [--pretty]" },
            new { name = "apps", usage = "eliminity-cli apps [--drive C:\\] [--search texto] [--limit 100]" },
            new { name = "scan", usage = "eliminity-cli scan <ruta> [--out informe.eliminity] [--duplicates] [--min-mib 100] [--old-min-mib 10] [--top-folders 20] [--top-findings 50] [--max-issues 50]" },
            new { name = "duplicates", usage = "eliminity-cli duplicates <subcarpeta> [--min-mib 100] [--out informe.eliminity] [--max-groups 100]" },
            new { name = "inspect", usage = "eliminity-cli inspect <informe.eliminity> [--folder ruta] [--name texto] [--ext .mp4] [--min-mib 0] [--before YYYY-MM-DD] [--limit 50] [--top-folders 20] [--duplicates]" },
            new { name = "compare", usage = "eliminity-cli compare <antes.eliminity> <despues.eliminity> [--direct] [--folder ruta] [--limit 50]" },
            new { name = "assess", usage = "eliminity-cli assess <informe.eliminity> (--file valoraciones.json | --stdin)" }
        }
    };

    private static object RunDrives()
    {
        var drives = DriveInventoryService.GetAvailableDrives();
        return new
        {
            machine = Environment.MachineName,
            drives = drives.Select(d => new
            {
                root = d.RootPath,
                label = d.Label,
                kind = d.Kind,
                total_bytes = d.TotalBytes,
                free_bytes = d.FreeBytes,
                used_bytes = d.UsedBytes,
                total_display = d.TotalDisplay,
                free_display = d.FreeDisplay
            }).ToArray()
        };
    }

    private static object RunApps(string[] args)
    {
        var parsed = ParseOptions(args, ["drive", "search", "limit"], []);
        var drive = parsed.GetString("drive");
        var search = parsed.GetString("search")?.Trim() ?? "";
        var limit = parsed.GetInt("limit", 200, min: 1, max: 5000);

        var apps = InstalledAppsService.GetInstalledApps();
        InstalledAppsService.UpdateSelectedDriveStatus(apps, drive);

        var filtered = apps.Where(app =>
        {
            if (!string.IsNullOrWhiteSpace(drive) && app.OnSelectedDrive != "Sí")
                return false;
            if (search.Length > 0 &&
                !app.Name.Contains(search, StringComparison.OrdinalIgnoreCase) &&
                !app.Publisher.Contains(search, StringComparison.OrdinalIgnoreCase) &&
                !app.InstallLocation.Contains(search, StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }).ToArray();

        return new
        {
            machine = Environment.MachineName,
            drive_filter = drive,
            total_installed = apps.Length,
            matched = filtered.Length,
            apps = filtered.Take(limit).Select(a => new
            {
                name = a.Name,
                version = a.Version,
                publisher = a.Publisher,
                estimated_bytes = a.EstimatedBytes,
                size_display = a.SizeDisplay,
                on_selected_drive = a.OnSelectedDrive,
                usage_status = a.UsageStatus,
                install_date = a.InstallDate,
                install_location = a.InstallLocation
            }).ToArray()
        };
    }

    private static async Task<object> RunScanAsync(string[] args, bool forceDuplicates, CancellationToken cancellationToken)
    {
        var parsed = ParseOptions(
            args,
            ["out", "min-mib", "old-min-mib", "top-folders", "top-findings", "max-groups", "max-issues"],
            ["duplicates"]);

        if (parsed.Positionals.Count != 1)
            throw new UsageException(forceDuplicates
                ? "Uso: eliminity-cli duplicates <subcarpeta> [--min-mib 100] [--out informe.eliminity]"
                : "Uso: eliminity-cli scan <ruta> [--out informe.eliminity] [--duplicates] [--min-mib 100]");

        var target = parsed.Positionals[0].Trim();
        if (!Directory.Exists(target))
            throw new DirectoryNotFoundException($"La carpeta indicada no existe o no está disponible: {target}");

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        var inspectDuplicates = forceDuplicates || parsed.HasFlag("duplicates");
        var minDuplicateMiB = parsed.GetDouble("min-mib", DirectoryScanner.DefaultDuplicateMiB, min: 0);
        var minDuplicateBytes = (long)Math.Ceiling(minDuplicateMiB * 1048576d);
        var oldMinMiB = parsed.GetDouble("old-min-mib", DirectoryScanner.DefaultOldFileMinimumBytes / 1048576d, min: 0);
        var oldMinBytes = (long)Math.Ceiling(oldMinMiB * 1048576d);
        var topFoldersLimit = parsed.GetInt("top-folders", 20, min: 1, max: 500);
        var topFindingsLimit = parsed.GetInt("top-findings", 50, min: 0, max: 2000);
        var maxGroups = parsed.GetInt("max-groups", 100, min: 0, max: 2000);
        var maxIssues = parsed.GetInt("max-issues", 50, min: 0, max: 2000);
        var outPath = parsed.GetString("out");

        if (inspectDuplicates && DirectoryScanner.IsAtDriveRoot(root))
            throw new ArgumentException("Elige una subcarpeta para buscar duplicados.");

        var scanDate = DateTimeOffset.Now;
        var machineName = Environment.MachineName;
        var volumeLabel = DriveInventoryService.GetVolumeLabel(root);
        var index = new ScanIndex(root);
        var findings = new List<AnalysisItem>();
        var issues = new List<ScanIssue>();
        ScanProgress? finalProgress = null;
        var isPartial = false;

        var scanner = new DirectoryScanner();
        try
        {
            await scanner.ScanAsync(
                root,
                inspectDuplicates,
                progress: null,
                findings.Add,
                cancellationToken,
                index,
                minDuplicateBytes,
                issues.Add,
                p => finalProgress = p,
                oldMinBytes);
        }
        catch (OperationCanceledException)
        {
            isPartial = true;
        }

        var filesVisited = finalProgress?.FilesVisited ?? 0;
        var bytesVisited = finalProgress?.BytesVisited ?? 0;
        var skipped = finalProgress?.Skipped ?? 0;

        string? savedReportPath = null;
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            savedReportPath = Path.GetFullPath(outPath);
            var view = new ScanReportView(root, "", 0, null, ExplorerSelected: false, DuplicatesSelected: forceDuplicates);
            var reportData = new ScanReportData(
                scanDate, isPartial, filesVisited, bytesVisited, skipped,
                findings.ToArray(), [], [], view,
                ProjectReviews: [], ManualReviews: [], Issues: issues.ToArray(),
                MachineName: machineName, VolumeLabel: volumeLabel);
            ScanReportStore.Save(savedReportPath, index, reportData);
        }

        var duplicateGroups = DuplicateGroupBuilder.Build(findings, index);
        var (confirmedRecoverable, unconfirmedGroups) = SummarizeRecoverable(duplicateGroups);

        var issueCounts = issues
            .GroupBy(i => i.Kind.ToString())
            .ToDictionary(g => g.Key, g => g.Count());

        if (forceDuplicates)
        {
            return new
            {
                machine = machineName,
                volume_label = volumeLabel,
                root,
                scan_date = scanDate,
                partial = isPartial,
                files_visited = filesVisited,
                bytes_visited = bytesVisited,
                bytes_display = ByteSizeFormatter.Format(bytesVisited),
                skipped,
                report_path = savedReportPath,
                minimum_duplicate_mib = minDuplicateMiB,
                duplicate_group_count = duplicateGroups.Length,
                estimated_recoverable_bytes = confirmedRecoverable,
                estimated_recoverable_display = ByteSizeFormatter.Format(confirmedRecoverable),
                unconfirmed_duplicate_groups = unconfirmedGroups,
                duplicate_groups = duplicateGroups.Take(maxGroups).Select(SerializeDuplicateGroup).ToArray(),
                issue_counts = issueCounts,
                issues_sample = issues.Take(maxIssues).Select(SerializeIssue).ToArray()
            };
        }

        var topFolders = index.GetChildren(root).Take(topFoldersLimit).Select(f => new
        {
            name = f.Name,
            path = f.Path,
            size_bytes = f.SizeBytes,
            size_display = f.SizeDisplay
        }).ToArray();

        var topFindings = findings
            .OrderByDescending(f => f.SizeBytes)
            .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .Take(topFindingsLimit)
            .Select(SerializeFinding)
            .ToArray();

        return new
        {
            machine = machineName,
            volume_label = volumeLabel,
            root,
            scan_date = scanDate,
            partial = isPartial,
            files_visited = filesVisited,
            bytes_visited = bytesVisited,
            bytes_display = ByteSizeFormatter.Format(bytesVisited),
            findings_count = findings.Count,
            skipped,
            report_path = savedReportPath,
            top_folders = topFolders,
            top_findings = topFindings,
            duplicate_group_count = duplicateGroups.Length,
            estimated_recoverable_bytes = confirmedRecoverable,
            estimated_recoverable_display = ByteSizeFormatter.Format(confirmedRecoverable),
            duplicate_groups = duplicateGroups.Take(maxGroups).Select(SerializeDuplicateGroup).ToArray(),
            issue_counts = issueCounts,
            issues_sample = issues.Take(maxIssues).Select(SerializeIssue).ToArray()
        };
    }

    private static object RunInspect(string[] args, CancellationToken cancellationToken)
    {
        var parsed = ParseOptions(
            args,
            ["folder", "name", "ext", "min-mib", "before", "limit", "top-folders"],
            ["duplicates"]);

        if (parsed.Positionals.Count != 1)
            throw new UsageException("Uso: eliminity-cli inspect <informe.eliminity> [--folder ruta] [--name texto] [--ext .mp4] [--min-mib 0] [--before YYYY-MM-DD] [--limit 50] [--duplicates]");

        var reportPath = Path.GetFullPath(parsed.Positionals[0]);
        var (index, data) = ScanReportStore.Open(reportPath);

        var folder = parsed.GetString("folder");
        var targetFolder = string.IsNullOrWhiteSpace(folder)
            ? index.Root
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (!index.ContainsFolder(targetFolder))
            throw new InvalidDataException($"La carpeta '{targetFolder}' no existe dentro del informe (raíz: '{index.Root}').");

        var name = parsed.GetString("name") ?? "";
        var rawExt = (parsed.GetString("ext") ?? "").Trim().TrimStart('.');
        var ext = rawExt.Length == 0 ? "" : "." + rawExt;
        var minMiB = parsed.GetDouble("min-mib", 0, min: 0);
        DateTime? before = null;
        if (parsed.GetString("before") is { Length: > 0 } beforeStr)
        {
            if (!DateTime.TryParse(beforeStr, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
                throw new UsageException($"Fecha no válida para --before: '{beforeStr}'. Usa formato YYYY-MM-DD.");
            before = parsedDate;
        }
        var limit = parsed.GetInt("limit", 50, min: 1, max: 2000);
        var topFoldersLimit = parsed.GetInt("top-folders", 20, min: 0, max: 500);
        var includeDuplicates = parsed.HasFlag("duplicates");

        var search = index.Search(targetFolder, ext, minMiB, before, cancellationToken, name);
        var reviewsById = (data.ProjectReviews ?? data.Reviews.Values.ToArray())
            .GroupBy(r => r.ElementId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.Dictamen == "necesario").ThenByDescending(r => r.ReviewedAt).First(),
                StringComparer.OrdinalIgnoreCase);
        var manualById = (data.ManualReviews ?? []).ToDictionary(m => m.File.ElementId, StringComparer.OrdinalIgnoreCase);

        foreach (var file in search.Files)
        {
            if (manualById.TryGetValue(file.ElementId, out var manual))
                file.ManualStatus = manual.Status;
            if (reviewsById.TryGetValue(file.ElementId, out var review))
            {
                file.ReviewStatus = review.Dictamen == "necesario" ? "Conservar" : review.Dictamen;
                file.Evidence = review.Evidence;
            }
        }

        var duplicateGroups = includeDuplicates ? DuplicateGroupBuilder.Build(data.Findings, index) : [];
        var (confirmedRecoverable, unconfirmedGroups) = SummarizeRecoverable(duplicateGroups);

        return new
        {
            report_path = reportPath,
            machine = data.MachineName,
            volume_label = data.VolumeLabel,
            root = index.Root,
            folder = targetFolder,
            scan_date = data.ScanDate,
            partial = data.IsPartial,
            files_visited = data.FilesVisited,
            bytes_visited = data.BytesVisited,
            bytes_display = ByteSizeFormatter.Format(data.BytesVisited),
            skipped = data.Skipped,
            subfolders = index.GetChildren(targetFolder).Take(topFoldersLimit).Select(f => new
            {
                name = f.Name,
                path = f.Path,
                size_bytes = f.SizeBytes,
                size_display = f.SizeDisplay
            }).ToArray(),
            matched_files = search.Matches,
            files = search.Files.Take(limit).Select(SerializeFinding).ToArray(),
            duplicate_groups = includeDuplicates ? duplicateGroups.Take(limit).Select(SerializeDuplicateGroup).ToArray() : null,
            estimated_recoverable_bytes = includeDuplicates ? (long?)confirmedRecoverable : null,
            unconfirmed_duplicate_groups = includeDuplicates ? (int?)unconfirmedGroups : null,
            manual_reviews_count = data.ManualReviews?.Length ?? 0,
            project_reviews_count = (data.ProjectReviews ?? data.Reviews.Values.ToArray()).Length
        };
    }

    private static object RunCompare(string[] args, CancellationToken cancellationToken)
    {
        var parsed = ParseOptions(args, ["folder", "limit"], ["direct"]);
        if (parsed.Positionals.Count != 2)
            throw new UsageException("Uso: eliminity-cli compare <antes.eliminity> <despues.eliminity> [--direct] [--folder ruta] [--limit 50]");

        var firstPath = Path.GetFullPath(parsed.Positionals[0]);
        var secondPath = Path.GetFullPath(parsed.Positionals[1]);
        var direct = parsed.HasFlag("direct");
        var limit = parsed.GetInt("limit", 50, min: 1, max: 2000);

        var comparison = new ScanComparison(ScanReportStore.Open(firstPath), ScanReportStore.Open(secondPath));
        var folderScope = parsed.GetString("folder") is { Length: > 0 } rawFolder
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawFolder))
            : comparison.Root;

        var folders = comparison.CompareFolders(directChangesOnly: direct);
        var files = comparison.CompareFiles(folderScope, cancellationToken);

        return new
        {
            root = comparison.Root,
            folder_scope = folderScope,
            direct_changes_only = direct,
            has_incomplete_coverage = comparison.HasIncompleteCoverage,
            before = new
            {
                scan_date = comparison.Before.ScanDate,
                machine = comparison.Before.MachineName,
                partial = comparison.Before.IsPartial,
                skipped = comparison.Before.Skipped
            },
            after = new
            {
                scan_date = comparison.After.ScanDate,
                machine = comparison.After.MachineName,
                partial = comparison.After.IsPartial,
                skipped = comparison.After.Skipped
            },
            folders_changed_total = folders.Count,
            folders = folders.Rows.Take(limit).Select(SerializeSizeChange).ToArray(),
            files_changed_total = files.Count,
            files = files.Rows.Take(limit).Select(SerializeSizeChange).ToArray()
        };
    }

    private static object RunAssess(string[] args, TextReader? stdin)
    {
        var parsed = ParseOptions(args, ["file"], ["stdin"]);
        if (parsed.Positionals.Count != 1)
            throw new UsageException("Uso: eliminity-cli assess <informe.eliminity> (--file valoraciones.json | --stdin)");

        var reportPath = Path.GetFullPath(parsed.Positionals[0]);
        var filePath = parsed.GetString("file");
        var useStdin = parsed.HasFlag("stdin");

        if (string.IsNullOrWhiteSpace(filePath) == !useStdin)
            throw new UsageException("Indica exactamente una fuente: --file <archivo.json> o --stdin.");

        var rawJson = useStdin
            ? (stdin ?? Console.In).ReadToEnd()
            : File.ReadAllText(Path.GetFullPath(filePath!));

        var result = ReportAssessmentUpdater.ApplyToFile(reportPath, rawJson);
        return new
        {
            report_path = reportPath,
            applied_assessments = result.AppliedAssessments,
            updated_manual_reviews = result.UpdatedManualReviews,
            updated_paths = result.UpdatedPaths
        };
    }

    private static (long ConfirmedBytes, int UnconfirmedGroups) SummarizeRecoverable(DuplicateGroup[] groups)
    {
        long total = 0;
        var unconfirmed = 0;
        foreach (var group in groups)
        {
            if (group.RecoverableBytes is { } bytes)
                total += bytes;
            else
                unconfirmed++;
        }
        return (total, unconfirmed);
    }

    private static object SerializeFinding(AnalysisItem item) => new
    {
        element_id = item.ElementId,
        path = item.Path,
        size_bytes = item.SizeBytes,
        size_display = item.SizeDisplay,
        last_write_time = item.LastWriteTime,
        finding = item.Finding,
        review_status = item.ReviewStatus,
        manual_status = item.ManualStatusDisplay,
        evidence = item.Evidence,
        duplicate_of = item.DuplicateOf,
        physical_file = item.PhysicalFile is null ? null : new
        {
            id = item.PhysicalFile.Id,
            link_count = item.PhysicalFile.LinkCount
        }
    };

    private static object SerializeDuplicateGroup(DuplicateGroup group) => new
    {
        name = group.ShortName,
        primary_path = group.Name,
        copy_count = group.CopyCount,
        file_size_bytes = group.FileSizeBytes,
        file_size_display = group.FileSizeDisplay,
        recoverable_bytes = group.RecoverableBytes,
        recoverable_display = group.RecoverableDisplay,
        copies = group.Copies.Select(SerializeFinding).ToArray()
    };

    private static object SerializeIssue(ScanIssue issue) => new
    {
        path = issue.Path,
        kind = issue.Kind.ToString(),
        state = issue.State,
        reason = issue.Reason,
        stage = issue.Stage,
        includes_subfolders = issue.IncludesSubfolders
    };

    private static object SerializeSizeChange(SizeChange change) => new
    {
        path = change.Path,
        before_bytes = change.Before,
        after_bytes = change.After,
        delta_bytes = change.Delta,
        before_display = change.BeforeDisplay,
        after_display = change.AfterDisplay,
        delta_display = change.DeltaDisplay,
        status = change.Status
    };

    private static void WriteJson(TextWriter writer, JsonSerializerOptions options, object value) =>
        writer.WriteLine(JsonSerializer.Serialize(value, options));

    private static ParsedArgs ParseOptions(string[] args, string[] valueOptions, string[] flagOptions)
    {
        var valueSet = new HashSet<string>(valueOptions, StringComparer.OrdinalIgnoreCase);
        var flagSet = new HashSet<string>(flagOptions, StringComparer.OrdinalIgnoreCase);
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var positionals = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            var token = args[i];
            if (token.StartsWith("--", StringComparison.Ordinal))
            {
                var eq = token.IndexOf('=');
                var name = eq >= 0 ? token[2..eq] : token[2..];
                if (flagSet.Contains(name))
                {
                    if (eq >= 0)
                        throw new UsageException($"La opción '--{name}' no admite valor.");
                    flags.Add(name);
                }
                else if (valueSet.Contains(name))
                {
                    if (eq >= 0)
                    {
                        values[name] = token[(eq + 1)..];
                    }
                    else
                    {
                        if (i + 1 >= args.Length)
                            throw new UsageException($"Falta el valor para '--{name}'.");
                        values[name] = args[++i];
                    }
                }
                else
                {
                    throw new UsageException($"Opción desconocida: '--{name}'.");
                }
            }
            else
            {
                positionals.Add(token);
            }
        }

        return new ParsedArgs(positionals, values, flags);
    }

    private sealed class UsageException(string message) : Exception(message);

    private sealed class ParsedArgs(
        List<string> positionals,
        Dictionary<string, string> values,
        HashSet<string> flags)
    {
        public List<string> Positionals => positionals;
        public bool HasFlag(string name) => flags.Contains(name);
        public string? GetString(string name) => values.TryGetValue(name, out var value) ? value : null;

        public int GetInt(string name, int fallback, int min, int max)
        {
            if (!values.TryGetValue(name, out var raw))
                return fallback;
            if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ||
                parsed < min || parsed > max)
                throw new UsageException($"Valor no válido para '--{name}': '{raw}' (rango {min}..{max}).");
            return parsed;
        }

        public double GetDouble(string name, double fallback, double min)
        {
            if (!values.TryGetValue(name, out var raw))
                return fallback;
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ||
                !double.IsFinite(parsed) || parsed < min)
                throw new UsageException($"Valor no válido para '--{name}': '{raw}'.");
            return parsed;
        }
    }
}
