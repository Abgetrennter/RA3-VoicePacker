using System.Buffers.Binary;
using System.Text;
using RA3VoicePacker.Core.Formats;
using Xunit;

namespace RA3VoicePacker.Tests;

public sealed class BinaryFormatTests
{
    [Fact]
    public void RefPack_DecompressesLiteralsAndBackRef()
    {
        // Expected output: "ABCABCABC!" (10 bytes)
        // Header: 0x10 0xFB + 3-byte BE uncompressed size (0x00, 0x00, 0x0A)
        // Cmd1 (2-byte): plainLen=3 ("ABC"), copyLen=6 ((6-3)=3 => 3<<2 = 0x0C), offset=3 ((3-1)=2 => b1=2)
        //   b0 = 0x03 | 0x0C = 0x0F, b1 = 0x02, followed by 'A','B','C' -> outputs "ABCABCABC" (9 bytes)
        // Cmd2 (stop): 0xFD (plainLen=1), followed by '!' -> total 10 bytes
        byte[] compressed =
        [
            0x10, 0xFB, 0x00, 0x00, 0x0A,
            0x0F, 0x02, (byte)'A', (byte)'B', (byte)'C',
            0xFD, (byte)'!'
        ];

        Assert.True(RefPack.IsRefPack(compressed));
        byte[] actual = RefPack.DecompressIfNeeded(compressed);
        Assert.Equal("ABCABCABC!", Encoding.ASCII.GetString(actual));

        byte[] plain = "HELLO"u8.ToArray();
        Assert.False(RefPack.IsRefPack(plain));
        Assert.Same(plain, RefPack.DecompressIfNeeded(plain));
    }

