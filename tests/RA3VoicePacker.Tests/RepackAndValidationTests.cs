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

    [Fact]
    public void BigRepacker_StripsRefManDropsEmptyStubsAndRelocatesCdata()
    {
        string inBig = Path.Combine(_tempDir, "in_voice.big");
        string outBig = Path.Combine(_tempDir, "out_voice.big");

        byte[] activeManifest = SyntheticManifestBuilder.Build(
            version: 6,
            assets:
            [
                ("AudioFile:Aeva_ConComplete", "src.xml"),
                ("AudioEvent:Aeva_ConCompleteEvt", "src.xml")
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
            (@"data\additionalmaps\mapmetadata_mod.manifest", activeManifest),
            (@"data\additionalmaps\mapmetadata_mod.bin", [1, 2, 3]),
            (@"data\additionalmaps\mapmetadata_mod.relo", [4]),
            (@"data\additionalmaps\mapmetadata_mod.imp", [5]),
            (@"data\additionalmaps\mapmetadata_mod\cdata\166b084d.53c81e47.00000001.00000002.cdata", [9, 8, 7, 6])
        ]);

        var report = BigRepacker.Inspect(inBig);
        Assert.Equal(RepackSeverity.Safe, report.Severity);
        Assert.Single(report.ActiveStreams);
        Assert.Single(report.EmptyStubStreams);
        Assert.Contains(@"data\mod.str", report.DroppedOtherFiles);

        var result = BigRepacker.Repack(new BigRepackRequest(inBig, outBig, "00_clean_test"));
        Assert.Equal(5, result.OutputEntryCount);
        Assert.Equal(4, result.DroppedStubFileCount);
        Assert.Equal(2, result.StrippedReferenceCount);
        Assert.Equal(["mapmetadata_00_clean_test"], result.OutputStreamNames);

        using var outFs = File.OpenRead(outBig);
        var outEntries = BigArchive.ReadEntries(outFs);
        Assert.DoesNotContain(outEntries, e => e.Path.StartsWith(@"data\mod.", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(outEntries, e => e.Path.Equals(@"data\additionalmaps\mapmetadata_00_clean_test\cdata\166b084d.53c81e47.00000001.00000002.cdata", StringComparison.OrdinalIgnoreCase));

        var outManifestEntry = outEntries.Single(e => e.Path.Equals(@"data\additionalmaps\mapmetadata_00_clean_test.manifest", StringComparison.OrdinalIgnoreCase));
        var parsedOut = ManifestBinary.Parse(BigArchive.ReadEntryBytes(outFs, outManifestEntry));
        Assert.Equal(0u, parsedOut.Header.ReferencedManifestNameBufferSize);
        Assert.Empty(parsedOut.ReferencedManifests);
        Assert.Equal(2, parsedOut.Assets.Count);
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
    public void BigRepacker_AllowsEvaEventWithWarning()
    {
        string evaBig = Path.Combine(_tempDir, "eva.big");
        BigArchive.Write(evaBig,
        [
            (@"data\mod.manifest", SyntheticManifestBuilder.Build(6, [("AudioFile:Aeva_UnitLost", "a.xml"), ("EvaEvent:UnitLost", "e.xml")], []))
        ]);
        var report = BigRepacker.Inspect(evaBig);
        Assert.Equal(RepackSeverity.Warning, report.Severity);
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
        Assert.True(File.Exists(skudef + ".bak"));

        string[] lines = File.ReadAllLines(skudef);
        Assert.Equal(["mod-game 1.12", "add-big MyVoice.big", "add-big SampleMod_1.0.big"], lines);

        var second = SkudefHelper.AttachBig(skudef, big);
        Assert.False(second.Modified);
        Assert.Equal(3, File.ReadAllLines(skudef).Length);
    }
}
