using System.Windows;
using System.Windows.Controls;
using FlowLing.App;
using FlowLing.Core.Models;
using FlowLing.Core.Services;

namespace FlowLing.App.Windows;

public partial class TextCaptureDiagnosticsWindow : Window
{
    private readonly TextCaptureService _textCaptureService;
    private string _lastDiagnosticReport = "";
    private string _lastStressReport = "";
    private string _lastMonitorReport = "";

    private string ActiveReport => DiagnosticsTabs.SelectedIndex switch
    {
        0 => _lastDiagnosticReport,
        1 => _lastStressReport,
        2 => _lastMonitorReport,
        _ => ""
    };

    public TextCaptureDiagnosticsWindow(TextCaptureService textCaptureService)
    {
        InitializeComponent();
        _textCaptureService = textCaptureService;
    }

    public TextCaptureDiagnosticsWindow(TextCaptureService textCaptureService, TextCaptureDiagnostics diagnostics)
        : this(textCaptureService)
    {
        SetDiagnostics(diagnostics);
    }

    private void SetDiagnostics(TextCaptureDiagnostics diagnostics)
    {
        _lastDiagnosticReport = diagnostics.ToReport();
        DiagnosticResultBox.Text = _lastDiagnosticReport;
        UpdateCopyButtonState();
    }

    private void SetStressReport(TextCaptureStressReport report)
    {
        _lastStressReport = report.ToReport();
        StressResultBox.Text = _lastStressReport;
        UpdateCopyButtonState();
    }

    private void SetBackgroundMonitorReport(BackgroundResourceMonitorReport report)
    {
        _lastMonitorReport = report.ToReport();
        MonitorResultBox.Text = _lastMonitorReport;
        UpdateCopyButtonState();
    }

    private async void RunButton_Click(object sender, RoutedEventArgs e)
    {
        SetButtonsEnabled(false);
        DiagnosticResultBox.Text = "诊断中...";

        try
        {
            SetDiagnostics(await Task.Run(() => _textCaptureService.RunDiagnostics()));
        }
        catch (Exception ex)
        {
            DiagnosticResultBox.Text = $"诊断失败: {ex.Message}";
        }
        finally
        {
            SetButtonsEnabled(true);
        }
    }

    private async void StressButton_Click(object sender, RoutedEventArgs e)
    {
        await RunStressTestAsync();
    }

    private async void MonitorButton_Click(object sender, RoutedEventArgs e)
    {
        await RunBackgroundMonitorAsync();
    }

    public async Task RunStressTestAsync()
    {
        DiagnosticsTabs.SelectedIndex = 1;
        SetButtonsEnabled(false);
        StressResultBox.Text = "压力测试将在 5 秒后开始，请切回目标应用并保持目标选区。";

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            Hide();
            var report = await Task.Run(() => _textCaptureService.RunStressTest(new TextCaptureStressOptions
            {
                MainProcessSampler = SampleMainProcess
            }));
            Show();
            Activate();
            SetStressReport(report);
        }
        catch (Exception ex)
        {
            Show();
            Activate();
            StressResultBox.Text = $"压力测试失败: {ex.Message}";
        }
        finally
        {
            SetButtonsEnabled(true);
        }
    }

    public async Task RunBackgroundMonitorAsync()
    {
        DiagnosticsTabs.SelectedIndex = 2;
        SetButtonsEnabled(false);
        MonitorResultBox.Text = "Background resource monitor will run for 60 seconds. Leave FlowLing in the suspected background state.";

        try
        {
            var report = await Task.Run(() => _textCaptureService.RunBackgroundResourceMonitor(
                new BackgroundResourceMonitorOptions
                {
                    MainProcessSampler = SampleMainProcess
                }));
            SetBackgroundMonitorReport(report);
        }
        catch (Exception ex)
        {
            MonitorResultBox.Text = $"Background monitor failed: {ex.Message}";
        }
        finally
        {
            SetButtonsEnabled(true);
        }
    }

    private void SetButtonsEnabled(bool enabled)
    {
        RunButton.IsEnabled = enabled;
        StressButton.IsEnabled = enabled;
        MonitorButton.IsEnabled = enabled;
        UpdateCopyButtonState();
    }

    private MainProcessSnapshot SampleMainProcess()
    {
        return Dispatcher.Invoke(() =>
        {
            var windows = Application.Current.Windows.OfType<Window>().ToList();
            if (Application.Current is App app)
                return app.CreateMainProcessSnapshot(windows);

            return new MainProcessSnapshot
            {
                ApplicationWindows = windows.Count,
                MainWindows = windows.Count(window => window is MainWindow),
                DiagnosticsWindows = windows.Count(window => window is TextCaptureDiagnosticsWindow),
                BallWindows = windows.Count(window => window.GetType().Name == "BallWindow")
            };
        });
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        var activeReport = ActiveReport;
        if (string.IsNullOrWhiteSpace(activeReport))
            return;

        CopyButton.Content = ClipboardWriter.TrySetText(activeReport)
            ? "已复制"
            : "复制失败";
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void DiagnosticsTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateCopyButtonState();
    }

    private void UpdateCopyButtonState()
    {
        CopyButton.IsEnabled = !string.IsNullOrWhiteSpace(ActiveReport);
        CopyButton.Content = "复制当前标签页结果";
    }
}
