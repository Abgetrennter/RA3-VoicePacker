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

    public string CdataFileName => $"{TypeId:x8}.{TypeHash:x8}.{InstanceId:x8}.{InstanceHash:x8}.cdata";
}

public sealed record FilteredManifestStream(
    byte[] ManifestBytes,
    byte[]? BinBytes,
    byte[]? ReloBytes,
    byte[]? ImpBytes,
    int KeptAssetCount,
    int DroppedAssetCount,
    IReadOnlySet<string> KeptCdataFileNames);

/// <summary>
/// Parser, ReferencedManifestNameBuffer stripper, and asset-level filter for RA3 1.12 v6 binary .manifest files.
/// </summary>
public sealed class ManifestBinary
{
    public const int HeaderSize = 48;
    public const int AssetRecordSize = 48;
    public const int AssetReferenceRecordSize = 8;
    public const int ReferencedManifestSizeFieldOffset = 36; // 0x24
    public const ushort SupportedVersion = 6;
    public const uint AudioFileTypeId = 0x166B084Du;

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

    /// <summary>
    /// Filters assets in a v6 stream (manifest + optional .bin/.relo/.imp) using keepPredicate,
    /// stripping ReferencedManifestNameBuffer and rebuilding offsets, header metrics, and companion streams.
    /// </summary>
    public static FilteredManifestStream FilterStream(
        byte[] rawManifest,
        byte[]? rawBin,
        byte[]? rawRelo,
        byte[]? rawImp,
        Func<ManifestAssetEntry, bool> keepPredicate)
    {
        ArgumentNullException.ThrowIfNull(rawManifest);
        ArgumentNullException.ThrowIfNull(keepPredicate);

        byte[] data = RefPack.DecompressIfNeeded(rawManifest);
        if (data.Length < HeaderSize)
            throw new InvalidDataException($"Manifest too short ({data.Length} bytes).");

        var hdr = ReadHeader(data);
        if (hdr.BigEndian != 0)
            throw new InvalidDataException("Big-endian manifests are not supported.");
        if (hdr.Version != SupportedVersion)
            throw new InvalidDataException($"Unsupported manifest version v{hdr.Version}; expected v6.");

        long assetTableBytes = (long)hdr.AssetCount * AssetRecordSize;
        long refBufStart = HeaderSize + assetTableBytes;
        long refManStart = refBufStart + hdr.AssetReferenceBufferSize;
        long nameBufStart = refManStart + hdr.ReferencedManifestNameBufferSize;
        long srcBufStart = nameBufStart + hdr.AssetNameBufferSize;
        long expectedEnd = srcBufStart + hdr.SourceFileNameBufferSize;
        if (expectedEnd > data.Length)
            throw new InvalidDataException($"Manifest truncated: need {expectedEnd} bytes, got {data.Length}.");

        byte[]? binData = rawBin is null ? null : RefPack.DecompressIfNeeded(rawBin);
        byte[]? reloData = rawRelo is null ? null : RefPack.DecompressIfNeeded(rawRelo);
        byte[]? impData = rawImp is null ? null : RefPack.DecompressIfNeeded(rawImp);

        if (binData is not null && binData.Length < 4)
            throw new InvalidDataException("Companion .bin stream too short (missing 4-byte checksum header).");
        if (reloData is not null && reloData.Length < 4)
            throw new InvalidDataException("Companion .relo stream too short (missing 4-byte checksum header).");
        if (impData is not null && impData.Length < 4)
            throw new InvalidDataException("Companion .imp stream too short (missing 4-byte checksum header).");

        var refSlice = data.AsSpan((int)refBufStart, (int)hdr.AssetReferenceBufferSize);
        var nameSlice = data.AsSpan((int)nameBufStart, (int)hdr.AssetNameBufferSize);
        var srcSlice = data.AsSpan((int)srcBufStart, (int)hdr.SourceFileNameBufferSize);

        using var newRecords = new MemoryStream();
        using var newRefBuf = new MemoryStream();
        using var newNameBuf = new MemoryStream();
        using var newSrcBuf = new MemoryStream();
        var srcOffsetMap = new Dictionary<string, uint>(StringComparer.Ordinal);

        using var newBin = binData is null ? null : new MemoryStream();
        using var newRelo = reloData is null ? null : new MemoryStream();
        using var newImp = impData is null ? null : new MemoryStream();

        Span<byte> checksumBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(checksumBytes, hdr.StreamChecksum);
        newBin?.Write(checksumBytes);
        newRelo?.Write(checksumBytes);
        newImp?.Write(checksumBytes);

        int binPos = 4;
        int reloPos = 4;
        int impPos = 4;

        uint totalInstSize = 0;
        uint maxInst = 0;
        uint maxRelo = 0;
        uint maxImp = 0;
        int keptCount = 0;
        int droppedCount = 0;
        var keptCdataNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Span<byte> recOut = stackalloc byte[AssetRecordSize];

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

            int curBinOff = binPos;
            int curReloOff = reloPos;
            int curImpOff = impPos;
            int instLen = checked((int)instSize);
            int reloLen = checked((int)reloSize);
            int impLen = checked((int)impSize);

            if (binData is not null && (long)curBinOff + instLen > binData.Length)
                throw new InvalidDataException($"Companion .bin truncated at asset index {i}.");
            if (reloData is not null && (long)curReloOff + reloLen > reloData.Length)
                throw new InvalidDataException($"Companion .relo truncated at asset index {i}.");
            if (impData is not null && (long)curImpOff + impLen > impData.Length)
                throw new InvalidDataException($"Companion .imp truncated at asset index {i}.");

            binPos += instLen;
            reloPos += reloLen;
            impPos += impLen;

            string name = ReadCString(nameSlice, (int)nameOff);
            string src = ReadCString(srcSlice, (int)srcOff);

            var entry = new ManifestAssetEntry(
                typeId, instanceId, typeHash, instanceHash,
                refOff, refCnt, nameOff, srcOff,
                instSize, reloSize, impSize, tokenized,
                name, src);

            if (!keepPredicate(entry))
            {
                droppedCount++;
                continue;
            }

            uint newRefOff = 0;
            if (refCnt > 0)
            {
                long refBytes = (long)refCnt * AssetReferenceRecordSize;
                if ((long)refOff + refBytes > refSlice.Length)
                    throw new InvalidDataException($"AssetReferenceBuffer truncated at asset '{name}'.");
                newRefOff = checked((uint)newRefBuf.Length);
                newRefBuf.Write(refSlice.Slice(checked((int)refOff), checked((int)refBytes)));
            }

            uint newNameOff = checked((uint)newNameBuf.Length);
            newNameBuf.Write(Encoding.ASCII.GetBytes(name));
            newNameBuf.WriteByte(0);

            if (!srcOffsetMap.TryGetValue(src, out uint newSrcOff))
            {
                newSrcOff = checked((uint)newSrcBuf.Length);
                srcOffsetMap[src] = newSrcOff;
                newSrcBuf.Write(Encoding.ASCII.GetBytes(src));
                newSrcBuf.WriteByte(0);
            }

            BinaryPrimitives.WriteUInt32LittleEndian(recOut[0..4], typeId);
            BinaryPrimitives.WriteUInt32LittleEndian(recOut[4..8], instanceId);
            BinaryPrimitives.WriteUInt32LittleEndian(recOut[8..12], typeHash);
            BinaryPrimitives.WriteUInt32LittleEndian(recOut[12..16], instanceHash);
            BinaryPrimitives.WriteUInt32LittleEndian(recOut[16..20], newRefOff);
            BinaryPrimitives.WriteUInt32LittleEndian(recOut[20..24], refCnt);
            BinaryPrimitives.WriteUInt32LittleEndian(recOut[24..28], newNameOff);
            BinaryPrimitives.WriteUInt32LittleEndian(recOut[28..32], newSrcOff);
            BinaryPrimitives.WriteUInt32LittleEndian(recOut[32..36], instSize);
            BinaryPrimitives.WriteUInt32LittleEndian(recOut[36..40], reloSize);
            BinaryPrimitives.WriteUInt32LittleEndian(recOut[40..44], impSize);
            BinaryPrimitives.WriteUInt32LittleEndian(recOut[44..48], tokenized);
            newRecords.Write(recOut);

            totalInstSize += instSize;
            if (instSize > maxInst) maxInst = instSize;
            if (reloSize > maxRelo) maxRelo = reloSize;
            if (impSize > maxImp) maxImp = impSize;

            if (newBin is not null && instLen > 0)
                newBin.Write(binData!, curBinOff, instLen);
            if (newRelo is not null && reloLen > 0)
                newRelo.Write(reloData!, curReloOff, reloLen);
            if (newImp is not null && impLen > 0)
                newImp.Write(impData!, curImpOff, impLen);

            keptCdataNames.Add(entry.CdataFileName);
            keptCount++;
        }

