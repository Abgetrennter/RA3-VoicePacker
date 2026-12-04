using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using RA3VoicePacker.Core.Services;

namespace RA3VoicePacker.App;

public partial class MainWindow : Window
{
    private readonly UserSettings _settings;
    private BigInspectionReport? _currentRepackReport;
    private AudioScanResult? _currentAudioScan;
    private bool _sdkValid;
    private bool _isBusy;

    private sealed record AudioGridRow(
        string AudioFileId,
        string DisplayLabel,
        string RelativePath,
        string MatchSource,
        string ChannelLabel,
        string StatusText);

    public MainWindow()
    {
        InitializeComponent();
        _settings = UserSettings.Load();
        if (!string.IsNullOrWhiteSpace(_settings.LastSdkDirectory))
        {
            SdkDirBox.Text = _settings.LastSdkDirectory;
            ValidateSdkInput();
        }
    }

    // ==================== Tab 1: Repack Existing Voice .big ====================

    private void OnBrowseRepackInputClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择需要改造的 RA3 语音包 (.big)",
            Filter = "RA3 Archive (*.big)|*.big|所有文件 (*.*)|*.*"
        };

        if (dlg.ShowDialog(this) != true) return;

        RepackInputBox.Text = dlg.FileName;
        string baseName = Path.GetFileNameWithoutExtension(dlg.FileName);
        RepackSuffixBox.Text = StreamNameValidator.SuggestSuffix(baseName);

        string dir = Path.GetDirectoryName(dlg.FileName) ?? string.Empty;
        RepackOutputBox.Text = Path.Combine(dir, baseName + "_clean.big");

        RunRepackInspection(dlg.FileName);
    }

    private void RunRepackInspection(string bigPath)
    {
        try
        {
            var report = BigRepacker.Inspect(bigPath);
            _currentRepackReport = report;

            var lines = new List<string>();
            foreach (var s in report.ActiveStreams)
            {
                string types = string.Join(", ", s.AssetTypeCounts.Select(kv => $"{kv.Key}:{kv.Value}"));
                lines.Add($"有效流：{s.ManifestPath}（{s.AssetCount} 资产，{s.CdataCount} cdata | {types}）");
            }
            lines.AddRange(report.Messages);
            RepackInspectBox.Text = string.Join(Environment.NewLine, lines);

            switch (report.Severity)
            {
                case RepackSeverity.Safe:
                    RepackStatusBadge.Text = "检测通过（纯净语音包）";
                    RepackStatusBadge.Foreground = (Brush)FindResource("SuccessBrush");
                    break;
                case RepackSeverity.Warning:
                    RepackStatusBadge.Text = "可改造（含提示项）";
                    RepackStatusBadge.Foreground = (Brush)FindResource("WarnBrush");
                    break;
                default:
                    RepackStatusBadge.Text = "已拦截（不适合改造）";
                    RepackStatusBadge.Foreground = (Brush)FindResource("DangerBrush");
                    break;
            }

            AppendLog($"检测完成：{Path.GetFileName(bigPath)} -> {report.Severity}（共 {report.TotalEntries} 条目）");
        }
        catch (Exception ex)
        {
            _currentRepackReport = null;
            RepackStatusBadge.Text = "解析失败";
            RepackStatusBadge.Foreground = (Brush)FindResource("DangerBrush");
            RepackInspectBox.Text = ex.Message;
            AppendLog($"[错误] 解析 .big 失败：{ex.Message}");
        }

        UpdateActionButtons();
    }

    private void OnBrowseRepackOutputClick(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "选择改造后的输出 .big 路径",
            Filter = "RA3 Archive (*.big)|*.big",
            DefaultExt = ".big",
            FileName = string.IsNullOrWhiteSpace(RepackOutputBox.Text) ? "voice_clean.big" : Path.GetFileName(RepackOutputBox.Text)
        };
        if (dlg.ShowDialog(this) == true)
            RepackOutputBox.Text = dlg.FileName;
    }

    private void OnRepackSkudefCheckChanged(object sender, RoutedEventArgs e)
    {
        RepackSkudefRow.IsEnabled = RepackAttachSkudefCheck.IsChecked == true;
    }

    private void OnBrowseRepackSkudefClick(object sender, RoutedEventArgs e)
    {
        string? picked = BrowseSkudefFile();
        if (picked is not null)
            RepackSkudefBox.Text = picked;
    }

    private async void OnRunRepackClick(object sender, RoutedEventArgs e)
    {
        string inputPath = RepackInputBox.Text.Trim();
        string outputPath = RepackOutputBox.Text.Trim();
        string suffix = RepackSuffixBox.Text.Trim();
        bool attachSkudef = RepackAttachSkudefCheck.IsChecked == true;
        string skudefPath = RepackSkudefBox.Text.Trim();

        var nameCheck = StreamNameValidator.NormalizeAndValidate(suffix);
        if (!nameCheck.IsValid)
        {
            MessageBox.Show(this, nameCheck.Error, "流名称无效", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            MessageBox.Show(this, "请指定输出 .big 文件路径。", "缺少输出路径", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (attachSkudef && !File.Exists(skudefPath))
        {
            MessageBox.Show(this, "勾选了自动写入 .skudef，请选择有效的目标 .skudef 文件。", "缺少 .skudef", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SetBusy(true, "正在改造语音包...");
        var progress = new Progress<string>(AppendLog);

        try
        {
            var result = await Task.Run(() =>
                BigRepacker.Repack(new BigRepackRequest(inputPath, outputPath, suffix), progress));

            string summary = $"语音包改造完成！\n输出文件：{result.OutputBigPath}\n流名称：{string.Join(", ", result.OutputStreamNames)}\n文件大小：{result.OutputBytes / 1024.0 / 1024.0:F2} MB";

            if (attachSkudef)
            {
                var attach = SkudefHelper.AttachBig(skudefPath, result.OutputBigPath);
                AppendLog(attach.Message);
                summary += "\n\n" + attach.Message;
            }

            MessageBox.Show(this, summary, "改造完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppendLog($"[失败] {ex.Message}");
            MessageBox.Show(this, ex.Message, "改造失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false, "就绪");
        }
    }

    // ==================== Tab 2: Build from Audio Folder ====================

    private void OnBrowseSdkDirClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "选择 EA RA3 官方 Mod SDK 或 RA3-MODSDK-X 根目录"
        };
        if (Directory.Exists(SdkDirBox.Text))
            dlg.InitialDirectory = SdkDirBox.Text;

        if (dlg.ShowDialog(this) == true)
            SdkDirBox.Text = dlg.FolderName;
    }

    private void OnSdkDirTextChanged(object sender, TextChangedEventArgs e)
    {
        ValidateSdkInput();
    }

    private void ValidateSdkInput()
    {
        string sdkDir = SdkDirBox.Text.Trim();
        var res = SdkVoiceBuilder.ValidateSdkDirectory(sdkDir);
        _sdkValid = res.IsValid;
        SdkStatusText.Text = res.Message;
        SdkStatusText.Foreground = (Brush)FindResource(res.IsValid ? "SuccessBrush" : "DangerBrush");

        if (res.IsValid && !string.Equals(_settings.LastSdkDirectory, sdkDir, StringComparison.OrdinalIgnoreCase))
        {
            _settings.LastSdkDirectory = sdkDir;
            _settings.Save();
        }

        UpdateActionButtons();
    }

    private void OnBrowseAudioFolderClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "选择音频素材目录（支持 .wav / .mp3 / .m4a / .wma / .aac）"
        };
        if (dlg.ShowDialog(this) != true) return;

        AudioFolderBox.Text = dlg.FolderName;
        string folderName = Path.GetFileName(dlg.FolderName.TrimEnd('\\', '/'));
        BuildSuffixBox.Text = StreamNameValidator.SuggestSuffix(folderName);

        if (string.IsNullOrWhiteSpace(BuildOutputBox.Text))
        {
            string parent = Path.GetDirectoryName(dlg.FolderName.TrimEnd('\\', '/')) ?? dlg.FolderName;
            BuildOutputBox.Text = Path.Combine(parent, $"{folderName}_voice.big");
        }

        RunAudioScan();
    }

    private void OnRefreshAudioScanClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(AudioFolderBox.Text))
            RunAudioScan();
    }

    private void OnChannelModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        if (!string.IsNullOrWhiteSpace(AudioFolderBox.Text))
            RunAudioScan();
    }

    private void OnExportTemplateClick(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "导出副官语音 mapping.csv 模板",
            Filter = "CSV 映射表 (*.csv)|*.csv",
            DefaultExt = ".csv",
            FileName = "mapping.csv",
            InitialDirectory = Directory.Exists(AudioFolderBox.Text) ? AudioFolderBox.Text : Environment.GetFolderPath(Environment.SpecialFolder.Desktop)
        };

        if (dlg.ShowDialog(this) != true) return;

        try
        {
            EvaVoiceCatalog.ExportMappingTemplateCsv(dlg.FileName);
            AppendLog($"已导出副官语音映射模板（含 {EvaVoiceCatalog.AllEntries.Count} 条验证过的 1.12 副官 ID）：{dlg.FileName}");
            MessageBox.Show(
                this,
                $"已导出模板到：\n{dlg.FileName}\n\n用 Excel 或记事本在第一列填上你的音频文件名，放进音频目录并保留文件名 mapping.csv，再点击“刷新”即可自动识别。",
                "模板导出成功",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            if (!string.IsNullOrWhiteSpace(AudioFolderBox.Text))
                RunAudioScan();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"导出模板失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RunAudioScan()
    {
        string folder = AudioFolderBox.Text.Trim();
        var mode = GetSelectedChannelMode();
        var scan = SdkVoiceBuilder.ScanAudioFolder(folder, mode);
        _currentAudioScan = scan;

        var rows = scan.Items.Select(i => new AudioGridRow(
            i.AudioFileId,
            i.DisplayLabel,
            i.RelativePath,
            i.MatchSource,
            i.ChannelLabel,
            i.IsValid ? "正常" : "有误")).ToList();

        AudioPreviewGrid.ItemsSource = rows;

        string mapNote = scan.MappingFilePath is not null
            ? $"（已加载 {Path.GetFileName(scan.MappingFilePath)}）"
            : string.Empty;

        if (scan.HasErrors)
        {
            AudioScanSummaryText.Text = $"扫描到 {scan.Items.Count} 条映射，但存在 {scan.Errors.Count} 个问题{mapNote}：{scan.Errors[0]}";
            AudioScanSummaryText.Foreground = (Brush)FindResource("DangerBrush");
            AppendLog($"[扫描告警] {string.Join(" | ", scan.Errors.Take(3))}");
        }
        else
        {
            AudioScanSummaryText.Text = $"扫描通过：共 {scan.Items.Count} 条语音映射{mapNote}。";
            AudioScanSummaryText.Foreground = (Brush)FindResource("SuccessBrush");
            AppendLog($"扫描音频目录完成：{scan.Items.Count} 条有效映射{mapNote}。");
        }

        UpdateActionButtons();
    }

    private AudioChannelMode GetSelectedChannelMode()
    {
        return ChannelModeCombo.SelectedIndex switch
        {
            1 => AudioChannelMode.ForceStereo,
            2 => AudioChannelMode.ForceMono,
            _ => AudioChannelMode.AutoById
        };
    }

    private void OnBrowseBuildOutputClick(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "选择输出语音包 (.big) 路径",
            Filter = "RA3 Archive (*.big)|*.big",
            DefaultExt = ".big",
            FileName = string.IsNullOrWhiteSpace(BuildOutputBox.Text) ? "custom_voice.big" : Path.GetFileName(BuildOutputBox.Text)
        };
        if (dlg.ShowDialog(this) == true)
            BuildOutputBox.Text = dlg.FileName;
    }

    private void OnBuildSkudefCheckChanged(object sender, RoutedEventArgs e)
    {
        BuildSkudefRow.IsEnabled = BuildAttachSkudefCheck.IsChecked == true;
    }

    private void OnBrowseBuildSkudefClick(object sender, RoutedEventArgs e)
    {
        string? picked = BrowseSkudefFile();
        if (picked is not null)
            BuildSkudefBox.Text = picked;
    }

    private async void OnRunBuildClick(object sender, RoutedEventArgs e)
    {
        string sdkDir = SdkDirBox.Text.Trim();
        string audioFolder = AudioFolderBox.Text.Trim();
        string outputPath = BuildOutputBox.Text.Trim();
        string suffix = BuildSuffixBox.Text.Trim();
        var channelMode = GetSelectedChannelMode();
        bool attachSkudef = BuildAttachSkudefCheck.IsChecked == true;
        string skudefPath = BuildSkudefBox.Text.Trim();

        var nameCheck = StreamNameValidator.NormalizeAndValidate(suffix);
        if (!nameCheck.IsValid)
        {
            MessageBox.Show(this, nameCheck.Error, "流名称无效", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            MessageBox.Show(this, "请指定输出 .big 文件路径。", "缺少输出路径", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (attachSkudef && !File.Exists(skudefPath))
        {
            MessageBox.Show(this, "勾选了自动写入 .skudef，请选择有效的目标 .skudef 文件。", "缺少 .skudef", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SetBusy(true, "正在转码音频并调用 BinaryAssetBuilder 编译...");
        var progress = new Progress<string>(AppendLog);

        try
        {
            var req = new SdkBuildRequest(sdkDir, audioFolder, outputPath, suffix, channelMode);
            var result = await SdkVoiceBuilder.BuildAsync(req, progress);

            string summary = $"语音包编译打包完成！\n输出文件：{result.OutputBigPath}\n流名称：{result.StreamName}\n音频数量：{result.AudioFileCount}\n文件大小：{result.OutputBytes / 1024.0 / 1024.0:F2} MB";

            if (attachSkudef)
            {
                var attach = SkudefHelper.AttachBig(skudefPath, result.OutputBigPath);
                AppendLog(attach.Message);
                summary += "\n\n" + attach.Message;
            }

            MessageBox.Show(this, summary, "编译完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppendLog($"[失败] {ex.Message}");
            MessageBox.Show(this, ex.Message, "编译失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false, "就绪");
        }
    }

    // ==================== Shared Helpers ====================

    private string? BrowseSkudefFile()
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择目标 Mod 的 .skudef 文件",
            Filter = "RA3 Skudef (*.skudef)|*.skudef|所有文件 (*.*)|*.*"
        };

        string defaultModsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "Red Alert 3",
            "Mods");
        if (Directory.Exists(defaultModsDir))
            dlg.InitialDirectory = defaultModsDir;

        return dlg.ShowDialog(this) == true ? dlg.FileName : null;
    }

    private void OnClearLogClick(object sender, RoutedEventArgs e)
    {
        LogBox.Clear();
    }

    private void AppendLog(string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}";
        LogBox.AppendText(line);
        LogBox.ScrollToEnd();
    }

    private void SetBusy(bool busy, string status)
    {
        _isBusy = busy;
        FooterStatusText.Text = status;
        MainTabs.IsEnabled = !busy;
        UpdateActionButtons();
    }

    private void UpdateActionButtons()
    {
        RepackRunButton.IsEnabled = !_isBusy
            && _currentRepackReport is not null
            && _currentRepackReport.Severity != RepackSeverity.Blocked;

        BuildRunButton.IsEnabled = !_isBusy
            && _sdkValid
            && _currentAudioScan is not null
            && !_currentAudioScan.HasErrors;
    }
}
