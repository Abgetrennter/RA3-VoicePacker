using System.Text;
using Microsoft.Win32;

namespace RA3VoicePacker.Core.Services;

public sealed record RegistryLanguageInfo(
    string? RawValue,
    string? NormalizedCode,
    string? Source);

public sealed record GameSkudefCandidate(
    string LanguageCode,
    string FileName,
    string FullPath)
{
    public string DisplayLabel => $"{LanguageCode} — {FileName}";
}

public sealed record GameSkudefResolution(
    bool IsValidGameDirectory,
    bool MatchedRegistryLanguage,
    string GameDirectory,
    RegistryLanguageInfo RegistryLanguage,
    string? SelectedSkudefPath,
    IReadOnlyList<GameSkudefCandidate> AvailableSkudefs,
    string Message);

public sealed record SkudefAttachResult(
    bool Modified,
    string SkudefPath,
    string? BackupPath,
    string AddedLine,
    string Message,
    string? Warning = null);

/// <summary>
/// Resolves RA3 1.12 game root &amp; registry language SkuDef targets and safely injects
/// add-big lines with automatic one-time .bak backup.
/// </summary>
public static class SkudefHelper
{
    public const string GameRegistrySubKey = @"Software\Electronic Arts\Electronic Arts\Red Alert 3";
    private const string RetailSkuDefPrefix = "RA3_";
    private const string RetailSkuDefSuffix = "_1.12.SkuDef";

