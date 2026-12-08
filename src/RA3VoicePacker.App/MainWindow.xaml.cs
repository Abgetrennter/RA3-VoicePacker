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
    private GameSkudefResolution? _currentGameResolution;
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

        string initialGameDir = _settings.LastGameDirectory;
        if (string.IsNullOrWhiteSpace(initialGameDir) || !Directory.Exists(initialGameDir))
        {
            string? detected = SkudefHelper.TryDetectGameDirectoryFromRegistry();
            if (!string.IsNullOrWhiteSpace(detected))
            {
                initialGameDir = detected;
                AppendLog($"已从注册表自动定位 RA3 游戏根目录：{detected}");
            }
        }

        if (!string.IsNullOrWhiteSpace(initialGameDir))
        {
            GameDirBox.Text = initialGameDir;
        }
        else
        {
            ValidateGameDirectoryInput();
        }
    }

    // ==================== Global Game Root & Registry Language SkuDef ====================

    private void OnBrowseGameDirClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "选择红色警戒 3（1.12）游戏根目录（含 RA3_*_1.12.SkuDef）"
        };
        if (Directory.Exists(GameDirBox.Text))
            dlg.InitialDirectory = GameDirBox.Text;

        if (dlg.ShowDialog(this) == true)
            GameDirBox.Text = dlg.FolderName;
    }

    private void OnRefreshGameDirClick(object sender, RoutedEventArgs e)
    {
        ValidateGameDirectoryInput(logResolution: true);
    }

    private void OnGameDirTextChanged(object sender, TextChangedEventArgs e)
    {
        ValidateGameDirectoryInput();
    }

    private void OnAutoAttachSkudefChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdateActionButtons();
    }

    private void OnFallbackSkudefSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdateActionButtons();
    }

    private void ValidateGameDirectoryInput(bool logResolution = false)
    {
        string gameDir = GameDirBox.Text.Trim();
        var resolution = SkudefHelper.ResolveGame112Skudef(gameDir);
        _currentGameResolution = resolution;

        GameSkudefStatusText.Text = resolution.Message;

        if (!resolution.IsValidGameDirectory)
        {
            GameSkudefStatusText.Foreground = string.IsNullOrWhiteSpace(gameDir)
                ? (Brush)FindResource("TextMutedBrush")
                : (Brush)FindResource("DangerBrush");
            FallbackSkudefPanel.Visibility = Visibility.Collapsed;
            FallbackSkudefCombo.ItemsSource = null;
        }
        else if (resolution.MatchedRegistryLanguage)
        {
            GameSkudefStatusText.Foreground = (Brush)FindResource("SuccessBrush");
            FallbackSkudefPanel.Visibility = Visibility.Collapsed;
            FallbackSkudefCombo.ItemsSource = null;

            if (!string.Equals(_settings.LastGameDirectory, resolution.GameDirectory, StringComparison.OrdinalIgnoreCase))
            {
                _settings.LastGameDirectory = resolution.GameDirectory;
                _settings.Save();
            }
        }
        else
        {
            GameSkudefStatusText.Foreground = (Brush)FindResource("WarnBrush");
            FallbackSkudefCombo.ItemsSource = resolution.AvailableSkudefs;
            if (resolution.AvailableSkudefs.Count > 0)
                FallbackSkudefCombo.SelectedIndex = 0;
            FallbackSkudefPanel.Visibility = Visibility.Visible;

            if (!string.Equals(_settings.LastGameDirectory, resolution.GameDirectory, StringComparison.OrdinalIgnoreCase))
            {
                _settings.LastGameDirectory = resolution.GameDirectory;
                _settings.Save();
            }
        }

        if (logResolution)
            AppendLog(resolution.Message);

        UpdateActionButtons();
    }

    private string? GetTarget112SkudefPath()
    {
        if (_currentGameResolution is not { IsValidGameDirectory: true })
            return null;

        if (_currentGameResolution.MatchedRegistryLanguage &&
            !string.IsNullOrEmpty(_currentGameResolution.SelectedSkudefPath))
        {
            return _currentGameResolution.SelectedSkudefPath;
        }

        if (FallbackSkudefPanel.Visibility == Visibility.Visible &&
            FallbackSkudefCombo.SelectedItem is GameSkudefCandidate candidate)
        {
            return candidate.FullPath;
        }

        return null;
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
        RepackOutputBox.Text = SuggestDefaultOutputBigPath(baseName, dir, "_clean");

        RunRepackInspection(dlg.FileName);
    }

    private void OnPureAudioFileOnlyChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        if (!string.IsNullOrWhiteSpace(RepackInputBox.Text) && File.Exists(RepackInputBox.Text))
            RunRepackInspection(RepackInputBox.Text);
    }

    private void RunRepackInspection(string bigPath)
    {
        try
        {
            bool pureAudioOnly = PureAudioFileOnlyCheck.IsChecked == true;
            var report = BigRepacker.Inspect(bigPath, pureAudioOnly);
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
        string? dir = Path.GetDirectoryName(RepackOutputBox.Text);
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            dlg.InitialDirectory = dir;

        if (dlg.ShowDialog(this) == true)
            RepackOutputBox.Text = dlg.FileName;
    }

    private async void OnRunRepackClick(object sender, RoutedEventArgs e)
    {
        string inputPath = RepackInputBox.Text.Trim();
        string outputPath = RepackOutputBox.Text.Trim();
        string suffix = RepackSuffixBox.Text.Trim();
        bool attachSkudef = AutoAttachSkudefCheck.IsChecked == true;
        bool pureAudioOnly = PureAudioFileOnlyCheck.IsChecked == true;
        string? targetSkudefPath = attachSkudef ? GetTarget112SkudefPath() : null;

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
        if (attachSkudef && (string.IsNullOrEmpty(targetSkudefPath) || !File.Exists(targetSkudefPath)))
        {
            MessageBox.Show(this, "已开启自动写入 1.12 .skudef，请先在顶部定位有效的 RA3 游戏根目录并确认目标 1.12 配置存在。", "未定位游戏配置", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SetBusy(true, "正在改造语音包...");
        var progress = new Progress<string>(AppendLog);

        try
        {
            var result = await Task.Run(() =>
                BigRepacker.Repack(new BigRepackRequest(inputPath, outputPath, suffix, pureAudioOnly), progress));

            string summary = $"语音包改造完成！\n输出文件：{result.OutputBigPath}\n流名称：{string.Join(", ", result.OutputStreamNames)}\n文件大小：{result.OutputBytes / 1024.0 / 1024.0:F2} MB";
            if (result.StrippedNonAudioAssetCount > 0)
                summary += $"\n已剥离非 AudioFile 资产：{result.StrippedNonAudioAssetCount} 条";

            if (attachSkudef && !string.IsNullOrEmpty(targetSkudefPath))
            {
                var attach = SkudefHelper.AttachBig(targetSkudefPath, result.OutputBigPath);
                AppendLog(attach.Message);
                summary += "\n\n" + attach.Message;
                if (!string.IsNullOrWhiteSpace(attach.Warning))
                {
                    AppendLog("[提示] " + attach.Warning);
                    summary += "\n" + attach.Warning;
                }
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
            SetBusy(false, GetReadyFooterStatus());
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
            BuildOutputBox.Text = SuggestDefaultOutputBigPath(folderName, parent, "_voice");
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
        string? dir = Path.GetDirectoryName(BuildOutputBox.Text);
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            dlg.InitialDirectory = dir;

        if (dlg.ShowDialog(this) == true)
            BuildOutputBox.Text = dlg.FileName;
    }

    private async void OnRunBuildClick(object sender, RoutedEventArgs e)
    {
        string sdkDir = SdkDirBox.Text.Trim();
        string audioFolder = AudioFolderBox.Text.Trim();
        string outputPath = BuildOutputBox.Text.Trim();
        string suffix = BuildSuffixBox.Text.Trim();
        var channelMode = GetSelectedChannelMode();
        bool attachSkudef = AutoAttachSkudefCheck.IsChecked == true;
        bool pureAudioOnly = PureAudioFileOnlyCheck.IsChecked == true;
        string? targetSkudefPath = attachSkudef ? GetTarget112SkudefPath() : null;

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
        if (attachSkudef && (string.IsNullOrEmpty(targetSkudefPath) || !File.Exists(targetSkudefPath)))
        {
            MessageBox.Show(this, "已开启自动写入 1.12 .skudef，请先在顶部定位有效的 RA3 游戏根目录并确认目标 1.12 配置存在。", "未定位游戏配置", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SetBusy(true, "正在转码音频并调用 BinaryAssetBuilder 编译...");
        var progress = new Progress<string>(AppendLog);

        try
        {
            var req = new SdkBuildRequest(sdkDir, audioFolder, outputPath, suffix, channelMode);
            var result = await SdkVoiceBuilder.BuildAsync(req, progress);

            string summary = $"语音包编译打包完成！\n输出文件：{result.OutputBigPath}\n流名称：{result.StreamName}\n音频数量：{result.AudioFileCount}\n文件大小：{result.OutputBytes / 1024.0 / 1024.0:F2} MB";

            if (attachSkudef && !string.IsNullOrEmpty(targetSkudefPath))
            {
                var attach = SkudefHelper.AttachBig(targetSkudefPath, result.OutputBigPath);
                AppendLog(attach.Message);
                summary += "\n\n" + attach.Message;
                if (!string.IsNullOrWhiteSpace(attach.Warning))
                {
                    AppendLog("[提示] " + attach.Warning);
                    summary += "\n" + attach.Warning;
                }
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
            SetBusy(false, GetReadyFooterStatus());
        }
    }

    // ==================== Shared Helpers ====================

    private string SuggestDefaultOutputBigPath(string rawStem, string fallbackFolder, string fileSuffix)
    {
        if (_currentGameResolution is { IsValidGameDirectory: true, GameDirectory: var gameDir })
        {
            string dataDir = Path.Combine(gameDir, "Data");
            string targetDir = Directory.Exists(dataDir) ? dataDir : gameDir;
            bool isPureAscii = !string.IsNullOrWhiteSpace(rawStem) && rawStem.All(c => c <= 127);
            string safeStem = isPureAscii
                ? rawStem.Trim()
                : StreamNameValidator.SuggestSuffix(rawStem);
            return Path.Combine(targetDir, $"{safeStem}{fileSuffix}.big");
        }

        return Path.Combine(fallbackFolder, $"{rawStem}{fileSuffix}.big");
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
        GameDirBox.IsEnabled = !busy;
        AutoAttachSkudefCheck.IsEnabled = !busy;
        FallbackSkudefCombo.IsEnabled = !busy;
        UpdateActionButtons();
    }

    private string GetReadyFooterStatus()
    {
        bool skudefReady = AutoAttachSkudefCheck.IsChecked != true || GetTarget112SkudefPath() is not null;
        return skudefReady ? "就绪" : "请先在顶部定位 RA3 1.12 游戏根目录";
    }

    private void UpdateActionButtons()
    {
        bool skudefReady = AutoAttachSkudefCheck.IsChecked != true || GetTarget112SkudefPath() is not null;

        RepackRunButton.IsEnabled = !_isBusy
            && skudefReady
            && _currentRepackReport is not null
            && _currentRepackReport.Severity != RepackSeverity.Blocked;

        BuildRunButton.IsEnabled = !_isBusy
            && skudefReady
            && _sdkValid
            && _currentAudioScan is not null
            && !_currentAudioScan.HasErrors;

        if (!_isBusy)
            FooterStatusText.Text = GetReadyFooterStatus();
    }
}
