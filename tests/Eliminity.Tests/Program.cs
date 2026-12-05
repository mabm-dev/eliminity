using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Eliminity.Cli;
using Eliminity.Models;
using Eliminity.Services;

var passed = 0;
var failed = 0;

async Task RunAsync(string name, Func<Task> test)
{
    try
    {
        await test();
        passed++;
        Console.WriteLine($"[PASS] {name}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.WriteLine($"[FAIL] {name}: {ex.Message}");
    }
}

void Assert(bool condition, string message)
{
    if (!condition)
        throw new Exception(message);
}

void AssertThrows<TException>(Action action, string message) where TException : Exception
{
    try
    {
        action();
    }
    catch (TException)
    {
        return;
    }
    throw new Exception($"Expected {typeof(TException).Name}: {message}");
}

string CreateTempDir()
{
    var dir = Path.Combine(Path.GetTempPath(), $"eliminity-test-{Guid.NewGuid():N}");
    Directory.CreateDirectory(dir);
    return dir;
}

await RunAsync("ByteSizeFormatter formats B, KB, MB, GB", () =>
{
    Assert(ByteSizeFormatter.Format(512).EndsWith("B"), "Bytes format");
    Assert(ByteSizeFormatter.Format(2048).Contains("KB"), "KB format");
    Assert(ByteSizeFormatter.Format(5L * 1024 * 1024).Contains("MB"), "MB format");
    Assert(ByteSizeFormatter.Format(3L * 1024 * 1024 * 1024).Contains("GB"), "GB format");
    return Task.CompletedTask;
});

await RunAsync("AnalysisItem raises INotifyPropertyChanged and roundtrips JSON", () =>
{
    var item = new AnalysisItem(@"C:\Sample\file.bin", 12345, new DateTime(2025, 1, 1), "Archivo grande")
    {
        PhysicalFile = new PhysicalFile("VOL:1", 2)
    };
    var changedProps = new List<string>();
    item.PropertyChanged += (_, args) => changedProps.Add(args.PropertyName ?? "");

    item.ReviewStatus = "Conservar";
    item.ManualStatus = ManualReviewStatus.Keep;

    Assert(changedProps.Contains(nameof(AnalysisItem.ReviewStatus)), "ReviewStatus did not notify");
    Assert(changedProps.Contains(nameof(AnalysisItem.ManualStatus)), "ManualStatus did not notify");
    Assert(changedProps.Contains(nameof(AnalysisItem.ManualStatusDisplay)), "ManualStatusDisplay did not notify");

    var json = JsonSerializer.Serialize(item);
    var loaded = JsonSerializer.Deserialize<AnalysisItem>(json);
    Assert(loaded is not null && loaded.Path == item.Path && loaded.ElementId == item.ElementId &&
        loaded.ReviewStatus == "Conservar" && loaded.ManualStatus == ManualReviewStatus.Keep &&
        loaded.PhysicalFile?.LinkCount == 2, "JSON roundtrip mismatch");
    return Task.CompletedTask;
});

await RunAsync("ScanIndex aggregates sizes, searches with name/ext/size/date, and roundtrips binary", () =>
{
    var root = @"C:\SampleRoot";
    var subA = Path.Combine(root, "SubA");
    var subB = Path.Combine(root, "SubB");
    var index = new ScanIndex(root);
    index.AddFolder(subA, root);
    index.AddFolder(subB, root);
    index.AddFile(subA, "portrait_model.safetensors", 10L * 1024 * 1024, new DateTime(2023, 1, 10));
    index.AddFile(subA, "notes.txt", 1024, new DateTime(2026, 1, 10));
    index.AddFile(subB, "video_backup.mp4", 50L * 1024 * 1024, new DateTime(2022, 5, 1));
    index.Complete();

    Assert(index.GetFolderSize(root) == 60L * 1024 * 1024 + 1024, "Root size mismatch");
    Assert(index.GetDirectFolderSize(root) == 0, "Root direct size should be 0");
    Assert(index.GetDirectFolderSize(subA) == 10L * 1024 * 1024 + 1024, "SubA direct size mismatch");
    Assert(index.GetChildren(root).First().Name == "SubB", "Largest folder should be first");

    var byName = index.Search(root, "", 0, null, CancellationToken.None, "portrait");
    Assert(byName.Matches == 1 && byName.Files[0].Path.EndsWith("portrait_model.safetensors"), "Name filter failed");

    var byExt = index.Search(root, ".mp4", 20, new DateTime(2024, 1, 1), CancellationToken.None);
    Assert(byExt.Matches == 1 && byExt.Files[0].Path.EndsWith("video_backup.mp4"), "Combined filter failed");

    using var ms = new MemoryStream();
    using (var writer = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
        index.WriteTo(writer);
    ms.Position = 0;
    using var reader = new BinaryReader(ms, System.Text.Encoding.UTF8, leaveOpen: true);
    var loaded = ScanIndex.ReadFrom(reader);
    Assert(loaded.GetFolderSize(root) == index.GetFolderSize(root), "Roundtrip size mismatch");
    return Task.CompletedTask;
});

await RunAsync("DirectoryScanner detects duplicates, rejects same-size diffs, respects hardlinks and cloud-only files", async () =>
{
    var temp = CreateTempDir();
    try
    {
        var dirA = Path.Combine(temp, "ProyectoA");
        var dirB = Path.Combine(temp, "ProyectoB");
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirB);

        var payload = new byte[80 * 1024];
        new Random(42).NextBytes(payload);

        var dup1 = Path.Combine(dirA, "model.bin");
        var dup2 = Path.Combine(dirB, "model_copy.bin");
        var diffHead = Path.Combine(dirB, "diff_head.bin");
        var diffMiddle = Path.Combine(dirB, "diff_middle.bin");
        var oldSmall = Path.Combine(dirA, "tiny_old.txt");
        var offlineFile = Path.Combine(dirA, "cloud_placeholder.bin");

        await File.WriteAllBytesAsync(dup1, payload);
        await File.WriteAllBytesAsync(dup2, payload);

        var headBytes = (byte[])payload.Clone();
        headBytes[0] ^= 0xFF;
        await File.WriteAllBytesAsync(diffHead, headBytes);

        var midBytes = (byte[])payload.Clone();
        midBytes[40 * 1024] ^= 0xFF;
        await File.WriteAllBytesAsync(diffMiddle, midBytes);

        await File.WriteAllTextAsync(oldSmall, "small old file");
        File.SetLastWriteTime(oldSmall, DateTime.Now.AddYears(-5));

        await File.WriteAllBytesAsync(offlineFile, payload);
        File.SetAttributes(offlineFile, File.GetAttributes(offlineFile) | FileAttributes.Offline);

        var hardlinkPath = Path.Combine(dirB, "model_hardlink.bin");
        var createdHardlink = NativeMethods.CreateHardLink(hardlinkPath, dup1, IntPtr.Zero);

        var index = new ScanIndex(temp);
        var findings = new List<AnalysisItem>();
        var issues = new List<ScanIssue>();
        ScanProgress? finalProgress = null;

        var scanner = new DirectoryScanner();
        var returned = await scanner.ScanAsync(
            temp,
            inspectDuplicates: true,
            progress: null,
            findings.Add,
            CancellationToken.None,
            index,
            minimumDuplicateBytes: 1024,
            issues.Add,
            p => finalProgress = p,
            oldFileMinimumBytes: DirectoryScanner.DefaultOldFileMinimumBytes);

        Assert(finalProgress is not null, "Final progress callback was not invoked");
        Assert(returned.FilesVisited == (createdHardlink ? 6 : 5), $"Unexpected FilesVisited: {returned.FilesVisited}");
        Assert(issues.Any(i => i.Kind == ScanIssueKind.CloudOnly && i.Path == offlineFile), "Offline/cloud file should be skipped as CloudOnly");
        Assert(findings.All(f => !f.Path.EndsWith("tiny_old.txt")), "Tiny old file should not be flagged");
        Assert(findings.All(f => !f.Path.EndsWith("diff_head.bin")), "diff_head should not be flagged as duplicate");
        Assert(findings.All(f => !f.Path.EndsWith("diff_middle.bin")), "diff_middle should not be flagged as duplicate");

        var dups = findings.Where(f => f.DuplicateOf is not null).ToArray();
        var expectedDupCount = createdHardlink ? 3 : 2;
        Assert(dups.Length == expectedDupCount, $"Expected {expectedDupCount} duplicate entries, got {dups.Length}");

        if (createdHardlink)
        {
            var group = new DuplicateGroup(dups[0].DuplicateOf!, dups);
            Assert(group.EstimatedRecoverableBytes() == payload.Length,
                $"Expected {payload.Length} recoverable bytes, got {group.EstimatedRecoverableBytes()}");
        }

        // Verify FindDuplicatesFromIndexAsync directly on the already-built index
        var indexDups = new List<AnalysisItem>();
        var foundFromIndex = await scanner.FindDuplicatesFromIndexAsync(
            index, temp, 1024, null, indexDups.Add, null, CancellationToken.None);
        Assert(foundFromIndex == expectedDupCount && indexDups.Count == expectedDupCount,
            $"FindDuplicatesFromIndexAsync expected {expectedDupCount}, got {foundFromIndex}");
    }
    finally
    {
        foreach (var file in Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(temp, recursive: true);
    }
});

await RunAsync("DirectoryScanner cancellation records Pending issues and releases file handles", async () =>
{
    var temp = CreateTempDir();
    try
    {
        for (var i = 0; i < 10; i++)
        {
            var sub = Path.Combine(temp, $"Folder{i}");
            Directory.CreateDirectory(sub);
            await File.WriteAllBytesAsync(Path.Combine(sub, "data.bin"), new byte[1024]);
        }

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var issues = new List<ScanIssue>();
        ScanProgress? finalProgress = null;
        var cancelled = false;
        try
        {
            await new DirectoryScanner().ScanAsync(
                temp, true, null, _ => { }, cts.Token, new ScanIndex(temp), 1024, issues.Add, p => finalProgress = p);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }

        Assert(cancelled, "Expected OperationCanceledException");
        Assert(finalProgress is not null, "Final progress should still be delivered on cancel");
        Assert(issues.Any(i => i.Kind == ScanIssueKind.Pending && !i.DuplicateCheck), "Expected traversal pending issue");
        Assert(issues.Any(i => i.Kind == ScanIssueKind.Pending && i.DuplicateCheck), "Expected duplicate pending issue");
    }
    finally
    {
        Directory.Delete(temp, recursive: true);
    }
});

await RunAsync("DuplicateGroup.EstimatedRecoverableBytes respects Keep status and hardlinks", () =>
{
    var a = new AnalysisItem(@"C:\d\a.bin", 1000, DateTime.Now, "Duplicado confirmado", @"C:\d\a.bin")
    {
        PhysicalFile = new PhysicalFile("V:1", 1)
    };
    var b = new AnalysisItem(@"C:\d\b.bin", 1000, DateTime.Now, "Duplicado confirmado", @"C:\d\a.bin")
    {
        PhysicalFile = new PhysicalFile("V:2", 1)
    };
    var c = new AnalysisItem(@"C:\d\c.bin", 1000, DateTime.Now, "Duplicado confirmado", @"C:\d\a.bin")
    {
        PhysicalFile = new PhysicalFile("V:3", 1),
        ReviewStatus = "Conservar"
    };

    var group = new DuplicateGroup(a.Path, [a, b, c]);
    Assert(group.EstimatedRecoverableBytes() == 2000, "2 non-kept copies should be recoverable when 1 is kept");

    var hl1 = new AnalysisItem(@"C:\d\h1.bin", 1000, DateTime.Now, "Duplicado confirmado", @"C:\d\h1.bin")
    {
        PhysicalFile = new PhysicalFile("V:9", 2)
    };
    var hl2 = new AnalysisItem(@"C:\d\h2.bin", 1000, DateTime.Now, "Duplicado confirmado", @"C:\d\h1.bin")
    {
        PhysicalFile = new PhysicalFile("V:9", 2)
    };
    Assert(new DuplicateGroup(hl1.Path, [hl1, hl2]).EstimatedRecoverableBytes() == 0, "Hardlinks to same file = 0 recoverable");
    return Task.CompletedTask;
});

await RunAsync("ProjectConsultationService supports machine name, array JSON, markdown fences, and validation", () =>
{
    var service = new ProjectConsultationService();
    var item1 = new AnalysisItem(@"C:\Work\a.safetensors", 500_000_000, DateTime.Now, "Archivo grande");
    var item2 = new AnalysisItem(@"C:\Work\b.safetensors", 600_000_000, DateTime.Now, "Archivo grande");

    var (query, prompt) = service.CreateQuery("Retratos", [item1, item2], "TORRE-MIGUEL");
    Assert(prompt.Contains("TORRE-MIGUEL") && prompt.Contains(query.QueryId) && prompt.Contains(item1.ElementId), "Prompt missing metadata");
    var pending = new Dictionary<string, PendingQuery> { [query.QueryId] = query };

    var fencedArray = $$"""
        ```json
        [
          {
            "version": 1,
            "consulta_id": "{{query.QueryId}}",
            "elemento_id": "{{item1.ElementId}}",
            "proyecto": "retratos",
            "dictamen": "Necesario",
            "evidencia": "Cargado por workflow.json",
            "referencias": ["workflow.json"]
          },
          {
            "version": 1,
            "consulta_id": "{{query.QueryId}}",
            "elemento_id": "{{item2.ElementId}}",
            "proyecto": "Retratos",
            "dictamen": "sin referencias encontradas",
            "evidencia": "Sin menciones",
            "referencias": null
          }
        ]
        ```
        """;

    var imported = service.ImportMany(fencedArray, pending);
    Assert(imported.Count == 2, "Expected 2 imported assessments");
    Assert(imported[0].Dictamen == "necesario" && imported[0].Project == "Retratos", "Normalization failed");
    Assert(imported[1].References is not null, "Null references should normalize to empty list");

    AssertThrows<JsonException>(() => service.ImportMany("[]", pending), "Empty array should fail");
    AssertThrows<JsonException>(() => service.ImportMany(
        $$"""{"version":1,"consulta_id":"{{query.QueryId}}","elemento_id":"{{item1.ElementId}}","proyecto":"Otro","dictamen":"necesario"}""",
        pending), "Mismatched project should fail");
    return Task.CompletedTask;
});

await RunAsync("ScanReportStore, RecentReportStore, ScanComparison (cumulative & direct) and ReviewExportService", () =>
{
    var temp = CreateTempDir();
    try
    {
        var root = @"C:\Data";
        var subClean = Path.Combine(root, "Clean");
        var subNested = Path.Combine(subClean, "Nested");
        var subLocked = Path.Combine(root, "Locked");

        var idxBefore = new ScanIndex(root);
        idxBefore.AddFolder(subClean, root);
        idxBefore.AddFolder(subNested, subClean);
        idxBefore.AddFolder(subLocked, root);
        idxBefore.AddFile(subNested, "keep.bin", 1000, DateTime.Now);
        idxBefore.Complete();

        var idxAfter = new ScanIndex(root);
        idxAfter.AddFolder(subClean, root);
        idxAfter.AddFolder(subNested, subClean);
        idxAfter.AddFolder(subLocked, root);
        idxAfter.AddFile(subNested, "keep.bin", 2500, DateTime.Now);
        idxAfter.AddFile(subLocked, "new.bin", 5000, DateTime.Now);
        idxAfter.Complete();

        var dataBefore = new ScanReportData(
            DateTimeOffset.Now.AddDays(-1), false, 1, 1000, 1, [], [], [],
            new ScanReportView(root, "", 0, null, false, NameContains: "keep"),
            Issues: [new ScanIssue(subLocked, ScanIssueKind.AccessDenied, IncludesSubfolders: true)],
            MachineName: "PORTATIL-MIGUEL", VolumeLabel: "Sistema");

        var dataAfter = new ScanReportData(
            DateTimeOffset.Now, false, 2, 7500, 0, [], [], [],
            new ScanReportView(root, "", 0, null, false),
            Issues: [], MachineName: "PORTATIL-MIGUEL", VolumeLabel: "Sistema");

        var reportPath = Path.Combine(temp, "before.eliminity");
        ScanReportStore.Save(reportPath, idxBefore, dataBefore);
        var (loadedIdx, loadedData) = ScanReportStore.Open(reportPath);
        Assert(loadedIdx.GetFolderSize(root) == 1000, "Loaded index size mismatch");
        Assert(loadedData.View.NameContains == "keep", "NameContains view filter did not roundtrip");
        Assert(loadedData.MachineName == "PORTATIL-MIGUEL" && loadedData.VolumeLabel == "Sistema", "Machine/Volume metadata lost");

        var comparison = new ScanComparison((loadedIdx, loadedData), (idxAfter, dataAfter));
        var cumulativeDiff = comparison.CompareFolders(directChangesOnly: false);
        Assert(cumulativeDiff.Rows.Any(r => r.Path == subClean && r.Delta == 1500), "Cumulative should include ancestor Clean");
        Assert(cumulativeDiff.Rows.Any(r => r.Path == subNested && r.Delta == 1500), "Cumulative should include Nested");
        Assert(cumulativeDiff.Rows.Any(r => r.Path == subLocked && r.Status == "Total sin confirmar"), "Locked should be unconfirmed");

        var directDiff = comparison.CompareFolders(directChangesOnly: true);
        Assert(!directDiff.Rows.Any(r => r.Path == subClean), "Direct mode should omit Clean (no direct file changes)");
        Assert(directDiff.Rows.Any(r => r.Path == subNested && r.Delta == 1500 && r.Status == "Cambio directo"),
            "Direct mode should report Nested direct change");

        var recentStore = new RecentReportStore(Path.Combine(temp, "recent.json"));
        var remembered = recentStore.Remember(RecentReport.FromReport(reportPath, root, dataBefore));
        Assert(remembered.Length == 1 && remembered[0].MachineDisplay == "PORTATIL-MIGUEL", "RecentReportStore machine metadata failed");
        var forgotten = recentStore.Forget(reportPath);
        Assert(forgotten.Length == 0, "RecentReportStore forget failed");

        var reviewItem = new AnalysisItem(@"C:\Data\Clean\Nested\keep.bin", 2500, DateTime.Now, "Archivo grande")
        {
            ReviewStatus = "Conservar",
            ManualStatus = ManualReviewStatus.Keep
        };
        var reviews = new[] { new ManualReview(reviewItem, ManualReviewStatus.Keep, "Necesario, \"proyecto A\"") };
        var projectReviews = new Dictionary<string, Dictionary<string, ImportedAssessment>>
        {
            [reviewItem.ElementId] = new(StringComparer.OrdinalIgnoreCase)
            {
                ["Retratos"] = new ImportedAssessment
                {
                    Project = "Retratos",
                    Dictamen = "necesario",
                    Evidence = "Usado en config.yaml",
                    References = ["config.yaml"]
                }
            }
        };

        var md = ReviewExportService.BuildMarkdown(root, "PORTATIL-MIGUEL", reviews, projectReviews);
        Assert(md.Contains("PORTATIL-MIGUEL") && md.Contains("Usado en config.yaml"), "Markdown export missing details");

        var csv = ReviewExportService.BuildCsv(reviews);
        Assert(csv.Contains("\"Necesario, \"\"proyecto A\"\"\""), "CSV escaping failed");
    }
    finally
    {
        Directory.Delete(temp, recursive: true);
    }
    return Task.CompletedTask;
});

await RunAsync("DriveInventoryService and InstalledAppsService run safely in read-only mode", () =>
{
    var drives = DriveInventoryService.GetAvailableDrives();
    Assert(drives.Length >= 1, "Expected at least one ready drive on Windows");

    var apps = InstalledAppsService.GetInstalledApps();
    InstalledAppsService.UpdateSelectedDriveStatus(apps, drives[0].RootPath);
    Assert(apps.All(a => a.UsageStatus == "Uso desconocido"), "Apps should default to Uso desconocido");
    return Task.CompletedTask;
});

await RunAsync("Eliminity.Cli executes drives, duplicates, scan, inspect, compare, and assess end-to-end", async () =>
{
    var temp = CreateTempDir();
    try
    {
        var scanDir = Path.Combine(temp, "Workspace");
        var subA = Path.Combine(scanDir, "ProjA");
        var subB = Path.Combine(scanDir, "Downloads");
        Directory.CreateDirectory(subA);
        Directory.CreateDirectory(subB);

        var payload = new byte[70 * 1024];
        new Random(99).NextBytes(payload);
        var copyA = Path.Combine(subA, "weights.safetensors");
        var copyB = Path.Combine(subB, "weights_backup.safetensors");
        await File.WriteAllBytesAsync(copyA, payload);
        await File.WriteAllBytesAsync(copyB, payload);

        async Task<(int Code, JsonDocument Json)> InvokeAsync(string[] cliArgs, string? stdinText = null)
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            using var stdin = stdinText is null ? null : new StringReader(stdinText);
            var code = await CliApp.RunAsync(cliArgs, stdout, stderr, stdin);
            var raw = code == 0 ? stdout.ToString() : stderr.ToString();
            Assert(!string.IsNullOrWhiteSpace(raw), $"Empty output for {string.Join(' ', cliArgs)}");
            return (code, JsonDocument.Parse(raw));
        }

        // 1. drives
        var (drivesCode, drivesDoc) = await InvokeAsync(["drives"]);
        using (drivesDoc)
        {
            Assert(drivesCode == 0 && drivesDoc.RootElement.GetProperty("drives").GetArrayLength() >= 1, "drives failed");
        }

        // 2. duplicates + save report 1
        var report1 = Path.Combine(temp, "r1.eliminity");
        var (dupCode, dupDoc) = await InvokeAsync(["duplicates", scanDir, "--min-mib", "0.01", "--out", report1]);
        using (dupDoc)
        {
            Assert(dupCode == 0, "duplicates exit code != 0");
            Assert(dupDoc.RootElement.GetProperty("duplicate_group_count").GetInt32() == 1, "Expected 1 duplicate group");
            Assert(dupDoc.RootElement.GetProperty("estimated_recoverable_bytes").GetInt64() == payload.Length, "Recoverable bytes mismatch");
        }

        // 3. assess via --stdin
        var assessmentsJson = $$"""
            [
              {
                "ruta": {{JsonSerializer.Serialize(copyA)}},
                "proyecto": "Toreto",
                "dictamen": "necesario",
                "evidencia": "Referenciado por workflow.json",
                "referencias": ["workflows/workflow.json"],
                "estado_manual": "conservar",
                "nota": "Copia principal usada por ComfyUI"
              },
              {
                "ruta": {{JsonSerializer.Serialize(copyB)}},
                "proyecto": "Toreto",
                "dictamen": "sin referencias encontradas",
                "evidencia": "No aparece en ningun workflow",
                "estado_manual": "pendiente",
                "nota": "Candidato a revisar"
              }
            ]
            """;

        var (assessCode, assessDoc) = await InvokeAsync(["assess", report1, "--stdin"], assessmentsJson);
        using (assessDoc)
        {
            Assert(assessCode == 0, "assess failed");
            Assert(assessDoc.RootElement.GetProperty("applied_assessments").GetInt32() == 2, "Expected 2 assessments applied");
            Assert(assessDoc.RootElement.GetProperty("updated_manual_reviews").GetInt32() == 2, "Expected 2 manual reviews updated");
        }

        // 4. inspect verifies assessments persisted
        var (inspectCode, inspectDoc) = await InvokeAsync(["inspect", report1, "--ext", ".safetensors", "--duplicates"]);
        using (inspectDoc)
        {
            Assert(inspectCode == 0, "inspect failed");
            Assert(inspectDoc.RootElement.GetProperty("matched_files").GetInt32() == 2, "Expected 2 safetensors files");
            Assert(inspectDoc.RootElement.GetProperty("manual_reviews_count").GetInt32() == 2, "Manual reviews not persisted");
            var files = inspectDoc.RootElement.GetProperty("files");
            var kept = files.EnumerateArray().First(f => f.GetProperty("path").GetString() == copyA);
            Assert(kept.GetProperty("review_status").GetString() == "Conservar", "Expected Conservar status after assess");
        }

        // 5. scan second report after adding a file & compare --direct
        await File.WriteAllBytesAsync(Path.Combine(subB, "extra.bin"), new byte[12_345]);
        var report2 = Path.Combine(temp, "r2.eliminity");
        var (scanCode, scanDoc) = await InvokeAsync(["scan", scanDir, "--out", report2]);
        using (scanDoc) { Assert(scanCode == 0, "scan 2 failed"); }

        var (cmpCode, cmpDoc) = await InvokeAsync(["compare", report1, report2, "--direct"]);
        using (cmpDoc)
        {
            Assert(cmpCode == 0, "compare failed");
            Assert(cmpDoc.RootElement.GetProperty("direct_changes_only").GetBoolean(), "Expected direct_changes_only=true");
            Assert(cmpDoc.RootElement.GetProperty("files_changed_total").GetInt32() == 1, "Expected 1 new file");
        }

        // 6. unknown command returns usage error code 2
        var (badCode, badDoc) = await InvokeAsync(["nonexistent"]);
        using (badDoc) { Assert(badCode == 2, "Expected exit code 2 for unknown command"); }
    }
    finally
    {
        Directory.Delete(temp, recursive: true);
    }
});

Console.WriteLine($"\nResumen: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;

internal static class NativeMethods
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);
}
