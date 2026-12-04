using System.Xml.Linq;
using NAudio.Wave;
using RA3VoicePacker.Core.Services;
using Xunit;

namespace RA3VoicePacker.Tests;

public sealed class AudioAndMappingTests : IDisposable
{
    private readonly string _tempDir;

    public AudioAndMappingTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "RA3VoicePackerAudioTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void AudioTranscoder_ResamplesTo48kHz16BitPcmWav()
    {
        string srcWav = Path.Combine(_tempDir, "src_22k_mono.wav");
        string dstWav = Path.Combine(_tempDir, "dst_48k_stereo.wav");

        // Write 0.25s 440Hz sine wave at 22050 Hz 16-bit mono
        var srcFmt = new WaveFormat(22050, 16, 1);
        using (var writer = new WaveFileWriter(srcWav, srcFmt))
        {
            short[] samples = new short[22050 / 4];
            for (int i = 0; i < samples.Length; i++)
                samples[i] = (short)(Math.Sin(2 * Math.PI * 440 * i / 22050.0) * 16000);
            byte[] bytes = new byte[samples.Length * 2];
            Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
            writer.Write(bytes, 0, bytes.Length);
        }

        AudioTranscoder.TranscodeToPcm48kWav(srcWav, dstWav, targetChannels: 2);

        using var reader = new WaveFileReader(dstWav);
        Assert.Equal(48000, reader.WaveFormat.SampleRate);
        Assert.Equal(16, reader.WaveFormat.BitsPerSample);
        Assert.Equal(2, reader.WaveFormat.Channels);
        Assert.Equal(WaveFormatEncoding.Pcm, reader.WaveFormat.Encoding);
        Assert.True(reader.Length > 40000);
    }

    [Fact]
    public void ScanAudioFolder_SupportsIdChineseAliasUniversalAliasAndMappingCsv()
    {
        // Create tiny valid placeholder wav files (ScanAudioFolder only inspects paths & mapping.csv)
        File.WriteAllBytes(Path.Combine(_tempDir, "AUPeacekeeper_VoiSel01.wav"), [0]);
        File.WriteAllBytes(Path.Combine(_tempDir, "苏联_资金不足.wav"), [0]);
        File.WriteAllBytes(Path.Combine(_tempDir, "建造完成.wav"), [0]);
        File.WriteAllBytes(Path.Combine(_tempDir, "我的自定义警报.mp3"), [0]);

        string mappingCsv = Path.Combine(_tempDir, "mapping.csv");
        File.WriteAllLines(mappingCsv,
        [
            "音频文件,目标ID,阵营,中文说明",
            ",Aeva_LowPower,盟军,留空行应被跳过",
            "我的自定义警报.mp3,Aeva_BaseUndAttack;Seva_BaseUndAttack,通用,一音多用"
        ]);

        var scan = SdkVoiceBuilder.ScanAudioFolder(_tempDir, AudioChannelMode.AutoById);
        Assert.False(scan.HasErrors);
        Assert.Equal(mappingCsv, scan.MappingFilePath);

        // Expected total: 1 unit ID + 1 faction Chinese alias + 3 universal Chinese alias + 2 from mapping.csv = 7
        Assert.Equal(7, scan.Items.Count);

        var unit = scan.Items.Single(i => i.AudioFileId == "AUPeacekeeper_VoiSel01");
        Assert.Equal(1, unit.TargetChannels);

        var sovietFunds = scan.Items.Single(i => i.AudioFileId == "Seva_InsufficFunds");
        Assert.Equal(2, sovietFunds.TargetChannels);
        Assert.Contains("资金不足", sovietFunds.DisplayLabel);

        Assert.Contains(scan.Items, i => i.AudioFileId == "Aeva_ConComplete");
        Assert.Contains(scan.Items, i => i.AudioFileId == "Seva_ConComplete");
        Assert.Contains(scan.Items, i => i.AudioFileId == "Ieva_ConComplete");

        Assert.Contains(scan.Items, i => i.AudioFileId == "Aeva_BaseUndAttack" && i.RelativePath == "我的自定义警报.mp3");
        Assert.Contains(scan.Items, i => i.AudioFileId == "Seva_BaseUndAttack" && i.RelativePath == "我的自定义警报.mp3");
    }

    [Fact]
    public void ExportMappingTemplateCsv_AndWriteStreamXml_MeetEngineInvariants()
    {
        string templateCsv = Path.Combine(_tempDir, "mapping.csv");
        EvaVoiceCatalog.ExportMappingTemplateCsv(templateCsv);
        Assert.True(File.Exists(templateCsv));

        // Blank template + one ID file should scan cleanly without error from unfilled rows
        File.WriteAllBytes(Path.Combine(_tempDir, "Aeva_UnitLost.wav"), [0]);
        var scan = SdkVoiceBuilder.ScanAudioFolder(_tempDir, AudioChannelMode.AutoById);
        Assert.False(scan.HasErrors);
        Assert.Single(scan.Items);
        Assert.Equal("Aeva_UnitLost", scan.Items[0].AudioFileId);

        // Generated XML MUST have an empty <Includes /> element so BAB emits 0 ReferencedManifestName entries
        string xmlPath = Path.Combine(_tempDir, "mapmetadata_00_test.xml");
        SdkVoiceBuilder.WriteStreamXml(xmlPath, scan.Items);

        XDocument doc = XDocument.Load(xmlPath);
        XNamespace ns = "uri:ea.com:eala:asset";
        var includes = doc.Root!.Element(ns + "Includes");
        Assert.NotNull(includes);
        Assert.Empty(includes!.Elements());

        var af = doc.Root.Element(ns + "AudioFile");
        Assert.NotNull(af);
        Assert.Equal("Aeva_UnitLost", af!.Attribute("id")?.Value);
        Assert.Equal("XAS", af.Attribute("PCCompression")?.Value);
        Assert.Equal("48000", af.Attribute("PCSampleRate")?.Value);
        Assert.Equal("false", af.Attribute("IsStreamedOnPC")?.Value);
    }
}
