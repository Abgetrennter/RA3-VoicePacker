using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using RA3VoicePacker.Core.Formats;

namespace RA3VoicePacker.Core.Services;

public sealed record SdkValidationResult(bool IsValid, string BabExePath, string Message);

public sealed record ScannedAudioItem(
    string AudioFileId,
    string SourcePath,
    string RelativePath,
    int TargetChannels,
    string MatchSource,
    string DisplayLabel,
    string? Error)
{
    public string ChannelLabel => TargetChannels == 2 ? "2ch (立体声/EVA)" : "1ch (单声道/单位)";
    public bool IsValid => string.IsNullOrEmpty(Error);
}

public sealed record AudioScanResult(
    string SourceFolder,
    string? MappingFilePath,
    IReadOnlyList<ScannedAudioItem> Items,
    IReadOnlyList<string> Errors)
{
    public bool HasErrors => Errors.Count > 0 || Items.Count == 0;
}

public sealed record SdkBuildRequest(
    string SdkDirectory,
    string AudioFolder,
    string OutputBigPath,
    string StreamSuffix,
    AudioChannelMode ChannelMode);

public sealed record SdkBuildResult(
    string OutputBigPath,
    string StreamName,
    int AudioFileCount,
    int OutputEntryCount,
    long OutputBytes);

/// <summary>
/// Compiles an audio directory into a clean, conflict-free AdditionalMaps .big archive
/// using the user's own EA Official RA3 Mod SDK / MODSDK-X BinaryAssetBuilder.exe.
/// Supports:
///   1) Direct AudioFile ID filenames (e.g. Aeva_ConComplete.mp3)
///   2) Built-in readable Chinese EVA aliases (e.g. 盟军_建造完成.mp3 or universal 建造完成.mp3)
///   3) Optional mapping.csv / 映射表.csv in the audio directory (arbitrary filenames + 1-to-many ID mapping)
/// All build outputs and intermediate files are strictly isolated in a temp directory
/// so the SDK directory is never modified.
/// </summary>
public static partial class SdkVoiceBuilder
{
    private static readonly string[] MappingFileNames = ["mapping.csv", "映射表.csv"];

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex AssetIdRegex();

    public static SdkValidationResult ValidateSdkDirectory(string? sdkDir)
    {
        if (string.IsNullOrWhiteSpace(sdkDir) || !Directory.Exists(sdkDir))
            return new SdkValidationResult(false, string.Empty, "请选择已安装的 RA3 官方 Mod SDK（或 RA3-MODSDK-X）根目录。");

        string babExe = Path.Combine(sdkDir, "tools", "BinaryAssetBuilder.exe");
        if (!File.Exists(babExe))
            return new SdkValidationResult(false, string.Empty, "该目录下未找到 tools\\BinaryAssetBuilder.exe，请确认选择的是 SDK 根目录。");

        string audioPlugin = Path.Combine(sdkDir, "tools", "BinaryAssetBuilder.AudioCompiler.dll");
        if (!File.Exists(audioPlugin))
            return new SdkValidationResult(false, string.Empty, "该目录下缺少 tools\\BinaryAssetBuilder.AudioCompiler.dll，无法编译 XAS 音频。");

        return new SdkValidationResult(true, babExe, "已检测到 BinaryAssetBuilder.exe 与 AudioCompiler。");
    }

    public static AudioScanResult ScanAudioFolder(string folder, AudioChannelMode channelMode)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return new AudioScanResult(folder ?? string.Empty, null, Array.Empty<ScannedAudioItem>(), ["找不到指定的音频目录。"]);

        string folderFull = Path.GetFullPath(folder);
        var items = new List<ScannedAudioItem>();
        var errors = new List<string>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mappedSourceFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void RegisterMapping(string targetId, string sourceFileFull, string relPath, string matchSource, string? explicitLabel = null)
        {
            string? err = null;
            if (!AssetIdRegex().IsMatch(targetId))
            {
                err = $"目标 ID '{targetId}' 不合法（仅允许英文/数字/下划线且不能以数字开头）。";
                errors.Add($"{relPath}: {err}");
            }
            else if (!seenIds.Add(targetId))
            {
                err = $"重复的 AudioFile ID '{targetId}'（不区分大小写）。";
                errors.Add($"{relPath}: {err}");
            }

            string label = explicitLabel ?? (EvaVoiceCatalog.TryGetById(targetId, out var eva) && eva is not null
                ? $"{eva.Faction}：{eva.EventLabel}"
                : string.Empty);

            int ch = AudioTranscoder.ResolveTargetChannels(targetId, channelMode);
            items.Add(new ScannedAudioItem(targetId, sourceFileFull, relPath, ch, matchSource, label, err));
        }

