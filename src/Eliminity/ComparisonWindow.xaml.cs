using System.Windows;
using Eliminity.Services;

namespace Eliminity;

public partial class ComparisonWindow : Window
{
    private readonly ScanComparison _comparison;
    private CancellationTokenSource? _fileSearch;

    internal ComparisonWindow(ScanComparison comparison, ComparisonRows folders)
    {
        InitializeComponent();
        _comparison = comparison;
        ReportDates.Text = $"{comparison.Root} · Antes: {Describe(comparison.Before)} · Después: {Describe(comparison.After)}";
        CoverageNote.Text = comparison.HasIncompleteCoverage
            ? "Los informes con detalle marcan como inciertas las zonas afectadas. Los informes antiguos sin detalle pueden dejar más cambios sin confirmar."
            : "Cambios ordenados por magnitud. Los totales de las carpetas incluyen sus subcarpetas.";
        FolderCount.Text = DescribeRows(folders, "carpetas con cambios");
        FoldersGrid.ItemsSource = folders.Rows;
        Loaded += async (_, _) => await ShowFilesAsync(_comparison.Root);
        Closed += (_, _) => _fileSearch?.Cancel();
    }

    private static string Describe(ScanReportData report) =>
        $"{report.ScanDate.LocalDateTime:g} ({(report.IsPartial ? "parcial" : "completo")}, {report.Skipped:N0} omisiones)";

    private static string DescribeRows(ComparisonRows rows, string label) => rows.Count > rows.Rows.Count
        ? $"{rows.Count:N0} {label} · se muestran {rows.Rows.Count:N0}"
        : $"{rows.Count:N0} {label}";

    private async void ShowSelectedFolder_Click(object sender, RoutedEventArgs e)
    {
        if (FoldersGrid.SelectedItem is SizeChange row)
            await ShowFilesAsync(row.Path);
    }

    private async void ShowAllFiles_Click(object sender, RoutedEventArgs e) => await ShowFilesAsync(_comparison.Root);

    private async Task ShowFilesAsync(string path)
    {
        _fileSearch?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _fileSearch = cancellation;
        FilesGrid.ItemsSource = null;
        FileCount.Text = $"Comparando archivos en {path}…";
        try
        {
            var files = await Task.Run(() => _comparison.CompareFiles(path, cancellation.Token));
            if (_fileSearch == cancellation && !cancellation.IsCancellationRequested)
            {
                FilesGrid.ItemsSource = files.Rows;
                FileCount.Text = $"{DescribeRows(files, "archivos con cambios")} · {path}";
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (_fileSearch == cancellation)
                _fileSearch = null;
        }
    }
}
