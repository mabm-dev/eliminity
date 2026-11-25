using System.IO;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Eliminity.Models;
using Eliminity.Services;
using Microsoft.Win32;

namespace Eliminity;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<AnalysisItem> _results = [];
    private readonly Dictionary<string, PendingQuery> _pendingQueries = [];
    private CancellationTokenSource? _scanCancellation;
    private CancellationTokenSource? _fileSearchCancellation;
    private ScanIndex? _scanIndex;
    private string? _explorerPath;
    private (string Extension, double MinimumMiB, DateTime? Before) _filters = ("", 0, null);
    private readonly Dictionary<string, Dictionary<string, ImportedAssessment>> _reviews = [];
    private DataGrid ActiveFilesGrid => ResultsTabs.SelectedItem switch
    {
        var tab when tab == ExplorerTab => IndexedFilesGrid,
        var tab when tab == DuplicatesTab => DuplicateFilesGrid,
        var tab when tab == ReviewTab => ReviewGrid,
        _ => ResultsGrid
    };

    public MainWindow()
    {
        InitializeComponent();
        ResultsGrid.ItemsSource = _results;
        DuplicateMinimumBox.Text = DirectoryScanner.DefaultDuplicateMiB.ToString(CultureInfo.CurrentCulture);
        RebuildDuplicateGroups();
        HomeTab.IsSelected = true;
        Loaded += async (_, _) => await LoadRecentReportsAsync();
        Closing += (_, args) => args.Cancel = _reportBusy || !ConfirmDiscardManualChanges();
        TargetPathBox.Text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    private void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Elige la carpeta o unidad que quieres analizar" };
        if (dialog.ShowDialog() == true)
            TargetPathBox.Text = dialog.FolderName;
    }

    private async void Analyze_Click(object sender, RoutedEventArgs e) => await AnalyzeAsync(false);

    private async void Duplicates_Click(object sender, RoutedEventArgs e) => await AnalyzeAsync(true);

    private async void ExploreFolder_Click(object sender, RoutedEventArgs e)
    {
        if (FolderSummaryBox.SelectedItem is FolderUsage folder)
        {
            ExplorerTab.IsSelected = true;
            await OpenIndexedFolderAsync(folder.Path);
        }
    }

    private async void OpenIndexedFolder_Click(object sender, RoutedEventArgs e)
    {
        if (IndexedFoldersGrid.SelectedItem is FolderUsage folder)
            await OpenIndexedFolderAsync(folder.Path);
    }

    private async void Up_Click(object sender, RoutedEventArgs e)
    {
        if (_scanIndex is { } index && _explorerPath is { } path && path != index.Root &&
            Path.GetDirectoryName(path) is { } parent)
            await OpenIndexedFolderAsync(parent);
    }

    private async Task OpenIndexedFolderAsync(string path)
    {
        if (_scanIndex is not { } index)
            return;

        _explorerPath = path;
        ExplorerPathText.Text = path;
        UpButton.IsEnabled = path != index.Root;
        IndexedFoldersGrid.ItemsSource = index.GetChildren(path).ToArray();
        await RefreshIndexedFilesAsync();
    }

    private async void Filter_Click(object sender, RoutedEventArgs e)
    {
        var extension = ExtensionBox.Text.Trim().TrimStart('.');
        if (ExtensionBox.Text.Trim().Length > 0 && (extension.Length == 0 || extension.Contains('.') ||
            extension.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
        {
            FileFilterStatusText.Text = "Escribe una extensión como mp4 o .mp4.";
            return;
        }

        var minimum = MinimumSizeBox.Text.Trim();
        double minimumMiB = 0;
        if (minimum.Length > 0 &&
            (!double.TryParse(minimum, NumberStyles.Float, CultureInfo.CurrentCulture, out minimumMiB) ||
             !double.IsFinite(minimumMiB) || minimumMiB < 0))
        {
            FileFilterStatusText.Text = "Escribe un tamaño mínimo válido en MiB.";
            return;
        }
        if (BeforeDateBox.Text.Trim().Length > 0 && BeforeDateBox.SelectedDate is null)
        {
            FileFilterStatusText.Text = "Selecciona una fecha válida.";
            return;
        }
        _filters = (extension.Length == 0 ? "" : "." + extension, minimumMiB, BeforeDateBox.SelectedDate);
        await RefreshIndexedFilesAsync();
    }

    private async void ClearFilters_Click(object sender, RoutedEventArgs e)
    {
        ExtensionBox.Clear();
        MinimumSizeBox.Clear();
        BeforeDateBox.SelectedDate = null;
        BeforeDateBox.Text = "";
        _filters = ("", 0, null);
        await RefreshIndexedFilesAsync();
    }

    private async Task RefreshIndexedFilesAsync()
    {
        if (_scanIndex is not { } index || _explorerPath is not { } path)
            return;
        _fileSearchCancellation?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _fileSearchCancellation = cancellation;
        IndexedFilesGrid.ItemsSource = null;
        FileFilterStatusText.Text = "Filtrando archivos del recorrido…";
        var (extension, minimumMiB, before) = _filters;
        try
        {
            var result = await Task.Run(() => index.Search(path, extension, minimumMiB, before, cancellation.Token));
            if (_fileSearchCancellation != cancellation)
                return;
            foreach (var row in result.Files)
                ApplyReview(row);
            IndexedFilesGrid.ItemsSource = result.Files;
            FileFilterStatusText.Text = result.Matches > result.Files.Count
                ? $"{result.Matches:N0} coincidencias en esta carpeta y sus subcarpetas · se muestran las {result.Files.Count:N0} de mayor tamaño."
                : $"{result.Matches:N0} coincidencias en esta carpeta y sus subcarpetas.";
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (_fileSearchCancellation == cancellation)
                _fileSearchCancellation = null;
        }
    }

    private void FolderSummary_SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (ExploreFolderButton is { } button)
            button.IsEnabled = _scanCancellation is null && !_reportBusy && FolderSummaryBox.SelectedItem is FolderUsage;
    }

    private async Task AnalyzeAsync(bool inspectDuplicates)
    {
        if (_scanCancellation is not null || _reportBusy)
            return;

        var target = TargetPathBox.Text.Trim();
        if (!Directory.Exists(target))
        {
            MessageBox.Show("La carpeta indicada no existe o no está disponible.", "Eliminity", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        long minimumDuplicateBytes = 0;
        if (inspectDuplicates)
        {
            if (!decimal.TryParse(DuplicateMinimumBox.Text, NumberStyles.Number, CultureInfo.CurrentCulture,
                    out var minimum) || minimum < 0 || minimum > int.MaxValue)
            {
                MessageBox.Show("Introduce un tamaño mínimo válido en MiB. Usa 0 para incluir todos los tamaños.",
                    "Eliminity", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            minimumDuplicateBytes = (long)Math.Ceiling(minimum * 1048576m);
        }
        if (inspectDuplicates && DirectoryScanner.IsAtDriveRoot(target))
        {
            MessageBox.Show("Elige una subcarpeta para buscar duplicados.",
                "Eliminity", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _results.Clear();
        RebuildDuplicateGroups();
        _fileSearchCancellation?.Cancel();
        _fileSearchCancellation = null;
        _scanIndex = null;
        _scanDate = DateTimeOffset.Now;
        _scanIsPartial = true;
        _lastProgress = null;
        _scanIssues = null;
        CoverageGrid.ItemsSource = null;
        CoverageStatusText.Text = "Las rutas pendientes y las omisiones aparecerán al terminar o detener el análisis.";
        ExplorerTab.IsEnabled = false;
        FindingsTab.IsSelected = true;
        IndexedFilesGrid.ItemsSource = null;
        IndexedFoldersGrid.ItemsSource = null;
        FolderSummaryBox.ItemsSource = null;
        SummaryText.Text = "";
        LocalSummaryText.Text = "Resumen parcial · calculando tamaños por carpeta…";
        StatusText.Text = "Explorando metadatos…";
        using var cancellation = new CancellationTokenSource();
        _scanCancellation = cancellation;
        SetScanning(true);
        var index = new ScanIndex(target);
        var findings = new ConcurrentQueue<AnalysisItem>();
        var issues = new List<ScanIssue>();
        void ShowFindings()
        {
            while (findings.TryDequeue(out var item))
            {
                ApplyReview(item);
                _results.Add(item);
            }
        }

        var progress = new Progress<ScanProgress>(value =>
        {
            if (_scanCancellation != cancellation)
                return;
            _lastProgress = value;
            ShowFindings();
            var phase = value.CheckingDuplicates ? "Comparando duplicados" : "Explorando metadatos";
            StatusText.Text = $"{phase} · {value.CurrentPath}";
            ShowTotals(target, value.FilesVisited, value.BytesVisited, value.Findings, value.Skipped);
            var selectedPath = FolderSummaryBox.SelectedValue;
            var folders = value.TopFolders;
            FolderSummaryBox.ItemsSource = folders;
            FolderSummaryBox.SelectedValue = selectedPath;
            if (FolderSummaryBox.SelectedIndex < 0 && folders.Count > 0)
                FolderSummaryBox.SelectedIndex = 0;
        });

        try
        {
            var scanner = new DirectoryScanner();
            await Task.Run(() => scanner.ScanAsync(
                target,
                inspectDuplicates,
                progress,
                findings.Enqueue,
                cancellation.Token,
                index,
                minimumDuplicateBytes,
                issues.Add));
            _scanIsPartial = false;
            StatusText.Text = "Análisis completado.";
            LocalSummaryText.Text = FolderSummaryBox.HasItems
                ? "Subcarpetas principales por tamaño contabilizado."
                : "No hay subcarpetas con archivos contabilizados.";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Análisis detenido. Los resultados mostrados son parciales.";
            LocalSummaryText.Text = "Resumen parcial por subcarpeta.";
        }
        catch (Exception exception)
        {
            StatusText.Text = "El análisis se detuvo por un error. Los resultados mostrados son parciales.";
            LocalSummaryText.Text = "Resumen parcial por subcarpeta.";
            MessageBox.Show(
                $"Eliminity no pudo continuar el análisis.\n\n{exception.Message}",
                "Error durante el análisis",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            ShowFindings();
            _scanCancellation = null;
            _scanIndex = index;
            ShowCoverage(issues.ToArray(), _scanIsPartial, _lastProgress?.Skipped ?? 0);
            ExplorerTab.IsEnabled = true;
            RebuildDuplicateGroups();
            if (inspectDuplicates)
                DuplicatesTab.IsSelected = true;
            SetScanning(false);
            await OpenIndexedFolderAsync(target);
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => _scanCancellation?.Cancel();

    private void CopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedFile is { } item)
            Clipboard.SetText(item.Path);
    }

    private void CopyProjectQuery_Click(object sender, RoutedEventArgs e)
    {
        if (_reportBusy)
            return;
        var selected = ActiveFilesGrid.SelectedItems.Cast<object>().Select(GetSelectedFile).OfType<AnalysisItem>().ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show("Selecciona uno o varios hallazgos antes de crear una consulta.", "Eliminity", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new TextInputDialog("Consulta para un proyecto", "Nombre del proyecto que revisará estas rutas:") { Owner = this };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.Value))
            return;

        var consultation = new ProjectConsultationService().CreateQuery(dialog.Value.Trim(), selected);
        _pendingQueries[consultation.QueryId] = consultation;
        MessageBox.Show($"Consulta copiada para {selected.Count} elemento(s). Pégala en la sesión de IA del proyecto y luego importa una respuesta JSON por elemento.", "Consulta copiada", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void ImportResponse_Click(object sender, RoutedEventArgs e)
    {
        if (_reportBusy)
            return;
        var dialog = new TextInputDialog("Importar respuesta", "Pega una respuesta JSON generada a partir de una consulta de Eliminity:", multiline: true) { Owner = this };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.Value))
            return;

        try
        {
            var imported = new ProjectConsultationService().Import(dialog.Value, _pendingQueries);
            imported.ReviewedAt = DateTimeOffset.Now;
            var item = _pendingQueries[imported.QueryId].Items.First(result => result.ElementId == imported.ElementId);
            RecordReview(imported);
            foreach (var row in _results.Concat(IndexedFilesGrid.Items.OfType<AnalysisItem>()))
                if (row.ElementId == item.ElementId)
                    ApplyReview(row);
            ResultsGrid.Items.Refresh();
            IndexedFilesGrid.Items.Refresh();
            RebuildDuplicateGroups();
            RefreshReviewList();
            MessageBox.Show($"Respuesta importada para:\n{item.Path}\n\nEvidencia: {imported.Evidence}", "Respuesta importada", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (JsonException exception)
        {
            MessageBox.Show(exception.Message, "Respuesta no válida", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ApplyReview(AnalysisItem item)
    {
        item.ManualStatus = _manualReviews.TryGetValue(item.ElementId, out var manual) ? manual.Status : null;
        if (!_reviews.TryGetValue(item.ElementId, out var projects))
            return;
        var assessment = PreferredReview(projects.Values);
        item.ReviewStatus = assessment.Dictamen == "necesario" ? "Conservar" : assessment.Dictamen;
        item.Evidence = assessment.Evidence;
    }

    private void SetScanning(bool scanning)
    {
        var idle = !scanning && !_reportBusy && !_recentBusy;
        AnalyzeButton.IsEnabled = idle;
        StopButton.IsEnabled = scanning;
        ProgressBar.IsIndeterminate = scanning;
        DuplicatesButton.IsEnabled = idle;
        DuplicateMinimumBox.IsEnabled = idle;
        ChooseFolderButton.IsEnabled = idle;
        TargetPathBox.IsEnabled = idle;
        FolderSummaryBox.IsEnabled = idle;
        ExploreFolderButton.IsEnabled = idle && FolderSummaryBox.SelectedItem is FolderUsage;
        SaveReportButton.IsEnabled = idle && _scanIndex is not null;
        OpenReportButton.IsEnabled = idle;
        CompareReportsButton.IsEnabled = idle;
        UpdateRecentButtons();
    }
}