        // Step 1: Parse optional mapping.csv / 映射表.csv in folder root
        string? mappingFile = MappingFileNames
            .Select(n => Path.Combine(folderFull, n))
            .FirstOrDefault(File.Exists);

        if (mappingFile is not null)
        {
            ParseMappingCsv(mappingFile, folderFull, mappedSourceFiles, errors, RegisterMapping);
        }

        // Step 2: Scan remaining audio files not already claimed by mapping.csv
        var audioFiles = Directory.EnumerateFiles(folderFull, "*.*", SearchOption.AllDirectories)
            .Where(f => AudioTranscoder.IsSupportedExtension(Path.GetExtension(f)))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (string file in audioFiles)
        {
            string full = Path.GetFullPath(file);
            if (mappedSourceFiles.Contains(full))
                continue;

            string rel = Path.GetRelativePath(folderFull, full);
            string baseName = Path.GetFileNameWithoutExtension(full);

            if (EvaVoiceCatalog.TryResolveReadableName(baseName, out var evaMatches))
            {
                string srcKind = evaMatches.Count > 1 ? $"中文通用名({evaMatches.Count}阵营)" : "中文副官名";
                foreach (var eva in evaMatches)
                {
                    RegisterMapping(eva.AudioFileId, full, rel, srcKind, $"{eva.Faction}：{eva.EventLabel}");
                }
            }
            else if (AssetIdRegex().IsMatch(baseName))
            {
                RegisterMapping(baseName, full, rel, "ID 文件名");
            }
            else
            {
                string err = $"文件名 '{baseName}' 既不是合法 AudioFile ID，也不在内置副官中文名中（可在目录添加 mapping.csv 指定映射）。";
                errors.Add($"{rel}: {err}");
                items.Add(new ScannedAudioItem(baseName, full, rel, 1, "未识别", string.Empty, err));
            }
        }

        if (items.Count == 0 && errors.Count == 0)
        {
            errors.Add("目录中未找到支持的音频文件（.wav / .mp3 / .m4a / .wma / .aac）。");
        }