    [Fact]
    public void BigArchive_WriteAndRead_UsesExactMixedEndianHeader()
    {
        var input = new List<(string Path, byte[] Data)>
        {
            ("data/additionalmaps/mapmetadata_00_test.manifest", [1, 2, 3, 4]),
            ("data\\additionalmaps\\mapmetadata_00_test\\cdata\\a.cdata", [10, 20, 30])
        };

        using var ms = new MemoryStream();
        BigArchive.Write(ms, input);
        byte[] raw = ms.ToArray();

        // Verify 16-byte mixed-endian BIG4 header
        Assert.Equal("BIG4", Encoding.ASCII.GetString(raw, 0, 4));
        Assert.Equal((uint)raw.Length, BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(4, 4)));
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(8, 4)));
        uint dataStart = BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(12, 4));
        Assert.Equal((uint)(raw.Length - 7), dataStart);

        ms.Position = 0;
        var entries = BigArchive.ReadEntries(ms);
        Assert.Equal(2, entries.Count);
        Assert.Equal(@"data\additionalmaps\mapmetadata_00_test.manifest", entries[0].Path);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, BigArchive.ReadEntryBytes(ms, entries[0]));
        Assert.Equal(new byte[] { 10, 20, 30 }, BigArchive.ReadEntryBytes(ms, entries[1]));
    }

    [Fact]
    public void ManifestBinary_ParseAndStripReferencedManifests_PreservesAssets()
    {
        byte[] raw = SyntheticManifestBuilder.Build(
            version: 6,
            assets:
            [
                ("AudioFile:Aeva_ConComplete", "data\\audio\\aeva.xml"),
                ("AudioEvent:Aeva_ConCompleteEvent", "data\\audio\\events.xml")
            ],
            referencedManifests:
            [
                (1, "data\\static.manifest"),
                (1, "data\\global.manifest")
            ]);

        var parsed = ManifestBinary.Parse(raw);
        Assert.Equal(6, parsed.Header.Version);
        Assert.Equal(2, parsed.Assets.Count);
        Assert.Equal("AudioFile", parsed.Assets[0].TypeName);
        Assert.Equal("AudioFile:Aeva_ConComplete", parsed.Assets[0].Name);
        Assert.Equal("data\\audio\\aeva.xml", parsed.Assets[0].SourceFile);
        Assert.Equal(2, parsed.ReferencedManifests.Count);
        Assert.True(parsed.ReferencedManifests[0].IsReference);
        Assert.Equal("data\\static.manifest", parsed.ReferencedManifests[0].Name);

        byte[] stripped = ManifestBinary.StripReferencedManifestNames(raw);
        Assert.Equal(raw.Length - (int)parsed.Header.ReferencedManifestNameBufferSize, stripped.Length);

        var reparsed = ManifestBinary.Parse(stripped);
        Assert.Equal(0u, reparsed.Header.ReferencedManifestNameBufferSize);
        Assert.Empty(reparsed.ReferencedManifests);
        Assert.Equal(2, reparsed.Assets.Count);
        Assert.Equal("AudioFile:Aeva_ConComplete", reparsed.Assets[0].Name);
        Assert.Equal("AudioEvent:Aeva_ConCompleteEvent", reparsed.Assets[1].Name);
        Assert.Equal("data\\audio\\events.xml", reparsed.Assets[1].SourceFile);
    }

    [Fact]
    public void ManifestBinary_FilterStream_KeepsOnlyAudioFileAndRebuildsCompanions()
    {
        const uint streamChecksum = 0x11223344u;
        var specs = new List<SyntheticAssetSpec>
        {
            new(
                ManifestBinary.AudioFileTypeId, 0x00000010u, 0x53C81E47u, 0xAAA00001u,
                "AudioFile:Aeva_First", "data\\audio\\a.xml",
                [0x11, 0x12, 0x13, 0x14], [0xA1, 0xA2], [], []),
            new(
                0x844D7B9Fu, 0x00000020u, 0x12345678u, 0xBBB00002u,
                "AudioEvent:Aeva_Evt", "data\\audio\\evt.xml",
                [0x21, 0x22, 0x23, 0x24, 0x25, 0x26], [0xB1, 0xB2, 0xB3], [0xC1, 0xC2],
                [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10]),
            new(
                0x1553B19Eu, 0x00000030u, 0x87654321u, 0xCCC00003u,
                "EvaEvent:Eva_Lost", "data\\audio\\eva.xml",
                [0x31, 0x32], [0xD1], [0xE1, 0xE2, 0xE3], []),
            new(
                ManifestBinary.AudioFileTypeId, 0x00000040u, 0x53C81E47u, 0xDDD00004u,
                "AudioFile:Seva_Second", "data\\audio\\a.xml",
                [0x41, 0x42, 0x43, 0x44, 0x45], [0xF1], [], [])
        };

        var stream = SyntheticManifestBuilder.BuildStream(
            version: 6,
            streamChecksum: streamChecksum,
            assets: specs,
            referencedManifests: [(1, "data\\static.manifest")]);

        var filtered = ManifestBinary.FilterStream(
            stream.Manifest, stream.Bin, stream.Relo, stream.Imp,
            a => a.TypeId == ManifestBinary.AudioFileTypeId);

        Assert.Equal(2, filtered.KeptAssetCount);
        Assert.Equal(2, filtered.DroppedAssetCount);
        Assert.Equal(
            ["166b084d.53c81e47.00000010.aaa00001.cdata", "166b084d.53c81e47.00000040.ddd00004.cdata"],
            filtered.KeptCdataFileNames.OrderBy(x => x, StringComparer.Ordinal).ToArray());

        var parsed = ManifestBinary.Parse(filtered.ManifestBytes);
        Assert.Equal(2, parsed.Assets.Count);
        Assert.Equal(0u, parsed.Header.ReferencedManifestNameBufferSize);
        Assert.Equal(0u, parsed.Header.AssetReferenceBufferSize);
        Assert.Equal(9u, parsed.Header.TotalInstanceDataSize);
        Assert.Equal(5u, parsed.Header.MaxInstanceChunkSize);
        Assert.Equal(2u, parsed.Header.MaxRelocationChunkSize);
        Assert.Equal(0u, parsed.Header.MaxImportsChunkSize);
        Assert.Equal("AudioFile:Aeva_First", parsed.Assets[0].Name);
        Assert.Equal("AudioFile:Seva_Second", parsed.Assets[1].Name);
        Assert.Equal("data\\audio\\a.xml", parsed.Assets[0].SourceFile);
        Assert.Equal("data\\audio\\a.xml", parsed.Assets[1].SourceFile);
        Assert.Equal(parsed.Assets[0].SourceFileNameOffset, parsed.Assets[1].SourceFileNameOffset);

        Assert.Equal(new byte[] { 0x44, 0x33, 0x22, 0x11, 0x11, 0x12, 0x13, 0x14, 0x41, 0x42, 0x43, 0x44, 0x45 }, filtered.BinBytes);
        Assert.Equal(new byte[] { 0x44, 0x33, 0x22, 0x11, 0xA1, 0xA2, 0xF1 }, filtered.ReloBytes);
        Assert.Equal(new byte[] { 0x44, 0x33, 0x22, 0x11 }, filtered.ImpBytes);
    }
}

internal readonly record struct SyntheticAssetSpec(
    uint TypeId,
    uint InstanceId,
    uint TypeHash,
    uint InstanceHash,
    string Name,
    string Source,
    byte[] InstBytes,
    byte[] ReloBytes,
    byte[] ImpBytes,
    byte[] AssetRefBytes);

