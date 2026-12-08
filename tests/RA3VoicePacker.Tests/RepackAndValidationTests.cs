using RA3VoicePacker.Core.Formats;
using RA3VoicePacker.Core.Services;
using Xunit;

namespace RA3VoicePacker.Tests;

public sealed class RepackAndValidationTests : IDisposable
{
    private readonly string _tempDir;

    public RepackAndValidationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "RA3VoicePackerTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Theory]
    [InlineData("00_voice01", true, "mapmetadata_00_voice01")]
    [InlineData("zz_voice01", true, "mapmetadata_zz_voice01")]
    [InlineData("mapmetadata_my_eva", true, "mapmetadata_my_eva")]
    [InlineData("mod", false, "")]
    [InlineData("mapmetadata_mod", false, "")]
    [InlineData("global", false, "")]
    [InlineData("bad name!", false, "")]
    [InlineData("", false, "")]
    public void StreamNameValidator_EnforcesRulesAndReservedNames(string input, bool expectedValid, string expectedName)
    {
        var res = StreamNameValidator.NormalizeAndValidate(input);
        Assert.Equal(expectedValid, res.IsValid);
        if (expectedValid)
            Assert.Equal(expectedName, res.StreamName);
    }

    [Theory]
    [InlineData("fnn_3.1", "zz_fnn_3_1")]
    [InlineData("zz_existing", "zz_existing")]
    [InlineData("", "zz_voicepack")]
    [InlineData("mod", "zz_voicepack")]
    public void StreamNameValidator_SuggestSuffix_DefaultsToLexicographicYieldPrefix(string input, string expectedSuffix)
    {
        Assert.Equal(expectedSuffix, StreamNameValidator.SuggestSuffix(input));
    }