        return new AudioScanResult(folderFull, mappingFile, items, errors);
    }

    public static async Task<SdkBuildResult> BuildAsync(
        SdkBuildRequest request,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var sdkCheck = ValidateSdkDirectory(request.SdkDirectory);
        if (!sdkCheck.IsValid)
            throw new InvalidOperationException(sdkCheck.Message);

        var nameCheck = StreamNameValidator.NormalizeAndValidate(request.StreamSuffix);
        if (!nameCheck.IsValid)
            throw new ArgumentException(nameCheck.Error, nameof(request));

        var scan = ScanAudioFolder(request.AudioFolder, request.ChannelMode);
        if (scan.HasErrors)
            throw new InvalidOperationException("音频目录校验失败：" + Environment.NewLine + string.Join(Environment.NewLine, scan.Errors.Take(10)));

        string streamName = nameCheck.StreamName;
        string tempRoot = Path.Combine(Path.GetTempPath(), "RA3VoicePacker", $"build_{Guid.NewGuid():N}");
        string tempAudioDir = Path.Combine(tempRoot, "audio");
        string tempSoundsDir = Path.Combine(tempAudioDir, "sounds");
        string tempDataDir = Path.Combine(tempRoot, "data");
        string tempAddMapsDir = Path.Combine(tempDataDir, "additionalmaps");
        string tempBuiltDir = Path.Combine(tempRoot, "built");

        Directory.CreateDirectory(tempSoundsDir);
        Directory.CreateDirectory(tempAddMapsDir);
        Directory.CreateDirectory(tempBuiltDir);

        try
        {
            // Step 1: Transcode all audio files into 48 kHz 16-bit PCM WAV (cache by source+channels for 1-to-many reuse)
            progress?.Report($"[1/4] 正在转码 {scan.Items.Count} 条语音映射到 48 kHz 16-bit PCM WAV...");
            var transcodedCache = new Dictionary<(string Source, int Channels), string>();
            for (int i = 0; i < scan.Items.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = scan.Items[i];
                string wavPath = Path.Combine(tempSoundsDir, item.AudioFileId + ".wav");
                var cacheKey = (item.SourcePath.ToLowerInvariant(), item.TargetChannels);

                if (transcodedCache.TryGetValue(cacheKey, out string? existingWav))
                {
                    File.Copy(existingWav, wavPath, overwrite: true);
                }
                else
                {
                    AudioTranscoder.TranscodeToPcm48kWav(item.SourcePath, wavPath, item.TargetChannels);
                    transcodedCache[cacheKey] = wavPath;
                }

                if (scan.Items.Count <= 20 || (i + 1) % 25 == 0 || i == scan.Items.Count - 1)
                    progress?.Report($"  ({i + 1}/{scan.Items.Count}) {item.AudioFileId} [{item.TargetChannels}ch] <- {item.RelativePath}");
            }

            // Step 2: Generate <Includes />-empty XML
            string xmlPath = Path.Combine(tempAddMapsDir, streamName + ".xml");
            progress?.Report($"[2/4] 生成无外部引用清单 XML：{streamName}.xml");
            WriteStreamXml(xmlPath, scan.Items);

            // Step 3: Run BinaryAssetBuilder.exe in strictly isolated temp directories
            progress?.Report("[3/4] 调用 BinaryAssetBuilder.exe 编译 EA-XAS 音频流（SDK 目录只读）...");
            await RunBabAsync(
                sdkCheck.BabExePath,
                request.SdkDirectory,
                xmlPath,
                tempBuiltDir,
                tempAudioDir,
                tempDataDir,
                progress,
                cancellationToken);

            // Step 4: Verify & pack BIG4
            progress?.Report("[4/4] 校验生成清单并打包 BIG4...");
            string builtPrefix = Path.Combine(tempBuiltDir, "additionalmaps", streamName);
            string manifestPath = builtPrefix + ".manifest";
            if (!File.Exists(manifestPath))
            {
                string altPrefix = Path.Combine(tempBuiltDir, "data", "additionalmaps", streamName);
                if (File.Exists(altPrefix + ".manifest"))
                {
                    builtPrefix = altPrefix;
                    manifestPath = altPrefix + ".manifest";
                }
                else
                {
                    throw new InvalidOperationException($"BAB 未生成预期清单文件：{manifestPath}");
                }
            }

            byte[] manifestBytes = await File.ReadAllBytesAsync(manifestPath, cancellationToken);
            var parsed = ManifestBinary.Parse(manifestBytes);
            if (parsed.Header.Version != ManifestBinary.SupportedVersion)
                throw new InvalidOperationException($"BAB 生成了非预期清单版本 v{parsed.Header.Version}。");

            if (parsed.Header.ReferencedManifestNameBufferSize != 0)
            {
                progress?.Report("  [防呆] 检测到意外外部清单引用，已自动剥离 ReferencedManifestNameBuffer。");
                manifestBytes = ManifestBinary.StripReferencedManifestNames(manifestBytes);
            }

            string archivePrefix = $"data\\additionalmaps\\{streamName}";
            var entries = new List<(string Path, byte[] Data)>
            {
                (archivePrefix + ".manifest", manifestBytes)
            };

            foreach (string ext in new[] { ".bin", ".relo", ".imp" })
            {
                string compFile = builtPrefix + ext;
                if (File.Exists(compFile))
                    entries.Add((archivePrefix + ext, await File.ReadAllBytesAsync(compFile, cancellationToken)));
            }

            string cdataDir = Path.Combine(builtPrefix, "cdata");
            int cdataCount = 0;
            if (Directory.Exists(cdataDir))
            {
                foreach (string cdataFile in Directory.EnumerateFiles(cdataDir, "*.cdata").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    string fileName = Path.GetFileName(cdataFile);
                    entries.Add(($"{archivePrefix}\\cdata\\{fileName}", await File.ReadAllBytesAsync(cdataFile, cancellationToken)));
                    cdataCount++;
                }
            }

            if (cdataCount == 0)
                throw new InvalidOperationException("BAB 编译结果中未找到任何 .cdata 音频块，请检查上方 BAB 日志。");

            string outFull = Path.GetFullPath(request.OutputBigPath);
            BigArchive.Write(outFull, entries);
            long outSize = new FileInfo(outFull).Length;

            progress?.Report($"编译打包完成！输出：{outFull}（{scan.Items.Count} 条语音，{cdataCount} 个 .cdata，{outSize / 1024.0 / 1024.0:F2} MB）。");
            return new SdkBuildResult(outFull, streamName, scan.Items.Count, entries.Count, outSize);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot))
                    Directory.Delete(tempRoot, recursive: true);
            }
            catch
            {
                // Temp cleanup is best-effort.
            }
        }
    }

    public static void WriteStreamXml(string xmlPath, IReadOnlyList<ScannedAudioItem> items)
    {
        XNamespace ns = "uri:ea.com:eala:asset";
        var root = new XElement(ns + "AssetDeclaration",
            new XElement(ns + "Includes"));

        foreach (var item in items)
        {
            root.Add(new XElement(ns + "AudioFile",
                new XAttribute("id", item.AudioFileId),
                new XAttribute("File", $"AUDIO:sounds\\{item.AudioFileId}.wav"),
                new XAttribute("PCCompression", "XAS"),
                new XAttribute("PCSampleRate", AudioTranscoder.TargetSampleRate.ToString()),
                new XAttribute("IsStreamedOnPC", "false")));
        }

        var doc = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        doc.Save(xmlPath);
    }

    private static void ParseMappingCsv(
        string mappingFile,
        string folderFull,
        HashSet<string> mappedSourceFiles,
        List<string> errors,
        Action<string, string, string, string, string?> registerMapping)
    {
        string[] lines = File.ReadAllLines(mappingFile, Encoding.UTF8);
        for (int lineIdx = 0; lineIdx < lines.Length; lineIdx++)
        {
            string raw = lines[lineIdx].Trim();
            if (string.IsNullOrEmpty(raw) || raw.StartsWith('#'))
                continue;

            var cols = SplitCsvLine(raw);
            if (cols.Count < 2)
                continue;

            string col0 = cols[0].Trim();
            string col1 = cols[1].Trim();

            // Skip header row
            if (col0.Equals("音频文件", StringComparison.OrdinalIgnoreCase)
                || col0.Equals("source", StringComparison.OrdinalIgnoreCase)
                || col0.Equals("file", StringComparison.OrdinalIgnoreCase))
                continue;

            // Blank audio column in template means user didn't fill this entry -> skip silently
            if (string.IsNullOrEmpty(col0))
                continue;

            if (string.IsNullOrEmpty(col1))
            {
                errors.Add($"{Path.GetFileName(mappingFile)} 第 {lineIdx + 1} 行：缺少目标 ID。");
                continue;
            }

            string sourceFull = Path.IsPathRooted(col0)
                ? Path.GetFullPath(col0)
                : Path.GetFullPath(Path.Combine(folderFull, col0));

            if (!File.Exists(sourceFull))
            {
                errors.Add($"{Path.GetFileName(mappingFile)} 第 {lineIdx + 1} 行：找不到音频文件 '{col0}'。");
                continue;
            }

            if (!AudioTranscoder.IsSupportedExtension(Path.GetExtension(sourceFull)))
            {
                errors.Add($"{Path.GetFileName(mappingFile)} 第 {lineIdx + 1} 行：不支持的音频格式 '{col0}'。");
                continue;
            }

            mappedSourceFiles.Add(sourceFull);
            string relPath = sourceFull.StartsWith(folderFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                ? Path.GetRelativePath(folderFull, sourceFull)
                : Path.GetFileName(sourceFull);

            string[] targets = col1.Split([';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (string token in targets)
            {
                if (EvaVoiceCatalog.TryResolveReadableName(token, out var evaMatches))
                {
                    foreach (var eva in evaMatches)
                    {
                        registerMapping(eva.AudioFileId, sourceFull, relPath, "mapping.csv(别名)", $"{eva.Faction}：{eva.EventLabel}");
                    }
                }
                else
                {
                    registerMapping(token, sourceFull, relPath, "mapping.csv", null);
                }
            }
        }
    }

    private static List<string> SplitCsvLine(string line)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (c == ',' && !inQuotes)
            {
                result.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }
        result.Add(current.ToString());
        return result;
    }

    private static async Task RunBabAsync(
        string babExePath,
        string sdkDir,
        string xmlPath,
        string builtDir,
        string tempAudioDir,
        string tempDataDir,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = babExePath,
            WorkingDirectory = sdkDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        psi.ArgumentList.Add(xmlPath);
        psi.ArgumentList.Add($"/od:{builtDir}");
        psi.ArgumentList.Add($"/iod:{builtDir}");
        psi.ArgumentList.Add("/csc:false");
        psi.ArgumentList.Add("/ls:true");
        psi.ArgumentList.Add("/osh:false");
        psi.ArgumentList.Add("/pc:true");
        psi.ArgumentList.Add("/res:true");
        psi.ArgumentList.Add("/slowclean:true");
        psi.ArgumentList.Add("/ss:true");
        psi.ArgumentList.Add(@"/art:.\Art");
        psi.ArgumentList.Add($@"/audio:{tempAudioDir};.\Audio");
        psi.ArgumentList.Add($@"/data:{tempDataDir};.;.\SageXml");

        var logLines = new List<string>();
        using var proc = new Process { StartInfo = psi };
        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                lock (logLines) logLines.Add(e.Data);
                progress?.Report("  [BAB] " + e.Data);
            }
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                lock (logLines) logLines.Add("[ERR] " + e.Data);
                progress?.Report("  [BAB ERR] " + e.Data);
            }
        };

        if (!proc.Start())
            throw new InvalidOperationException("无法启动 BinaryAssetBuilder.exe。");

        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        try
        {
            await proc.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw;
        }

        if (proc.ExitCode != 0)
        {
            string tail = string.Join(Environment.NewLine, logLines.TakeLast(15));
            throw new InvalidOperationException($"BinaryAssetBuilder.exe 编译失败（退出码 {proc.ExitCode}）：{Environment.NewLine}{tail}");
        }
    }
}