internal static class SyntheticManifestBuilder
{
    public static (byte[] Manifest, byte[] Bin, byte[] Relo, byte[] Imp) BuildStream(
        ushort version,
        uint streamChecksum,
        IReadOnlyList<SyntheticAssetSpec> assets,
        IReadOnlyList<(byte Kind, string Name)> referencedManifests)
    {
        using var nameBuf = new MemoryStream();
        using var srcBuf = new MemoryStream();
        using var refBuf = new MemoryStream();
        using var binMs = new MemoryStream();
        using var reloMs = new MemoryStream();
        using var impMs = new MemoryStream();

        Span<byte> chk = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(chk, streamChecksum);
        binMs.Write(chk);
        reloMs.Write(chk);
        impMs.Write(chk);

        var nameOffsets = new uint[assets.Count];
        var srcOffsets = new uint[assets.Count];
        var refOffsets = new uint[assets.Count];
        var refCounts = new uint[assets.Count];
        uint totalInst = 0;
        uint maxInst = 0;
        uint maxRelo = 0;
        uint maxImp = 0;

        for (int i = 0; i < assets.Count; i++)
        {
            var a = assets[i];
            nameOffsets[i] = (uint)nameBuf.Length;
            nameBuf.Write(Encoding.ASCII.GetBytes(a.Name));
            nameBuf.WriteByte(0);

            srcOffsets[i] = (uint)srcBuf.Length;
            srcBuf.Write(Encoding.ASCII.GetBytes(a.Source));
            srcBuf.WriteByte(0);

            if (a.AssetRefBytes.Length > 0)
            {
                refOffsets[i] = (uint)refBuf.Length;
                refCounts[i] = (uint)(a.AssetRefBytes.Length / ManifestBinary.AssetReferenceRecordSize);
                refBuf.Write(a.AssetRefBytes);
            }

            binMs.Write(a.InstBytes);
            reloMs.Write(a.ReloBytes);
            impMs.Write(a.ImpBytes);

            totalInst += (uint)a.InstBytes.Length;
            maxInst = Math.Max(maxInst, (uint)a.InstBytes.Length);
            maxRelo = Math.Max(maxRelo, (uint)a.ReloBytes.Length);
            maxImp = Math.Max(maxImp, (uint)a.ImpBytes.Length);
        }

        using var refManBuf = new MemoryStream();
        foreach (var (kind, name) in referencedManifests)
        {
            refManBuf.WriteByte(kind);
            refManBuf.Write(Encoding.ASCII.GetBytes(name));
            refManBuf.WriteByte(0);
        }

        byte[] refBytes = refBuf.ToArray();
        byte[] refManBytes = refManBuf.ToArray();
        byte[] nameBytes = nameBuf.ToArray();
        byte[] srcBytes = srcBuf.ToArray();

        using var ms = new MemoryStream();
        Span<byte> hdr = stackalloc byte[48];
        hdr[0] = 0; // Little-endian
        hdr[1] = 1; // Linked
        BinaryPrimitives.WriteUInt16LittleEndian(hdr[2..4], version);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[4..8], streamChecksum);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[8..12], 0x54EEE764u);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[12..16], (uint)assets.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[16..20], totalInst);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[20..24], maxInst);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[24..28], maxRelo);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[28..32], maxImp);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[32..36], (uint)refBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[36..40], (uint)refManBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[40..44], (uint)nameBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[44..48], (uint)srcBytes.Length);
        ms.Write(hdr);

        Span<byte> rec = stackalloc byte[48];
        for (int i = 0; i < assets.Count; i++)
        {
            var a = assets[i];
            rec.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(rec[0..4], a.TypeId);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[4..8], a.InstanceId);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[8..12], a.TypeHash);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[12..16], a.InstanceHash);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[16..20], refOffsets[i]);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[20..24], refCounts[i]);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[24..28], nameOffsets[i]);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[28..32], srcOffsets[i]);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[32..36], (uint)a.InstBytes.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[36..40], (uint)a.ReloBytes.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[40..44], (uint)a.ImpBytes.Length);
            ms.Write(rec);
        }

        ms.Write(refBytes);
        ms.Write(refManBytes);
        ms.Write(nameBytes);
        ms.Write(srcBytes);
        return (ms.ToArray(), binMs.ToArray(), reloMs.ToArray(), impMs.ToArray());
    }

    public static byte[] Build(
        ushort version,
        IReadOnlyList<(string Name, string Source)> assets,
        IReadOnlyList<(byte Kind, string Name)> referencedManifests)
    {
        var specs = new List<SyntheticAssetSpec>(assets.Count);
        for (int i = 0; i < assets.Count; i++)
        {
            string name = assets[i].Name;
            uint typeId = name.StartsWith("AudioEvent:", StringComparison.OrdinalIgnoreCase) ? 0x844D7B9Fu
                : name.StartsWith("EvaEvent:", StringComparison.OrdinalIgnoreCase) ? 0x1553B19Eu
                : ManifestBinary.AudioFileTypeId;
            specs.Add(new SyntheticAssetSpec(
                typeId,
                (uint)(i + 1),
                0x53C81E47u,
                (uint)(i + 2),
                name,
                assets[i].Source,
                [], [], [], []));
        }
        return BuildStream(version, 0x537685BBu, specs, referencedManifests).Manifest;
    }
}
