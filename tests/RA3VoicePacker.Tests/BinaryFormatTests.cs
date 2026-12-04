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
}

internal static class SyntheticManifestBuilder
{
    public static byte[] Build(
        ushort version,
        IReadOnlyList<(string Name, string Source)> assets,
        IReadOnlyList<(byte Kind, string Name)> referencedManifests)
    {
        using var nameBuf = new MemoryStream();
        using var srcBuf = new MemoryStream();
        var nameOffsets = new uint[assets.Count];
        var srcOffsets = new uint[assets.Count];

        for (int i = 0; i < assets.Count; i++)
        {
            nameOffsets[i] = (uint)nameBuf.Length;
            nameBuf.Write(Encoding.ASCII.GetBytes(assets[i].Name));
            nameBuf.WriteByte(0);

            srcOffsets[i] = (uint)srcBuf.Length;
            srcBuf.Write(Encoding.ASCII.GetBytes(assets[i].Source));
            srcBuf.WriteByte(0);
        }

        using var refManBuf = new MemoryStream();
        foreach (var (kind, name) in referencedManifests)
        {
            refManBuf.WriteByte(kind);
            refManBuf.Write(Encoding.ASCII.GetBytes(name));
            refManBuf.WriteByte(0);
        }

        byte[] refManBytes = refManBuf.ToArray();
        byte[] nameBytes = nameBuf.ToArray();
        byte[] srcBytes = srcBuf.ToArray();

        using var ms = new MemoryStream();
        Span<byte> hdr = stackalloc byte[48];
        hdr[0] = 0; // Little-endian
        hdr[1] = 1; // Linked
        BinaryPrimitives.WriteUInt16LittleEndian(hdr[2..4], version);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[12..16], (uint)assets.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[36..40], (uint)refManBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[40..44], (uint)nameBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[44..48], (uint)srcBytes.Length);
        ms.Write(hdr);

        Span<byte> rec = stackalloc byte[48];
        for (int i = 0; i < assets.Count; i++)
        {
            rec.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(rec[0..4], 0x166B084Du);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[4..8], (uint)(i + 1));
            BinaryPrimitives.WriteUInt32LittleEndian(rec[24..28], nameOffsets[i]);
            BinaryPrimitives.WriteUInt32LittleEndian(rec[28..32], srcOffsets[i]);
            ms.Write(rec);
        }

        ms.Write(refManBytes);
        ms.Write(nameBytes);
        ms.Write(srcBytes);
        return ms.ToArray();
    }
}