    private static readonly Dictionary<string, string> LanguageNormalizationMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["english"] = "english",
        ["english (us)"] = "english",
        ["english (uk)"] = "english",
        ["en_us"] = "english",
        ["en-us"] = "english",
        ["en_gb"] = "english",
        ["en-gb"] = "english",
        ["en"] = "english",
        ["chinese_t"] = "chinese_t",
        ["chinese (traditional)"] = "chinese_t",
        ["traditional chinese"] = "chinese_t",
        ["zh_tw"] = "chinese_t",
        ["zh-tw"] = "chinese_t",
        ["zh_hk"] = "chinese_t",
        ["zh-hk"] = "chinese_t",
        ["chinese_s"] = "chinese_s",
        ["chinese (simplified)"] = "chinese_s",
        ["simplified chinese"] = "chinese_s",
        ["zh_cn"] = "chinese_s",
        ["zh-cn"] = "chinese_s",
        ["russian"] = "russian",
        ["ru_ru"] = "russian",
        ["ru-ru"] = "russian",
        ["ru"] = "russian",
        ["german"] = "german",
        ["de_de"] = "german",
        ["de-de"] = "german",
        ["de"] = "german",
        ["french"] = "french",
        ["fr_fr"] = "french",
        ["fr-fr"] = "french",
        ["fr"] = "french",
        ["spanish"] = "spanish",
        ["es_es"] = "spanish",
        ["es-es"] = "spanish",
        ["es"] = "spanish",
        ["italian"] = "italian",
        ["it_it"] = "italian",
        ["it-it"] = "italian",
        ["it"] = "italian",
        ["japanese"] = "japanese",
        ["ja_jp"] = "japanese",
        ["ja-jp"] = "japanese",
        ["ja"] = "japanese",
        ["korean"] = "korean",
        ["ko_kr"] = "korean",
        ["ko-kr"] = "korean",
        ["ko"] = "korean",
        ["polish"] = "polish",
        ["pl_pl"] = "polish",
        ["pl-pl"] = "polish",
        ["pl"] = "polish",
        ["czech"] = "czech",
        ["cs_cz"] = "czech",
        ["cs-cz"] = "czech",
        ["hungarian"] = "hungarian",
        ["hu_hu"] = "hungarian",
        ["hu-hu"] = "hungarian",
        ["thai"] = "thai",
        ["th_th"] = "thai",
        ["th-th"] = "thai",
    };

    public static string? TryDetectGameDirectoryFromRegistry()
    {
        if (!OperatingSystem.IsWindows())
            return null;

        (RegistryHive Hive, RegistryView View)[] probes =
        [
            (RegistryHive.LocalMachine, RegistryView.Registry32),
            (RegistryHive.LocalMachine, RegistryView.Registry64),
            (RegistryHive.CurrentUser, RegistryView.Default),
        ];

        foreach (var (hive, view) in probes)
        {
            string? raw = TryReadRegistryString(hive, view, GameRegistrySubKey, "Install Dir");
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            string trimmed = raw.Trim().Trim('"').TrimEnd('\\', '/');
            if (string.IsNullOrWhiteSpace(trimmed))
                continue;

            try
            {
                string fullDir = Path.GetFullPath(trimmed);
                if (Directory.Exists(fullDir) && Scan112Skudefs(fullDir).Count > 0)
                    return fullDir;
            }
            catch
            {
                // Ignore malformed paths in registry and continue probing.
            }
        }

        return null;
    }

    public static RegistryLanguageInfo ReadRegistryLanguage()
    {
        if (!OperatingSystem.IsWindows())
            return new RegistryLanguageInfo(null, null, null);

        (RegistryHive Hive, RegistryView View, string ValueName, string Source)[] probes =
        [
            (RegistryHive.CurrentUser, RegistryView.Default, "Language", @"HKCU\...\Red Alert 3\Language"),
            (RegistryHive.LocalMachine, RegistryView.Registry32, "Language", @"HKLM(32)\...\Red Alert 3\Language"),
            (RegistryHive.LocalMachine, RegistryView.Registry64, "Language", @"HKLM(64)\...\Red Alert 3\Language"),
            (RegistryHive.LocalMachine, RegistryView.Registry32, "Locale", @"HKLM(32)\...\Red Alert 3\Locale"),
            (RegistryHive.LocalMachine, RegistryView.Registry64, "Locale", @"HKLM(64)\...\Red Alert 3\Locale"),
        ];

        foreach (var (hive, view, valueName, source) in probes)
        {
            string? raw = TryReadRegistryString(hive, view, GameRegistrySubKey, valueName);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                string cleaned = raw.Trim();
                return new RegistryLanguageInfo(cleaned, NormalizeLanguageCode(cleaned), source);
            }
        }

        return new RegistryLanguageInfo(null, null, null);
    }

    public static string? NormalizeLanguageCode(string? rawLanguage)
    {
        if (string.IsNullOrWhiteSpace(rawLanguage))
            return null;

        string trimmed = rawLanguage.Trim();
        if (LanguageNormalizationMap.TryGetValue(trimmed, out string? mapped))
            return mapped;

        return trimmed.ToLowerInvariant();
    }

    public static IReadOnlyList<GameSkudefCandidate> Scan112Skudefs(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
            return Array.Empty<GameSkudefCandidate>();

        string fullDir = Path.GetFullPath(gameDirectory);
        var list = new List<GameSkudefCandidate>();

        foreach (string path in Directory.EnumerateFiles(fullDir, "RA3_*_1.12.SkuDef", SearchOption.TopDirectoryOnly))
        {
            string fileName = Path.GetFileName(path);
            if (!fileName.StartsWith(RetailSkuDefPrefix, StringComparison.OrdinalIgnoreCase) ||
                !fileName.EndsWith(RetailSkuDefSuffix, StringComparison.OrdinalIgnoreCase) ||
                fileName.Length <= RetailSkuDefPrefix.Length + RetailSkuDefSuffix.Length)
            {
                continue;
            }

            string languageCode = fileName[RetailSkuDefPrefix.Length..^RetailSkuDefSuffix.Length];
            if (string.IsNullOrWhiteSpace(languageCode))
                continue;

            list.Add(new GameSkudefCandidate(languageCode, fileName, Path.GetFullPath(path)));
        }

        return list
            .OrderBy(static c => GetLanguageSortRank(c.LanguageCode))
            .ThenBy(static c => c.LanguageCode, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static GameSkudefResolution ResolveGame112Skudef(
        string gameDirectory,
        RegistryLanguageInfo? registryOverride = null)
    {
        var regLang = registryOverride ?? ReadRegistryLanguage();

        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
        {
            return new GameSkudefResolution(
                IsValidGameDirectory: false,
                MatchedRegistryLanguage: false,
                GameDirectory: gameDirectory?.Trim() ?? string.Empty,
                RegistryLanguage: regLang,
                SelectedSkudefPath: null,
                AvailableSkudefs: Array.Empty<GameSkudefCandidate>(),
                Message: "请定位有效的 RA3 1.12 游戏根目录（包含 RA3_*_1.12.SkuDef）。");
        }

        string fullDir = Path.GetFullPath(gameDirectory.Trim());
        var candidates = Scan112Skudefs(fullDir);
        if (candidates.Count == 0)
        {
            return new GameSkudefResolution(
                IsValidGameDirectory: false,
                MatchedRegistryLanguage: false,
                GameDirectory: fullDir,
                RegistryLanguage: regLang,
                SelectedSkudefPath: null,
                AvailableSkudefs: candidates,
                Message: "该目录中未找到任何 RA3_*_1.12.SkuDef，请确认选择的是红色警戒 3（1.12）游戏根目录。");
        }

        GameSkudefCandidate? matched = null;
        if (!string.IsNullOrWhiteSpace(regLang.RawValue))
        {
            matched = candidates.FirstOrDefault(c =>
                string.Equals(c.LanguageCode, regLang.RawValue, StringComparison.OrdinalIgnoreCase));
        }
        if (matched is null && !string.IsNullOrWhiteSpace(regLang.NormalizedCode))
        {
            matched = candidates.FirstOrDefault(c =>
                string.Equals(c.LanguageCode, regLang.NormalizedCode, StringComparison.OrdinalIgnoreCase));
        }

        if (matched is not null)
        {
            string sourceText = string.IsNullOrWhiteSpace(regLang.Source) ? "注册表" : regLang.Source;
            string langText = string.Equals(regLang.RawValue, matched.LanguageCode, StringComparison.OrdinalIgnoreCase)
                ? matched.LanguageCode
                : $"{regLang.RawValue} -> {matched.LanguageCode}";

            return new GameSkudefResolution(
                IsValidGameDirectory: true,
                MatchedRegistryLanguage: true,
                GameDirectory: fullDir,
                RegistryLanguage: regLang,
                SelectedSkudefPath: matched.FullPath,
                AvailableSkudefs: candidates,
                Message: $"已命中注册表语言 [{langText}]（来源：{sourceText}）-> 将备份并写入 {matched.FileName}");
        }

        string availableNames = string.Join("、", candidates.Select(c => c.FileName));
        string regDesc = string.IsNullOrWhiteSpace(regLang.RawValue)
            ? "未从注册表读取到 RA3 语言类型（可能是免安装绿色版）"
            : $"注册表语言为 '{regLang.RawValue}'（来源：{regLang.Source ?? "注册表"}），但游戏根目录无对应 1.12 配置";

        return new GameSkudefResolution(
            IsValidGameDirectory: true,
            MatchedRegistryLanguage: false,
            GameDirectory: fullDir,
            RegistryLanguage: regLang,
            SelectedSkudefPath: null,
            AvailableSkudefs: candidates,
            Message: $"{regDesc}。请在下方手动选择目标配置（检测到：{availableNames}）。");
    }

    public static SkudefAttachResult AttachBigToGameDirectory(
        string gameDirectory,
        string bigPath,
        RegistryLanguageInfo? registryOverride = null)
    {
        var resolution = ResolveGame112Skudef(gameDirectory, registryOverride);
        if (!resolution.IsValidGameDirectory || !resolution.MatchedRegistryLanguage || string.IsNullOrEmpty(resolution.SelectedSkudefPath))
            throw new InvalidOperationException(resolution.Message);

        return AttachBig(resolution.SelectedSkudefPath, bigPath);
    }

    public static SkudefAttachResult AttachBig(string skudefPath, string bigPath)
    {
        string skudefFull = Path.GetFullPath(skudefPath);
        if (!File.Exists(skudefFull))
            throw new FileNotFoundException("找不到指定的 .skudef 文件。", skudefFull);

        string bigFull = Path.GetFullPath(bigPath);
        string skudefDir = Path.GetDirectoryName(skudefFull)!;
        string bigDir = Path.GetDirectoryName(bigFull)!;

        string bigRef;
        if (string.Equals(skudefDir, bigDir, StringComparison.OrdinalIgnoreCase))
        {
            bigRef = Path.GetFileName(bigFull);
        }
        else if (bigFull.StartsWith(skudefDir.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            bigRef = Path.GetRelativePath(skudefDir, bigFull).Replace('/', '\\');
        }
        else
        {
            bigRef = bigFull;
        }

        string? warning = BuildPathWarning(bigRef);
        string lineToAdd = $"add-big {bigRef}";
        string normalizedTargetRef = bigRef.Replace('/', '\\');

        var lines = File.ReadAllLines(skudefFull, Encoding.UTF8).ToList();

        bool alreadyPresent = lines.Any(l => IsMatchingAddBigLine(l, normalizedTargetRef));
        if (alreadyPresent)
        {
            return new SkudefAttachResult(
                Modified: false,
                SkudefPath: skudefFull,
                BackupPath: null,
                AddedLine: lineToAdd,
                Message: $"目标 {Path.GetFileName(skudefFull)} 已包含 '{lineToAdd}'，未重复写入。",
                Warning: warning);
        }

        string backupPath = skudefFull + ".bak";
        string? createdBackup = null;

        try
        {
            if (!File.Exists(backupPath))
            {
                File.Copy(skudefFull, backupPath, overwrite: false);
                createdBackup = backupPath;
            }

            int insertIndex = FindInsertIndex(lines);
            lines.Insert(insertIndex, lineToAdd);
            File.WriteAllLines(skudefFull, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new UnauthorizedAccessException(
                $"写入 {Path.GetFileName(skudefFull)} 失败（权限不足）。请检查游戏目录只读/权限设置，或以管理员身份运行本工具。",
                ex);
        }

        string msg = createdBackup is not null
            ? $"已写入 '{lineToAdd}' 到 {Path.GetFileName(skudefFull)}（已自动备份原文件至 {Path.GetFileName(createdBackup)}）。"
            : $"已写入 '{lineToAdd}' 到 {Path.GetFileName(skudefFull)}（保留已有 .bak 备份）。";

        return new SkudefAttachResult(true, skudefFull, createdBackup, lineToAdd, msg, warning);
    }

    private static int FindInsertIndex(IReadOnlyList<string> lines)
    {
        for (int i = 0; i < lines.Count; i++)
        {
            string trimmed = lines[i].TrimStart();
            if (StartsWithDirective(trimmed, "add-big") || StartsWithDirective(trimmed, "add-config"))
                return i;
        }

        int afterHeaderIndex = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            string trimmed = lines[i].TrimStart();
            if (StartsWithDirective(trimmed, "set-exe") || StartsWithDirective(trimmed, "mod-game"))
                afterHeaderIndex = i + 1;
        }

        return afterHeaderIndex >= 0 ? afterHeaderIndex : lines.Count;
    }

    private static bool StartsWithDirective(string trimmedLine, string directive)
    {
        if (!trimmedLine.StartsWith(directive, StringComparison.OrdinalIgnoreCase))
            return false;

        return trimmedLine.Length > directive.Length && char.IsWhiteSpace(trimmedLine[directive.Length]);
    }

    private static bool IsMatchingAddBigLine(string rawLine, string normalizedTargetRef)
    {
        string trimmed = rawLine.Trim();
        if (!StartsWithDirective(trimmed, "add-big"))
            return false;

        string value = trimmed["add-big".Length..].Trim().Replace('/', '\\');
        return string.Equals(value, normalizedTargetRef, StringComparison.OrdinalIgnoreCase);
    }

    private static string? BuildPathWarning(string bigRef)
    {
        bool hasNonAscii = bigRef.Any(c => c > 127);
        bool tooLong = Encoding.UTF8.GetByteCount(bigRef) > 240;

        if (!hasNonAscii && !tooLong)
            return null;

        return "提示：语音包引用路径包含非 ASCII 字符或长度超过 240 字节，RA3 1.12 引擎存在 ANSI 与 256 字节路径上限，建议将 .big 放到游戏根目录 Data\\ 下并使用纯英文文件名。";
    }

    private static string? TryReadRegistryString(
        RegistryHive hive,
        RegistryView view,
        string subKeyPath,
        string valueName)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var subKey = baseKey.OpenSubKey(subKeyPath, writable: false);
            return subKey?.GetValue(valueName) as string;
        }
        catch
        {
            return null;
        }
    }

    private static int GetLanguageSortRank(string code) => code.ToLowerInvariant() switch
    {
        "chinese_t" => 0,
        "chinese_s" => 1,
        "english" => 2,
        _ => 3
    };
}
