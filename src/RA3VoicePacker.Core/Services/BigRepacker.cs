using RA3VoicePacker.Core.Formats;

namespace RA3VoicePacker.Core.Services;

public enum RepackSeverity
{
    Safe,
    Warning,
    Blocked
}

public sealed record DetectedManifestStream(
    string ManifestPath,
    string StreamPrefix,
    ushort Version,
    int AssetCount,
    IReadOnlyList<ReferencedManifestEntry> ReferencedManifests,
    IReadOnlyDictionary<string, int> AssetTypeCounts,
    int CdataCount,
    int AudioFileCount = 0,
    int NonAudioFileCount = 0);

public sealed record BigInspectionReport(
    string BigPath,
    int TotalEntries,
    RepackSeverity Severity,
    IReadOnlyList<DetectedManifestStream> ActiveStreams,
    IReadOnlyList<string> EmptyStubStreams,
    IReadOnlyList<string> DroppedOtherFiles,
    IReadOnlyList<string> Messages);

public sealed record BigRepackRequest(
    string InputBigPath,
    string OutputBigPath,
    string StreamSuffix,
    bool PureAudioFileOnly = true);

public sealed record BigRepackResult(
    string OutputBigPath,
    int OutputEntryCount,
    long OutputBytes,
    int DroppedStubFileCount,
    int StrippedReferenceCount,
    IReadOnlyList<string> OutputStreamNames,
    int StrippedNonAudioAssetCount = 0);

