using System.Buffers.Binary;
using System.Text;

namespace RA3VoicePacker.Core.Formats;

public readonly record struct ManifestHeader(
    byte BigEndian,
    byte Linked,
    ushort Version,
    uint StreamChecksum,
    uint AllTypesHash,
    uint AssetCount,
    uint TotalInstanceDataSize,
    uint MaxInstanceChunkSize,
    uint MaxRelocationChunkSize,
    uint MaxImportsChunkSize,
    uint AssetReferenceBufferSize,
    uint ReferencedManifestNameBufferSize,
    uint AssetNameBufferSize,
    uint SourceFileNameBufferSize);

public readonly record struct ReferencedManifestEntry(byte Kind, string Name)
{
    public bool IsPatch => Kind == 2;
    public bool IsReference => Kind == 1;
}

public readonly record struct ManifestAssetEntry(
    uint TypeId,
    uint InstanceId,
    uint TypeHash,
    uint InstanceHash,
    uint AssetRefOffset,
    uint AssetRefCount,
    uint NameOffset,
    uint SourceFileNameOffset,
    uint InstanceDataSize,
    uint ReloDataSize,
    uint ImpDataSize,
    uint Tokenized,
    string Name,
    string SourceFile)
{
    public string TypeName
    {
        get
        {
            int colon = Name.IndexOf(':');
            return colon > 0 ? Name[..colon] : $"0x{TypeId:X8}";
        }
    }
}

/// <summary>
/// Parser and ReferencedManifestNameBuffer stripper for RA3 1.12 v6 binary .manifest files.
/// </summary>
public sealed class ManifestBinary
{
    public const int HeaderSize = 48;
    public const int AssetRecordSize = 48;
    public const int ReferencedManifestSizeFieldOffset = 36; // 0x24
    public const ushort SupportedVersion = 6;

    public ManifestHeader Header { get; }
    public IReadOnlyList<ManifestAssetEntry> Assets { get; }
    public IReadOnlyList<ReferencedManifestEntry> ReferencedManifests { get; }

    private ManifestBinary(
        ManifestHeader header,
        IReadOnlyList<ManifestAssetEntry> assets,
        IReadOnlyList<ReferencedManifestEntry> referencedManifests)
    {
        Header = header;
        Assets = assets;
        ReferencedManifests = referencedManifests;
    }

    public static ManifestBinary Parse(byte[] rawBytes)
    {
        byte[] data = RefPack.DecompressIfNeeded(rawBytes);
        if (data.Length < HeaderSize)
            throw new InvalidDataException($"Manifest too short ({data.Length} bytes).");

        var hdr = ReadHeader(data);

        if (hdr.BigEndian != 0 || hdr.Version != SupportedVersion)
        {
            return new ManifestBinary(hdr, Array.Empty<ManifestAssetEntry>(), Array.Empty<ReferencedManifestEntry>());
        }

        long assetTableBytes = (long)hdr.AssetCount * AssetRecordSize;
        long refBufStart = HeaderSize + assetTableBytes;
        long refManStart = refBufStart + hdr.AssetReferenceBufferSize;
        long nameBufStart = refManStart + hdr.ReferencedManifestNameBufferSize;
        long srcBufStart = nameBufStart + hdr.AssetNameBufferSize;
        long expectedEnd = srcBufStart + hdr.SourceFileNameBufferSize;

        if (expectedEnd > data.Length)
            throw new InvalidDataException($"Manifest truncated: need {expectedEnd} bytes, got {data.Length}.");

        var refManSlice = data.AsSpan((int)refManStart, (int)hdr.ReferencedManifestNameBufferSize);
        var refManifests = ParseReferencedManifests(refManSlice);

        var nameSlice = data.AsSpan((int)nameBufStart, (int)hdr.AssetNameBufferSize);
        var srcSlice = data.AsSpan((int)srcBufStart, (int)hdr.SourceFileNameBufferSize);

        var assets = new List<ManifestAssetEntry>((int)hdr.AssetCount);
        for (int i = 0; i < (int)hdr.AssetCount; i++)
        {
            int off = HeaderSize + i * AssetRecordSize;
            var rec = data.AsSpan(off, AssetRecordSize);

            uint typeId = BinaryPrimitives.ReadUInt32LittleEndian(rec[0..4]);
            uint instanceId = BinaryPrimitives.ReadUInt32LittleEndian(rec[4..8]);
            uint typeHash = BinaryPrimitives.ReadUInt32LittleEndian(rec[8..12]);
            uint instanceHash = BinaryPrimitives.ReadUInt32LittleEndian(rec[12..16]);
            uint refOff = BinaryPrimitives.ReadUInt32LittleEndian(rec[16..20]);
            uint refCnt = BinaryPrimitives.ReadUInt32LittleEndian(rec[20..24]);
            uint nameOff = BinaryPrimitives.ReadUInt32LittleEndian(rec[24..28]);
            uint srcOff = BinaryPrimitives.ReadUInt32LittleEndian(rec[28..32]);
            uint instSize = BinaryPrimitives.ReadUInt32LittleEndian(rec[32..36]);
            uint reloSize = BinaryPrimitives.ReadUInt32LittleEndian(rec[36..40]);
            uint impSize = BinaryPrimitives.ReadUInt32LittleEndian(rec[40..44]);
            uint tokenized = BinaryPrimitives.ReadUInt32LittleEndian(rec[44..48]);

            string name = ReadCString(nameSlice, (int)nameOff);
            string src = ReadCString(srcSlice, (int)srcOff);

            assets.Add(new ManifestAssetEntry(
                typeId, instanceId, typeHash, instanceHash,
                refOff, refCnt, nameOff, srcOff,
                instSize, reloSize, impSize, tokenized,
                name, src));
        }

        return new ManifestBinary(hdr, assets, refManifests);
    }

