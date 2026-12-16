using Archive.Application;
using Archive.Desktop.ViewModels;
using Archive.Storage;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Archive.Desktop;

public partial class MainWindow : Window
{
    private readonly AnalysisViewModel _viewModel;
    private readonly Database _db;

    public MainWindow()
    {
        InitializeComponent();

        // 분석 DB — 사용자 데이터 폴더(읽기 전용 분석 결과 저장 위치)
        var dataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VideoArchiveGuardian");
        Directory.CreateDirectory(dataDir);
        _db = Database.Open(Path.Combine(dataDir, "analysis.db"));

        _viewModel = new AnalysisViewModel(_db);
        RefreshUi();
    }

    private void OnAddRoot(object? sender, RoutedEventArgs e)
    {
        var input = this.FindControl<TextBox>("RootInput")?.Text;
        if (string.IsNullOrWhiteSpace(input))
        {
            return;
        }
        _viewModel.AddRoot(input);
        if (this.FindControl<TextBox>("RootInput") is { } box)
        {
            box.Text = string.Empty;
        }
        RefreshUi();
    }

    private async void OnRun(object? sender, RoutedEventArgs e)
    {
        if (this.FindControl<ComboBox>("ModeBox")?.SelectedItem is ComboBoxItem item
            && item.Content is string modeName)
        {
            var mode = modeName switch
            {
                "Quick" => AnalysisMode.Quick,
                "Deep" => AnalysisMode.Deep,
                _ => AnalysisMode.Balanced,
            };
            if (this.FindControl<Button>("RunButton") is { } run)
            {
                run.IsEnabled = false; // 중복 실행 방지 — VM.IsRunning 게이트와 이중 방어
            }
            try
            {
                await _viewModel.RunAsync(mode); // UI 스레드 차단 없음(VM이 Task.Run 사용)
            }
            finally
            {
                if (this.FindControl<Button>("RunButton") is { } done)
                {
                    done.IsEnabled = true;
                }
            }
            RefreshUi();
        }
    }

    private void RefreshUi()
    {
        if (this.FindControl<TextBlock>("StatusText") is { } status)
        {
            status.Text = string.IsNullOrWhiteSpace(_viewModel.ErrorMessage)
                ? _viewModel.StatusText
                : $"{_viewModel.StatusText} — 오류: {_viewModel.ErrorMessage}";
        }
        if (this.FindControl<ItemsControl>("SummaryList") is { } summary)
        {
            summary.ItemsSource = _viewModel.Summary;
        }
        if (this.FindControl<ListBox>("RecommendationsList") is { } recs)
        {
            recs.ItemsSource = _viewModel.Recommendations;
        }
        if (this.FindControl<ListBox>("RootsList") is { } roots)
        {
            roots.ItemsSource = _viewModel.Roots;
        }
    }
}
