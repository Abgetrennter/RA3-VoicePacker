using System.Text;
using System.Text.RegularExpressions;

namespace RA3VoicePacker.Core.Services;

public readonly record struct StreamNameValidationResult(bool IsValid, string StreamName, string Error);

/// <summary>
/// Validates and normalizes custom AdditionalMaps stream names (mapmetadata_&lt;suffix&gt;).
/// Prevents collisions with reserved engine/mod names such as mapmetadata_mod or mapmetadata_global.
/// </summary>
public static partial class StreamNameValidator
{
    public const string Prefix = "mapmetadata_";

    private static readonly HashSet<string> ReservedSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "mod",
        "global",
        "static",
        "audio",
        "locale",
        "worldbuilder",
        "mapmetadata",
        "mod_l",
        "mod_m"
    };

    [GeneratedRegex("^[a-z0-9_]{1,48}$")]
    private static partial Regex SuffixRegex();

    public static StreamNameValidationResult NormalizeAndValidate(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
            return new StreamNameValidationResult(false, string.Empty, "请输入专属流名称后缀（例如 zz_my_voice）。");

        string s = rawInput.Trim().ToLowerInvariant();
        if (s.StartsWith(Prefix, StringComparison.Ordinal))
            s = s[Prefix.Length..];

        if (string.IsNullOrEmpty(s))
            return new StreamNameValidationResult(false, string.Empty, "流名称后缀不能为空。");

        if (!SuffixRegex().IsMatch(s))
            return new StreamNameValidationResult(false, string.Empty, "流名称后缀仅允许 ASCII 字母、数字和下划线（长度 1-48）。");

        if (ReservedSuffixes.Contains(s))
            return new StreamNameValidationResult(false, string.Empty, $"禁止使用保留名称 '{Prefix}{s}'，否则会与游戏或主 Mod 同路径冲突。");

        return new StreamNameValidationResult(true, Prefix + s, string.Empty);
    }

    public static string SuggestSuffix(string? sourceName)
    {
        if (string.IsNullOrWhiteSpace(sourceName))
            return "zz_voicepack";

        var sb = new StringBuilder();
        bool prevUnderscore = false;
        foreach (char c in sourceName.Trim().ToLowerInvariant())
        {
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
            {
                sb.Append(c);
                prevUnderscore = false;
            }
            else if (!prevUnderscore && sb.Length > 0)
            {
                sb.Append('_');
                prevUnderscore = true;
            }
        }

        string cleaned = sb.ToString().Trim('_');
        if (cleaned.StartsWith(Prefix, StringComparison.Ordinal))
            cleaned = cleaned[Prefix.Length..].Trim('_');

        if (string.IsNullOrEmpty(cleaned) || ReservedSuffixes.Contains(cleaned))
            cleaned = "voicepack";

        if (!cleaned.StartsWith("zz_", StringComparison.Ordinal))
            cleaned = "zz_" + cleaned;

        if (cleaned.Length > 40)
            cleaned = cleaned[..40].TrimEnd('_');

        return cleaned;
    }
}