    [Fact]
    public void BigRepacker_StripsRefManDetoxesNonAudioDropsEmptyStubsAndRelocatesCdata()
    {
        string inBig = Path.Combine(_tempDir, "in_voice.big");
        string outBig = Path.Combine(_tempDir, "out_voice.big");

        var activeStream = SyntheticManifestBuilder.BuildStream(
            version: 6,
            streamChecksum: 0xAABBCCDDu,
            assets:
            [
                new(ManifestBinary.AudioFileTypeId, 1, 0x53C81E47u, 2, "AudioFile:Aeva_ConComplete", "src.xml", [1, 2, 3], [4], [], []),
                new(0x844D7B9Fu, 9, 0x11223344u, 88, "AudioEvent:Aeva_ConCompleteEvt", "src.xml", [9, 9], [8], [7], [])
            ],
            referencedManifests: [(1, "data\\static.manifest"), (1, "data\\global.manifest")]);

        byte[] emptyStubManifest = SyntheticManifestBuilder.Build(
            version: 6,
            assets: [],
            referencedManifests: [(1, "data\\static.manifest")]);

        BigArchive.Write(inBig,
        [
            (@"data\mod.manifest", emptyStubManifest),
            (@"data\mod.bin", [0, 0]),
            (@"data\mod.relo", [0, 0]),
            (@"data\mod.imp", [0, 0]),
            (@"data\mod.str", "STR"u8.ToArray()),
            (@"data\additionalmaps\mapmetadata_mod.manifest", activeStream.Manifest),
            (@"data\additionalmaps\mapmetadata_mod.bin", activeStream.Bin),
            (@"data\additionalmaps\mapmetadata_mod.relo", activeStream.Relo),
            (@"data\additionalmaps\mapmetadata_mod.imp", activeStream.Imp),
            (@"data\additionalmaps\mapmetadata_mod\cdata\166b084d.53c81e47.00000001.00000002.cdata", [9, 8, 7, 6]),
            (@"data\additionalmaps\mapmetadata_mod\cdata\844d7b9f.11223344.00000009.00000058.cdata", [5, 5, 5])
        ]);

        var report = BigRepacker.Inspect(inBig);
        Assert.Equal(RepackSeverity.Safe, report.Severity);
        Assert.Single(report.ActiveStreams);
        Assert.Equal(1, report.ActiveStreams[0].AudioFileCount);
        Assert.Equal(1, report.ActiveStreams[0].NonAudioFileCount);
        Assert.Single(report.EmptyStubStreams);
        Assert.Contains(@"data\mod.str", report.DroppedOtherFiles);

        var result = BigRepacker.Repack(new BigRepackRequest(inBig, outBig, "zz_clean_test"));
        Assert.Equal(5, result.OutputEntryCount);
        Assert.Equal(4, result.DroppedStubFileCount);
        Assert.Equal(2, result.StrippedReferenceCount);
        Assert.Equal(1, result.StrippedNonAudioAssetCount);
        Assert.Equal(["mapmetadata_zz_clean_test"], result.OutputStreamNames);

        using var outFs = File.OpenRead(outBig);
        var outEntries = BigArchive.ReadEntries(outFs);
        Assert.DoesNotContain(outEntries, e => e.Path.StartsWith(@"data\mod.", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(outEntries, e => e.Path.Equals(@"data\additionalmaps\mapmetadata_zz_clean_test\cdata\166b084d.53c81e47.00000001.00000002.cdata", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(outEntries, e => e.Path.Contains("844d7b9f", StringComparison.OrdinalIgnoreCase));

        var outManifestEntry = outEntries.Single(e => e.Path.Equals(@"data\additionalmaps\mapmetadata_zz_clean_test.manifest", StringComparison.OrdinalIgnoreCase));
        var parsedOut = ManifestBinary.Parse(BigArchive.ReadEntryBytes(outFs, outManifestEntry));
        Assert.Equal(0u, parsedOut.Header.ReferencedManifestNameBufferSize);
        Assert.Empty(parsedOut.ReferencedManifests);
        Assert.Single(parsedOut.Assets);
        Assert.Equal("AudioFile:Aeva_ConComplete", parsedOut.Assets[0].Name);

        Assert.Equal(RepackSeverity.Safe, BigRepacker.Inspect(outBig).Severity);
    }

    [Fact]
    public void BigRepacker_BlocksNonAudioAndPatchAndV7Streams()
    {
        // Non-audio GameObject pack
        string goBig = Path.Combine(_tempDir, "go.big");
        BigArchive.Write(goBig,
        [
            (@"data\mod.manifest", SyntheticManifestBuilder.Build(6, [("GameObject:AlliedTank", "t.xml")], []))
        ]);
        Assert.Equal(RepackSeverity.Blocked, BigRepacker.Inspect(goBig).Severity);

        // kind=2 Patch stream
        string patchBig = Path.Combine(_tempDir, "patch.big");
        BigArchive.Write(patchBig,
        [
            (@"data\mod.manifest", SyntheticManifestBuilder.Build(6, [("AudioFile:Aeva_UnitLost", "a.xml")], [(2, "data\\audio.manifest")]))
        ]);
        Assert.Equal(RepackSeverity.Blocked, BigRepacker.Inspect(patchBig).Severity);

        // v7 manifest
        string v7Big = Path.Combine(_tempDir, "v7.big");
        BigArchive.Write(v7Big,
        [
            (@"data\mod.manifest", SyntheticManifestBuilder.Build(7, [], []))
        ]);
        Assert.Equal(RepackSeverity.Blocked, BigRepacker.Inspect(v7Big).Severity);
    }

    [Fact]
    public void BigRepacker_DetoxifiesEvaEventByDefaultAndWarnsWhenKept()
    {
        string evaBig = Path.Combine(_tempDir, "eva.big");
        BigArchive.Write(evaBig,
        [
            (@"data\mod.manifest", SyntheticManifestBuilder.Build(6, [("AudioFile:Aeva_UnitLost", "a.xml"), ("EvaEvent:UnitLost", "e.xml")], []))
        ]);

        // Default pureAudioFileOnly=true: Safe with [自动脱毒]
        var pureReport = BigRepacker.Inspect(evaBig, pureAudioFileOnly: true);
        Assert.Equal(RepackSeverity.Safe, pureReport.Severity);
        Assert.Contains(pureReport.Messages, m => m.StartsWith("[自动脱毒]"));

        // pureAudioFileOnly=false: Warning
        var keepReport = BigRepacker.Inspect(evaBig, pureAudioFileOnly: false);
        Assert.Equal(RepackSeverity.Warning, keepReport.Severity);

        // Stream with zero AudioFile entries is blocked in pureAudioFileOnly=true mode
        string onlyEvaBig = Path.Combine(_tempDir, "only_eva.big");
        BigArchive.Write(onlyEvaBig,
        [
            (@"data\mod.manifest", SyntheticManifestBuilder.Build(6, [("EvaEvent:UnitLost", "e.xml")], []))
        ]);
        Assert.Equal(RepackSeverity.Blocked, BigRepacker.Inspect(onlyEvaBig, pureAudioFileOnly: true).Severity);
    }

    [Fact]
    public void SkudefHelper_PrependsAfterModGameCreatesBackupOnceAndIsIdempotent()
    {
        string skudef = Path.Combine(_tempDir, "SampleMod_1.0.skudef");
        string big = Path.Combine(_tempDir, "MyVoice.big");
        File.WriteAllLines(skudef, ["mod-game 1.12", "add-big SampleMod_1.0.big"]);
        File.WriteAllBytes(big, [0]);

        var first = SkudefHelper.AttachBig(skudef, big);
        Assert.True(first.Modified);
        Assert.Equal("add-big MyVoice.big", first.AddedLine);
        Assert.Null(first.Warning);
        Assert.True(File.Exists(skudef + ".bak"));

        string[] lines = File.ReadAllLines(skudef);
        Assert.Equal(["mod-game 1.12", "add-big MyVoice.big", "add-big SampleMod_1.0.big"], lines);

        var second = SkudefHelper.AttachBig(skudef, big);
        Assert.False(second.Modified);
        Assert.Equal(3, File.ReadAllLines(skudef).Length);
    }

    [Theory]
    [InlineData("chinese_t", "chinese_t")]
    [InlineData("Chinese (Traditional)", "chinese_t")]
    [InlineData("zh-TW", "chinese_t")]
    [InlineData("chinese_s", "chinese_s")]
    [InlineData("Chinese (Simplified)", "chinese_s")]
    [InlineData("zh_CN", "chinese_s")]
    [InlineData("English (US)", "english")]
    [InlineData("en-US", "english")]
    [InlineData("Russian", "russian")]
    [InlineData("ru_RU", "russian")]
    [InlineData("  ", null)]
    [InlineData(null, null)]
    public void SkudefHelper_NormalizeLanguageCode_MapsCommonVariants(string? raw, string? expected)
    {
        Assert.Equal(expected, SkudefHelper.NormalizeLanguageCode(raw));
    }

    [Fact]
    public void SkudefHelper_ResolveGame112Skudef_HandlesExactNormalizedMissingAndIgnoresBak()
    {
        string emptyDir = Path.Combine(_tempDir, "empty_game");
        Directory.CreateDirectory(emptyDir);
        File.WriteAllText(Path.Combine(emptyDir, "ra3_english_1.0.SkuDef"), "set-exe Data\\ra3_1.0.game\n");
        var no112 = SkudefHelper.ResolveGame112Skudef(emptyDir, new RegistryLanguageInfo("english", "english", "test"));
        Assert.False(no112.IsValidGameDirectory);
        Assert.False(no112.MatchedRegistryLanguage);

        string gameDir = Path.Combine(_tempDir, "ra3_game");
        Directory.CreateDirectory(gameDir);
        string zhtSku = Path.Combine(gameDir, "RA3_chinese_t_1.12.SkuDef");
        string engSku = Path.Combine(gameDir, "RA3_english_1.12.SkuDef");
        File.WriteAllLines(zhtSku, ["set-exe Data\\RA3_1.12.game", "add-big Data\\Maps12.big", "add-config RA3_chinese_t_1.11.SkuDef"]);
        File.WriteAllLines(engSku, ["add-config RA3_english_1.11.SkuDef", "set-exe Data\\RA3_1.12.game"]);
        // Backup files must never be parsed as language candidates
        File.WriteAllText(Path.Combine(gameDir, "RA3_russian_1.12.SkuDef.bak"), "set-exe Data\\RA3_1.12.game\n");

        var exact = SkudefHelper.ResolveGame112Skudef(gameDir, new RegistryLanguageInfo("chinese_t", "chinese_t", "HKCU"));
        Assert.True(exact.IsValidGameDirectory);
        Assert.True(exact.MatchedRegistryLanguage);
        Assert.Equal(Path.GetFullPath(zhtSku), exact.SelectedSkudefPath);
        Assert.Equal(2, exact.AvailableSkudefs.Count);
        Assert.DoesNotContain(exact.AvailableSkudefs, c => c.FileName.EndsWith(".bak", StringComparison.OrdinalIgnoreCase));

        var normalized = SkudefHelper.ResolveGame112Skudef(gameDir, new RegistryLanguageInfo("English (US)", "english", "HKLM(32)"));
        Assert.True(normalized.IsValidGameDirectory);
        Assert.True(normalized.MatchedRegistryLanguage);
        Assert.Equal(Path.GetFullPath(engSku), normalized.SelectedSkudefPath);

        var missingLang = SkudefHelper.ResolveGame112Skudef(gameDir, new RegistryLanguageInfo("Russian", "russian", "HKLM(32)"));
        Assert.True(missingLang.IsValidGameDirectory);
        Assert.False(missingLang.MatchedRegistryLanguage);
        Assert.Null(missingLang.SelectedSkudefPath);
        Assert.Equal(2, missingLang.AvailableSkudefs.Count);

        var noRegistry = SkudefHelper.ResolveGame112Skudef(gameDir, new RegistryLanguageInfo(null, null, null));
        Assert.True(noRegistry.IsValidGameDirectory);
        Assert.False(noRegistry.MatchedRegistryLanguage);
        Assert.Null(noRegistry.SelectedSkudefPath);
    }

    [Fact]
    public void SkudefHelper_AttachBigTo112Skudefs_InsertsBeforeAddBigOrAddConfigWithBackupAndWarnings()
    {
        string gameDir = Path.Combine(_tempDir, "ra3_attach");
        string dataDir = Path.Combine(gameDir, "Data");
        Directory.CreateDirectory(dataDir);

        string zhtSku = Path.Combine(gameDir, "RA3_chinese_t_1.12.SkuDef");
        string engSku = Path.Combine(gameDir, "RA3_english_1.12.SkuDef");
        File.WriteAllLines(zhtSku, ["set-exe Data\\RA3_1.12.game", "add-big Data\\Evil_EVA_EN.big", "add-config RA3_chinese_t_1.11.SkuDef"]);
        File.WriteAllLines(engSku, ["add-config RA3_english_1.11.SkuDef", "set-exe Data\\RA3_1.12.game", "add-big Data\\Maps12.big"]);

        string voiceBig = Path.Combine(dataDir, "MyVoice.big");
        File.WriteAllBytes(voiceBig, [1, 2, 3]);

        // Set-exe first template: inserts after set-exe and before existing add-big
        var zhtRes = SkudefHelper.AttachBigToGameDirectory(
            gameDir,
            voiceBig,
            new RegistryLanguageInfo("chinese_t", "chinese_t", "HKCU"));
        Assert.True(zhtRes.Modified);
        Assert.Equal(@"add-big Data\MyVoice.big", zhtRes.AddedLine);
        Assert.Null(zhtRes.Warning);
        Assert.True(File.Exists(zhtSku + ".bak"));
        Assert.Equal(
            ["set-exe Data\\RA3_1.12.game", @"add-big Data\MyVoice.big", "add-big Data\\Evil_EVA_EN.big", "add-config RA3_chinese_t_1.11.SkuDef"],
            File.ReadAllLines(zhtSku));

        // Idempotent on second call (also tolerate forward slash)
        var zhtResAgain = SkudefHelper.AttachBigToGameDirectory(
            gameDir,
            voiceBig,
            new RegistryLanguageInfo("Chinese (Traditional)", "chinese_t", "HKLM(32)"));
        Assert.False(zhtResAgain.Modified);

        // add-config first template: inserts before add-config at index 0
        var engRes = SkudefHelper.AttachBigToGameDirectory(
            gameDir,
            voiceBig,
            new RegistryLanguageInfo("English (US)", "english", "HKLM(32)"));
        Assert.True(engRes.Modified);
        Assert.Equal(
            [@"add-big Data\MyVoice.big", "add-config RA3_english_1.11.SkuDef", "set-exe Data\\RA3_1.12.game", "add-big Data\\Maps12.big"],
            File.ReadAllLines(engSku));

        // Non-ASCII filename emits compatibility warning
        string cnBig = Path.Combine(dataDir, "中文语音.big");
        File.WriteAllBytes(cnBig, [1]);
        var warnRes = SkudefHelper.AttachBig(engSku, cnBig);
        Assert.True(warnRes.Modified);
        Assert.NotNull(warnRes.Warning);
    }
}
