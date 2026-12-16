using Archive.Application;
using Archive.Desktop.ViewModels;
using Archive.Storage;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace Archive.Desktop;

public partial class MainWindow : Window
{
    private readonly AnalysisViewModel _viewModel;
    private readonly TimelineViewModel _timeline;
    private readonly Database _db;

    public MainWindow()
    {
        InitializeComponent();

        // 분석 DB — 사용자 데이터 폴더(읽기 전용 분석 결과 저장 위치)
        var dataDir = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VideoArchiveGuardian");
        Directory.CreateDirectory(dataDir);
        _db = Database.Open(System.IO.Path.Combine(dataDir, "analysis.db"));

        _viewModel = new AnalysisViewModel(_db);
        _timeline = new TimelineViewModel(_db);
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

    private void OnTimelineVersionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (this.FindControl<ComboBox>("TimelineVersionBox")?.SelectedItem is string version)
        {
            _timeline.Select(version);
            if (this.FindControl<ItemsControl>("TimelineList") is { } list)
            {
                list.ItemsSource = _timeline.Segments;
            }
            if (this.FindControl<TextBlock>("TimelineEmpty") is { } empty)
            {
                empty.IsVisible = _timeline.Segments.Count == 0;
            }
        }
    }

    private void OnMapAToB(object? sender, RoutedEventArgs e)
    {
        if (this.FindControl<TextBox>("MapInput")?.Text is { } input
            && long.TryParse(input, out var aTime)
            && this.FindControl<TextBlock>("MapResult") is { } result)
        {
            result.Text = _timeline.MapAToB(aTime) is { } mapped ? $"B = {mapped:N0} µs" : "이 구간에서는 대응 시각이 없습니다";
        }
    }

    private void RefreshUi()
    {
        if (this.FindControl<TextBlock>("StatusText") is { } status)
        {
            status.Text = string.IsNullOrWhiteSpace(_viewModel.ErrorMessage)
                ? _viewModel.StatusText
                : $"{_viewModel.StatusText} — {_viewModel.ErrorMessage}";
        }
        if (this.FindControl<Ellipse>("StatusDot") is { } dot)
        {
            dot.Fill = _viewModel.IsRunning
                ? new SolidColorBrush(Color.Parse("#D9A441")) // 실행 중
                : string.IsNullOrWhiteSpace(_viewModel.ErrorMessage)
                    ? new SolidColorBrush(Color.Parse("#3FB27F"))
                    : new SolidColorBrush(Color.Parse("#D96C5F")); // 오류
        }
        if (this.FindControl<ItemsControl>("SummaryList") is { } summary)
        {
            summary.ItemsSource = _viewModel.Summary;
        }
        if (this.FindControl<ListBox>("RecommendationsList") is { } recs)
        {
            recs.ItemsSource = _viewModel.DisplayRecommendations;
        }
        if (this.FindControl<ListBox>("RootsList") is { } roots)
        {
            roots.ItemsSource = _viewModel.Roots;
        }
        if (this.FindControl<ComboBox>("TimelineVersionBox") is { } timelineBox)
        {
            var selected = timelineBox.SelectedItem as string;
            timelineBox.ItemsSource = _timeline.Versions;
            if (selected is not null && _timeline.Versions.Contains(selected))
            {
                timelineBox.SelectedItem = selected;
            }
        }
    }
}
