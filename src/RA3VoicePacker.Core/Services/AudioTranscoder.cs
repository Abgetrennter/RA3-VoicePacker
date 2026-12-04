using NAudio.Wave;

namespace RA3VoicePacker.Core.Services;

public enum AudioChannelMode
{
    AutoById,
    ForceStereo,
    ForceMono
}

/// <summary>
/// Transcodes common audio files (.wav/.mp3/.m4a/.wma/.aac) into 48 kHz 16-bit PCM WAV
/// expected by EA BinaryAssetBuilder AudioCompiler (XAS).
/// </summary>
public static class AudioTranscoder
{
    public const int TargetSampleRate = 48000;
    public const int TargetBitsPerSample = 16;

    public static readonly string[] SupportedExtensions = [".wav", ".mp3", ".m4a", ".wma", ".aac"];

    public static bool IsSupportedExtension(string extension)
    {
        return SupportedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
    }

    public static int ResolveTargetChannels(string audioFileId, AudioChannelMode mode)
    {
        return mode switch
        {
            AudioChannelMode.ForceStereo => 2,
            AudioChannelMode.ForceMono => 1,
            _ => IsEvaVoiceId(audioFileId) ? 2 : 1
        };
    }

    public static bool IsEvaVoiceId(string audioFileId)
    {
        return audioFileId.StartsWith("Aeva_", StringComparison.OrdinalIgnoreCase)
            || audioFileId.StartsWith("Seva_", StringComparison.OrdinalIgnoreCase)
            || audioFileId.StartsWith("Ieva_", StringComparison.OrdinalIgnoreCase);
    }

    public static void TranscodeToPcm48kWav(string sourcePath, string destWavPath, int targetChannels)
    {
        if (targetChannels is not (1 or 2))
            throw new ArgumentOutOfRangeException(nameof(targetChannels), "Channels must be 1 or 2.");

        string? dir = Path.GetDirectoryName(Path.GetFullPath(destWavPath));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var targetFormat = new WaveFormat(TargetSampleRate, TargetBitsPerSample, targetChannels);
        string ext = Path.GetExtension(sourcePath);

        using WaveStream reader = string.Equals(ext, ".wav", StringComparison.OrdinalIgnoreCase)
            ? new WaveFileReader(sourcePath)
            : new MediaFoundationReader(sourcePath);

        using var resampler = new MediaFoundationResampler(reader, targetFormat)
        {
            ResamplerQuality = 60
        };

        WaveFileWriter.CreateWaveFile(destWavPath, resampler);
    }
}
