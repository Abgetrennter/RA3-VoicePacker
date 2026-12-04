using System.Text;

namespace RA3VoicePacker.Core.Services;

public sealed record SkudefAttachResult(
    bool Modified,
    string SkudefPath,
    string? BackupPath,
    string AddedLine,
    string Message);

/// <summary>
/// Safely appends/prepends an add-big line into a target RA3 Mod .skudef with automatic .bak backup.
/// </summary>
public static class SkudefHelper
{
    public static SkudefAttachResult AttachBig(string skudefPath, string bigPath)
    {
        string skudefFull = Path.GetFullPath(skudefPath);
        if (!File.Exists(skudefFull))
            throw new FileNotFoundException("找不到指定的 .skudef 文件。", skudefFull);

        string bigFull = Path.GetFullPath(bigPath);
        string skudefDir = Path.GetDirectoryName(skudefFull)!;

        string bigRef;
        string bigDir = Path.GetDirectoryName(bigFull)!;
        if (string.Equals(skudefDir, bigDir, StringComparison.OrdinalIgnoreCase))
        {
            bigRef = Path.GetFileName(bigFull);
        }
        else if (bigFull.StartsWith(skudefDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            bigRef = Path.GetRelativePath(skudefDir, bigFull);
        }
        else
        {
            bigRef = bigFull;
        }

        string lineToAdd = $"add-big {bigRef}";
        var lines = File.ReadAllLines(skudefFull, Encoding.UTF8).ToList();

        bool alreadyPresent = lines.Any(l =>
            string.Equals(l.Trim(), lineToAdd, StringComparison.OrdinalIgnoreCase));

        if (alreadyPresent)
        {
            return new SkudefAttachResult(
                Modified: false,
                SkudefPath: skudefFull,
                BackupPath: null,
                AddedLine: lineToAdd,
                Message: $"目标 .skudef 已包含 '{lineToAdd}'，未重复写入。");
        }

        string backupPath = skudefFull + ".bak";
        string? createdBackup = null;
        if (!File.Exists(backupPath))
        {
            File.Copy(skudefFull, backupPath, overwrite: false);
            createdBackup = backupPath;
        }

        // Keep mod-game at the top if present; insert add-big immediately after it so
        // this voice pack mounts ahead of main Mod archives.
        int insertIndex = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            string trimmed = lines[i].Trim();
            if (trimmed.StartsWith("mod-game", StringComparison.OrdinalIgnoreCase))
            {
                insertIndex = i + 1;
                break;
            }
        }

        lines.Insert(insertIndex, lineToAdd);
        File.WriteAllLines(skudefFull, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        string msg = createdBackup is not null
            ? $"已写入 '{lineToAdd}' 到 {Path.GetFileName(skudefFull)}（已自动备份原文件至 {Path.GetFileName(createdBackup)}）。"
            : $"已写入 '{lineToAdd}' 到 {Path.GetFileName(skudefFull)}（保留已有 .bak 备份）。";

        return new SkudefAttachResult(true, skudefFull, createdBackup, lineToAdd, msg);
    }
}
