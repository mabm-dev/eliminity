using System.IO;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using Eliminity.Models;
using Eliminity.Services;
using Microsoft.Win32;

namespace Eliminity;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<AnalysisItem> _results = [];
    private readonly Dictionary<string, PendingQuery> _pendingQueries = [];
    private CancellationTokenSource? _scanCancellation;

    public MainWindow()
    {
        InitializeComponent();
        ResultsGrid.ItemsSource = _results;
        DuplicatesButton.ToolTip = $"Compara archivos de {DirectoryScanner.MinimumDuplicateMiB} MiB o más en una subcarpeta.";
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
            TargetPathBox.Text = folder.Path;
            await AnalyzeAsync(false);
        }
    }

    private void FolderSummary_SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (ExploreFolderButton is { } button)
            button.IsEnabled = _scanCancellation is null && FolderSummaryBox.SelectedItem is FolderUsage;
    }

    private async Task AnalyzeAsync(bool inspectDuplicates)
    {
        if (_scanCancellation is not null)
            return;

        var target = TargetPathBox.Text.Trim();
        if (!Directory.Exists(target))
        {
            MessageBox.Show("La carpeta indicada no existe o no está disponible.", "Eliminity", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        if (inspectDuplicates && DirectoryScanner.IsAtDriveRoot(target))
        {
            MessageBox.Show($"Elige una subcarpeta para buscar duplicados. Se comparan candidatos desde {DirectoryScanner.MinimumDuplicateMiB} MiB.",
                "Eliminity", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _results.Clear();
        FolderSummaryBox.ItemsSource = null;
        SummaryText.Text = "";
        LocalSummaryText.Text = "Resumen parcial · calculando tamaños por carpeta…";
        StatusText.Text = "Explorando metadatos…";
        using var cancellation = new CancellationTokenSource();
        _scanCancellation = cancellation;
        SetScanning(true);
        var findings = new ConcurrentQueue<AnalysisItem>();
        void ShowFindings()
        {
            while (findings.TryDequeue(out var item))
                _results.Add(item);
        }

        var progress = new Progress<ScanProgress>(value =>
        {
            if (_scanCancellation != cancellation)
                return;
            ShowFindings();
            var phase = value.CheckingDuplicates ? "Comparando duplicados" : "Explorando metadatos";
            StatusText.Text = $"{phase} · {value.CurrentPath}";
            var measured = new FolderUsage(target, value.BytesVisited);
            SummaryText.Text = $"{value.FilesVisited:N0} archivos · {measured.SizeDisplay} · {value.Findings:N0} hallazgos · {value.Skipped:N0} omisiones";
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
                cancellation.Token));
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
            SetScanning(false);
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => _scanCancellation?.Cancel();

    private void CopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (ResultsGrid.SelectedItem is AnalysisItem item)
            Clipboard.SetText(item.Path);
    }

    private void CopyProjectQuery_Click(object sender, RoutedEventArgs e)
    {
        var selected = ResultsGrid.SelectedItems.Cast<AnalysisItem>().ToList();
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
        var dialog = new TextInputDialog("Importar respuesta", "Pega una respuesta JSON generada a partir de una consulta de Eliminity:", multiline: true) { Owner = this };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.Value))
            return;

        try
        {
            var imported = new ProjectConsultationService().Import(dialog.Value, _pendingQueries);
            var item = _results.FirstOrDefault(result => result.ElementId == imported.ElementId);
            if (item is null)
                throw new JsonException("El elemento no aparece en el análisis actual. Vuelve a explorar su carpeta para importar la respuesta.");
            item.ReviewStatus = imported.Dictamen == "necesario" ? "Conservar" : imported.Dictamen;
            item.Evidence = imported.Evidence;
            ResultsGrid.Items.Refresh();
            MessageBox.Show($"Respuesta importada para:\n{item.Path}\n\nEvidencia: {imported.Evidence}", "Respuesta importada", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (JsonException exception)
        {
            MessageBox.Show(exception.Message, "Respuesta no válida", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void SetScanning(bool scanning)
    {
        AnalyzeButton.IsEnabled = !scanning;
        StopButton.IsEnabled = scanning;
        ProgressBar.IsIndeterminate = scanning;
        DuplicatesButton.IsEnabled = !scanning;
        ChooseFolderButton.IsEnabled = !scanning;
        TargetPathBox.IsEnabled = !scanning;
        FolderSummaryBox.IsEnabled = !scanning;
        ExploreFolderButton.IsEnabled = !scanning && FolderSummaryBox.SelectedItem is FolderUsage;
    }
}