    /// <summary>
    /// Decompresses (if RefPack) and removes ReferencedManifestNameBuffer cleanly, setting its
    /// header size field (offset +0x24) to 0. AssetNameOffset and SourceFileNameOffset remain valid
    /// because they are relative to their respective buffers, not absolute file offsets.
    /// </summary>
    public static byte[] StripReferencedManifestNames(byte[] rawBytes)
    {
        byte[] data = RefPack.DecompressIfNeeded(rawBytes);
        if (data.Length < HeaderSize)
            throw new InvalidDataException($"Manifest too short ({data.Length} bytes).");

        var hdr = ReadHeader(data);
        if (hdr.BigEndian != 0)
            throw new InvalidDataException("Big-endian manifests are not supported.");
        if (hdr.Version != SupportedVersion)
            throw new InvalidDataException($"Unsupported manifest version v{hdr.Version}; expected v6.");

        if (hdr.ReferencedManifestNameBufferSize == 0)
            return data;

        int refManStart = HeaderSize + checked((int)(hdr.AssetCount * AssetRecordSize + hdr.AssetReferenceBufferSize));
        int refManLen = checked((int)hdr.ReferencedManifestNameBufferSize);
        int refManEnd = refManStart + refManLen;

        if (refManEnd > data.Length)
            throw new InvalidDataException("Manifest ReferencedManifestNameBuffer exceeds file length.");

        byte[] result = new byte[data.Length - refManLen];
        Buffer.BlockCopy(data, 0, result, 0, refManStart);
        Buffer.BlockCopy(data, refManEnd, result, refManStart, data.Length - refManEnd);

        BinaryPrimitives.WriteUInt32LittleEndian(
            result.AsSpan(ReferencedManifestSizeFieldOffset, 4),
            0u);

        return result;
    }

    private static ManifestHeader ReadHeader(ReadOnlySpan<byte> data)
    {
        return new ManifestHeader(
            BigEndian: data[0],
            Linked: data[1],
            Version: BinaryPrimitives.ReadUInt16LittleEndian(data[2..4]),
            StreamChecksum: BinaryPrimitives.ReadUInt32LittleEndian(data[4..8]),
            AllTypesHash: BinaryPrimitives.ReadUInt32LittleEndian(data[8..12]),
            AssetCount: BinaryPrimitives.ReadUInt32LittleEndian(data[12..16]),
            TotalInstanceDataSize: BinaryPrimitives.ReadUInt32LittleEndian(data[16..20]),
            MaxInstanceChunkSize: BinaryPrimitives.ReadUInt32LittleEndian(data[20..24]),
            MaxRelocationChunkSize: BinaryPrimitives.ReadUInt32LittleEndian(data[24..28]),
            MaxImportsChunkSize: BinaryPrimitives.ReadUInt32LittleEndian(data[28..32]),
            AssetReferenceBufferSize: BinaryPrimitives.ReadUInt32LittleEndian(data[32..36]),
            ReferencedManifestNameBufferSize: BinaryPrimitives.ReadUInt32LittleEndian(data[36..40]),
            AssetNameBufferSize: BinaryPrimitives.ReadUInt32LittleEndian(data[40..44]),
            SourceFileNameBufferSize: BinaryPrimitives.ReadUInt32LittleEndian(data[44..48]));
    }

    private static List<ReferencedManifestEntry> ParseReferencedManifests(ReadOnlySpan<byte> buf)
    {
        var list = new List<ReferencedManifestEntry>();
        int pos = 0;
        while (pos < buf.Length)
        {
            byte kind = buf[pos++];
            int nul = buf[pos..].IndexOf((byte)0);
            if (nul < 0)
            {
                string tail = Encoding.ASCII.GetString(buf[pos..]);
                if (tail.Length > 0)
                    list.Add(new ReferencedManifestEntry(kind, tail));
                break;
            }

            string name = Encoding.ASCII.GetString(buf.Slice(pos, nul));
            list.Add(new ReferencedManifestEntry(kind, name));
            pos += nul + 1;
        }
        return list;
    }

    private static string ReadCString(ReadOnlySpan<byte> buf, int offset)
    {
        if (offset < 0 || offset >= buf.Length)
            return string.Empty;
        var slice = buf[offset..];
        int nul = slice.IndexOf((byte)0);
        if (nul >= 0)
            slice = slice[..nul];
        return Encoding.ASCII.GetString(slice);
    }
}