/// <summary>
/// Inspects and repacks existing RA3 1.12 voice .big archives into conflict-free
/// AdditionalMaps\mapmetadata_&lt;unique&gt;.* archives without requiring EA Mod SDK.
/// </summary>
public static class BigRepacker
{
    private static readonly HashSet<string> SafeAudioTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "AudioFile",
        "AudioEvent",
        "Multisound",
        "AudioSettings",
        "DynamicAudioEventInfo",
        "AmbientStream",
        "MusicTrack",
        "DialogEvent",
        "MusicPalette",
        "AudioLOD",
        "AudioEventInfo"
    };

    private static readonly HashSet<string> WarningAudioTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "EvaEvent",
        "EvaSettings"
    };

    private static readonly string[] StreamExtensions = [".manifest", ".bin", ".relo", ".imp"];

    public static BigInspectionReport Inspect(string bigPath, bool pureAudioFileOnly = true)
    {
        if (!File.Exists(bigPath))
            throw new FileNotFoundException("找不到指定的 .big 文件。", bigPath);

        using var fs = File.OpenRead(bigPath);
        var entries = BigArchive.ReadEntries(fs);

        var messages = new List<string>();
        var activeStreams = new List<DetectedManifestStream>();
        var emptyStubPrefixes = new List<string>();
        var severity = RepackSeverity.Safe;

        void Escalate(RepackSeverity next)
        {
            if (next > severity) severity = next;
        }

        var manifestEntries = entries
            .Where(e => e.Path.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var claimedStreamPrefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var me in manifestEntries)
        {
            string prefix = me.Path[..^".manifest".Length];
            claimedStreamPrefixes.Add(prefix);

            byte[] raw = BigArchive.ReadEntryBytes(fs, me);
            ManifestBinary parsed = ManifestBinary.Parse(raw);

            if (parsed.Header.BigEndian != 0 || parsed.Header.Version != ManifestBinary.SupportedVersion)
            {
                Escalate(RepackSeverity.Blocked);
                messages.Add($"[拦截] {me.Path} 为不受支持的清单格式（v{parsed.Header.Version}, BigEndian={parsed.Header.BigEndian}），仅支持红警 3 1.12 v6 小端清单。");
                continue;
            }

            if (parsed.Header.AssetCount == 0)
            {
                emptyStubPrefixes.Add(prefix);
                continue;
            }

            // Active non-empty stream
            string cdataDir = prefix + "\\cdata\\";
            int cdataCount = entries.Count(e => e.Path.StartsWith(cdataDir, StringComparison.OrdinalIgnoreCase));

            var typeCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int audioFileCount = 0;
            foreach (var asset in parsed.Assets)
            {
                string t = asset.TypeName;
                typeCounts[t] = typeCounts.TryGetValue(t, out int c) ? c + 1 : 1;
                if (asset.TypeId == ManifestBinary.AudioFileTypeId)
                    audioFileCount++;
            }
            int nonAudioFileCount = parsed.Assets.Count - audioFileCount;

            activeStreams.Add(new DetectedManifestStream(
                me.Path,
                prefix,
                parsed.Header.Version,
                parsed.Assets.Count,
                parsed.ReferencedManifests,
                typeCounts,
                cdataCount,
                audioFileCount,
                nonAudioFileCount));

            if (parsed.ReferencedManifests.Any(r => r.IsPatch))
            {
                Escalate(RepackSeverity.Blocked);
                messages.Add($"[拦截] {me.Path} 包含 Patch 补丁流引用（kind=2），无法直接重定位为独立语音流。");
            }

            if (parsed.ReferencedManifests.Any(r => r.IsReference))
            {
                string refs = string.Join(", ", parsed.ReferencedManifests.Where(r => r.IsReference).Select(r => r.Name));
                messages.Add($"[自动修复] {me.Path} 包含外部清单引用（{refs}），改造时将自动剥离以避免 AdditionalMaps 阶段触发 0x0061D671 崩溃。");
            }

            var blockedTypes = new List<string>();
            var warningTypes = new List<string>();
            foreach (string t in typeCounts.Keys)
            {
                if (IsSafeAudioType(t))
                    continue;
                if (WarningAudioTypes.Contains(t))
                    warningTypes.Add(t);
                else
                    blockedTypes.Add(t);
            }

            if (blockedTypes.Count > 0)
            {
                Escalate(RepackSeverity.Blocked);
                string sample = string.Join(", ", blockedTypes.Take(6));
                messages.Add($"[拦截] {me.Path} 包含非语音资产类型（{sample}），本工具仅改造纯语音包以免破坏大型 Mod 逻辑。");
            }
            else if (pureAudioFileOnly)
            {
                if (audioFileCount == 0)
                {
                    Escalate(RepackSeverity.Blocked);
                    messages.Add($"[拦截] {me.Path} 不含任何 AudioFile 音频资产，纯 AudioFile 模式下剥离事件定义后将为空（如确需保留事件定义，请关闭“仅保留纯 AudioFile”选项）。");
                }
                else if (nonAudioFileCount > 0)
                {
                    string strippedSummary = string.Join(", ", typeCounts
                        .Where(kv => !string.Equals(kv.Key, "AudioFile", StringComparison.OrdinalIgnoreCase))
                        .Select(kv => $"{kv.Key}:{kv.Value}"));
                    messages.Add($"[自动脱毒] {me.Path} 包含 {nonAudioFileCount} 条非 AudioFile 定义（{strippedSummary}），改造时将自动剥离，仅保留 {audioFileCount} 条纯 AudioFile，避免破坏日冕等大型 Mod 的新阵营 EVA 与事件表。");
                }
            }
            else if (warningTypes.Count > 0)
            {
                Escalate(RepackSeverity.Warning);
                messages.Add($"[提示] {me.Path} 包含 {string.Join("/", warningTypes)} 定义（可正常改造；如同时挂载修改了 EVA 逻辑的大型 Mod，建议实机试听确认）。");
            }
        }

        if (activeStreams.Count == 0 && severity != RepackSeverity.Blocked)
        {
            Escalate(RepackSeverity.Blocked);
            messages.Add("[拦截] 未在 .big 中找到包含有效语音资产的非空 .manifest 流。");
        }

        if (emptyStubPrefixes.Count > 0)
        {
            messages.Add($"[自动修复] 检测到 {emptyStubPrefixes.Count} 组 0 资产空壳流（{string.Join(", ", emptyStubPrefixes)}），改造时将全部剔除以防止吞掉主 Mod。");
        }

        // Identify other loose files (e.g. data\mod.str) that will be dropped
        var droppedOthers = new List<string>();
        foreach (var e in entries)
        {
            if (BelongsToAnyStream(e.Path, claimedStreamPrefixes))
                continue;
            droppedOthers.Add(e.Path);
        }

        if (droppedOthers.Count > 0)
        {
            messages.Add($"[自动清理] 将跳过 {droppedOthers.Count} 个非语音流附带文件（如 {string.Join(", ", droppedOthers.Take(3))}），避免与主 Mod 文本/配置冲突。");
        }

        if (severity == RepackSeverity.Safe)
        {
            messages.Add(pureAudioFileOnly
                ? "[通过] 检测通过，可安全脱毒改造为纯净 AudioFile 免槽位 AdditionalMaps 格式。"
                : "[通过] 检测为纯净语音包，可安全改造为免槽位 AdditionalMaps 格式。");
        }

        return new BigInspectionReport(
            bigPath,
            entries.Count,
            severity,
            activeStreams,
            emptyStubPrefixes,
            droppedOthers,
            messages);
    }

    public static BigRepackResult Repack(BigRepackRequest request, IProgress<string>? progress = null)
    {
        var nameCheck = StreamNameValidator.NormalizeAndValidate(request.StreamSuffix);
        if (!nameCheck.IsValid)
            throw new ArgumentException(nameCheck.Error, nameof(request));

        string inFull = Path.GetFullPath(request.InputBigPath);
        string outFull = Path.GetFullPath(request.OutputBigPath);
        if (string.Equals(inFull, outFull, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("输出路径不能与输入 .big 相同，请另存为新文件名以保留原包。");

        progress?.Report($"正在检测输入包：{inFull}");
        var report = Inspect(inFull, request.PureAudioFileOnly);
        if (report.Severity == RepackSeverity.Blocked)
        {
            string reason = string.Join(Environment.NewLine, report.Messages.Where(m => m.StartsWith("[拦截]")));
            throw new InvalidOperationException($"输入包未通过安全检测：{Environment.NewLine}{reason}");
        }

        using var fs = File.OpenRead(inFull);
        var entries = BigArchive.ReadEntries(fs);
        var entryMap = new Dictionary<string, BigEntryInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries)
            entryMap[e.Path] = e;

        var outputEntries = new List<(string Path, byte[] Data)>();
        var outputStreamNames = new List<string>();
        int strippedRefCount = 0;
        int strippedNonAudioAssetCount = 0;

        byte[]? ReadOptionalEntry(string path) =>
            entryMap.TryGetValue(path, out var comp) ? BigArchive.ReadEntryBytes(fs, comp) : null;

        for (int i = 0; i < report.ActiveStreams.Count; i++)
        {
            var stream = report.ActiveStreams[i];
            string targetStreamName = i == 0 ? nameCheck.StreamName : $"{nameCheck.StreamName}_{i + 1}";
            string targetPrefix = $"data\\additionalmaps\\{targetStreamName}";
            outputStreamNames.Add(targetStreamName);

            progress?.Report($"重定位流：{stream.StreamPrefix} -> {targetPrefix}（原始 {stream.AssetCount} 项资产）");

            byte[] rawManifest = BigArchive.ReadEntryBytes(fs, entryMap[stream.ManifestPath]);
            string srcCdataDir = stream.StreamPrefix + "\\cdata\\";
            string dstCdataDir = targetPrefix + "\\cdata\\";
            int copiedCdata = 0;

            bool needsFilter = request.PureAudioFileOnly && stream.NonAudioFileCount > 0;
            if (needsFilter)
            {
                byte[]? rawBin = ReadOptionalEntry(stream.StreamPrefix + ".bin");
                byte[]? rawRelo = ReadOptionalEntry(stream.StreamPrefix + ".relo");
                byte[]? rawImp = ReadOptionalEntry(stream.StreamPrefix + ".imp");

                var filtered = ManifestBinary.FilterStream(
                    rawManifest,
                    rawBin,
                    rawRelo,
                    rawImp,
                    a => a.TypeId == ManifestBinary.AudioFileTypeId);

                if (filtered.KeptAssetCount == 0)
                    throw new InvalidOperationException($"流 {stream.ManifestPath} 过滤后无剩余 AudioFile 资产。");

                strippedRefCount += stream.ReferencedManifests.Count;
                strippedNonAudioAssetCount += filtered.DroppedAssetCount;

                outputEntries.Add((targetPrefix + ".manifest", filtered.ManifestBytes));
                if (filtered.BinBytes is not null)
                    outputEntries.Add((targetPrefix + ".bin", filtered.BinBytes));
                if (filtered.ReloBytes is not null)
                    outputEntries.Add((targetPrefix + ".relo", filtered.ReloBytes));
                if (filtered.ImpBytes is not null)
                    outputEntries.Add((targetPrefix + ".imp", filtered.ImpBytes));

                foreach (var e in entries)
                {
                    if (!e.Path.StartsWith(srcCdataDir, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string rel = e.Path[srcCdataDir.Length..];
                    string cdataName = Path.GetFileName(rel);
                    if (!filtered.KeptCdataFileNames.Contains(cdataName))
                        continue;

                    outputEntries.Add((dstCdataDir + rel, BigArchive.ReadEntryBytes(fs, e)));
                    copiedCdata++;
                }

                progress?.Report($"  已深度脱毒：剥离 {filtered.DroppedAssetCount} 条非 AudioFile 定义，保留 {filtered.KeptAssetCount} 条纯 AudioFile，搬运 {copiedCdata} 个 .cdata 音频块。");
            }
            else
            {
                // 1. Strip ReferencedManifestNameBuffer from .manifest
                byte[] cleanManifest = ManifestBinary.StripReferencedManifestNames(rawManifest);
                strippedRefCount += stream.ReferencedManifests.Count;
                outputEntries.Add((targetPrefix + ".manifest", cleanManifest));

                // 2. Companion .bin / .relo / .imp
                foreach (string ext in new[] { ".bin", ".relo", ".imp" })
                {
                    byte[]? compBytes = ReadOptionalEntry(stream.StreamPrefix + ext);
                    if (compBytes is not null)
                        outputEntries.Add((targetPrefix + ext, compBytes));
                }

                // 3. Companion cdata\* files
                foreach (var e in entries)
                {
                    if (!e.Path.StartsWith(srcCdataDir, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string rel = e.Path[srcCdataDir.Length..];
                    outputEntries.Add((dstCdataDir + rel, BigArchive.ReadEntryBytes(fs, e)));
                    copiedCdata++;
                }

                progress?.Report($"  已搬运 {copiedCdata} 个 .cdata 音频块。");
            }
        }

        int droppedStubFiles = entries.Count(e =>
            report.EmptyStubStreams.Any(stub => IsStreamEntry(e.Path, stub)));

        progress?.Report($"正在写入 BIG4：{outFull}（共 {outputEntries.Count} 条目）...");
        BigArchive.Write(outFull, outputEntries);

        long outSize = new FileInfo(outFull).Length;
        progress?.Report($"改造完成！输出大小：{outSize / 1024.0 / 1024.0:F2} MB，剔除空壳文件 {droppedStubFiles} 个，剥离外部清单引用 {strippedRefCount} 条，剥离非 AudioFile 资产 {strippedNonAudioAssetCount} 条。");

        return new BigRepackResult(
            outFull,
            outputEntries.Count,
            outSize,
            droppedStubFiles,
            strippedRefCount,
            outputStreamNames,
            strippedNonAudioAssetCount);
    }

    private static bool IsSafeAudioType(string typeName)
    {
        return SafeAudioTypes.Contains(typeName)
            || typeName.StartsWith("MusicScript", StringComparison.OrdinalIgnoreCase);
    }

    private static bool BelongsToAnyStream(string entryPath, HashSet<string> prefixes)
    {
        foreach (string p in prefixes)
        {
            if (IsStreamEntry(entryPath, p))
                return true;
        }
        return false;
    }

    private static bool IsStreamEntry(string entryPath, string streamPrefix)
    {
        foreach (string ext in StreamExtensions)
        {
            if (string.Equals(entryPath, streamPrefix + ext, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return entryPath.StartsWith(streamPrefix + "\\cdata\\", StringComparison.OrdinalIgnoreCase);
    }
}