        byte[] newRecBytes = newRecords.ToArray();
        byte[] newRefBytes = newRefBuf.ToArray();
        byte[] newNameBytes = newNameBuf.ToArray();
        byte[] newSrcBytes = newSrcBuf.ToArray();

        byte[] manifestOut = new byte[HeaderSize + newRecBytes.Length + newRefBytes.Length + newNameBytes.Length + newSrcBytes.Length];
        var outHdr = manifestOut.AsSpan(0, HeaderSize);
        outHdr[0] = 0; // BigEndian = 0
        outHdr[1] = hdr.Linked;
        BinaryPrimitives.WriteUInt16LittleEndian(outHdr[2..4], hdr.Version);
        BinaryPrimitives.WriteUInt32LittleEndian(outHdr[4..8], hdr.StreamChecksum);
        BinaryPrimitives.WriteUInt32LittleEndian(outHdr[8..12], hdr.AllTypesHash);
        BinaryPrimitives.WriteUInt32LittleEndian(outHdr[12..16], checked((uint)keptCount));
        BinaryPrimitives.WriteUInt32LittleEndian(outHdr[16..20], totalInstSize);
        BinaryPrimitives.WriteUInt32LittleEndian(outHdr[20..24], maxInst);
        BinaryPrimitives.WriteUInt32LittleEndian(outHdr[24..28], maxRelo);
        BinaryPrimitives.WriteUInt32LittleEndian(outHdr[28..32], maxImp);
        BinaryPrimitives.WriteUInt32LittleEndian(outHdr[32..36], checked((uint)newRefBytes.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(outHdr[36..40], 0u); // ReferencedManifestNameBufferSize = 0
        BinaryPrimitives.WriteUInt32LittleEndian(outHdr[40..44], checked((uint)newNameBytes.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(outHdr[44..48], checked((uint)newSrcBytes.Length));

        int writePos = HeaderSize;
        Buffer.BlockCopy(newRecBytes, 0, manifestOut, writePos, newRecBytes.Length);
        writePos += newRecBytes.Length;
        Buffer.BlockCopy(newRefBytes, 0, manifestOut, writePos, newRefBytes.Length);
        writePos += newRefBytes.Length;
        Buffer.BlockCopy(newNameBytes, 0, manifestOut, writePos, newNameBytes.Length);
        writePos += newNameBytes.Length;
        Buffer.BlockCopy(newSrcBytes, 0, manifestOut, writePos, newSrcBytes.Length);

        return new FilteredManifestStream(
            manifestOut,
            newBin?.ToArray(),
            newRelo?.ToArray(),
            newImp?.ToArray(),
            keptCount,
            droppedCount,
            keptCdataNames);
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
