using System.Buffers.Binary;
using System.Text;

namespace RA3VoicePacker.Core.Formats;

public readonly record struct BigEntryInfo(string Path, uint Offset, uint Size);

/// <summary>
/// RA3 1.12 BIG4 archive reader and writer.
/// Header layout (16B, mixed endianness):
///   [0..4]   ASCII "BIG4"
///   [4..8]   archiveSize (u32 LE)
///   [8..12]  entryCount  (u32 BE)
///   [12..16] dataStart   (u32 BE)
/// Entry table (entryCount records):
///   offset (u32 BE), size (u32 BE), null-terminated ASCII path.
/// </summary>
public static class BigArchive
{
    private static readonly byte[] MagicBig4 = "BIG4"u8.ToArray();

    public static List<BigEntryInfo> ReadEntries(string bigPath)
    {
        using var fs = File.OpenRead(bigPath);
        return ReadEntries(fs);
    }

    public static List<BigEntryInfo> ReadEntries(Stream stream)
    {
        Span<byte> header = stackalloc byte[16];
        stream.ReadExactly(header);

        if (!header[..4].SequenceEqual(MagicBig4))
        {
            string got = Encoding.ASCII.GetString(header[..4]);
            throw new InvalidDataException($"Unsupported archive header '{got}'; expected 'BIG4'.");
        }

        uint entryCount = BinaryPrimitives.ReadUInt32BigEndian(header[8..12]);
        uint dataStart = BinaryPrimitives.ReadUInt32BigEndian(header[12..16]);

        if (entryCount > 2_000_000)
            throw new InvalidDataException($"Implausible BIG4 entry count: {entryCount}");

        long tableLen = dataStart - 16L;
        if (tableLen < 0 || dataStart > stream.Length)
            throw new InvalidDataException($"Invalid BIG4 dataStart: {dataStart} (stream length {stream.Length})");

        byte[] table = new byte[tableLen];
        stream.ReadExactly(table);

        var entries = new List<BigEntryInfo>((int)entryCount);
        int pos = 0;
        for (uint i = 0; i < entryCount; i++)
        {
            if (pos + 9 > table.Length)
                throw new InvalidDataException($"Truncated BIG4 entry table at index {i}.");

            uint offset = BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(pos, 4));
            uint size = BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(pos + 4, 4));
            pos += 8;

            int nul = Array.IndexOf(table, (byte)0, pos);
            if (nul < 0)
                throw new InvalidDataException($"Unterminated entry path at index {i}.");

            string path = NormalizePath(Encoding.ASCII.GetString(table, pos, nul - pos));
            pos = nul + 1;

            entries.Add(new BigEntryInfo(path, offset, size));
        }

        return entries;
    }

    public static byte[] ReadEntryBytes(Stream stream, BigEntryInfo entry)
    {
        if ((long)entry.Offset + entry.Size > stream.Length)
            throw new InvalidDataException($"Entry '{entry.Path}' exceeds archive bounds.");

        byte[] buffer = new byte[entry.Size];
        stream.Position = entry.Offset;
        stream.ReadExactly(buffer);
        return buffer;
    }

    public static void Write(string outputPath, IReadOnlyList<(string Path, byte[] Data)> entries)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        using var fs = File.Create(outputPath);
        Write(fs, entries);
    }

    public static void Write(Stream output, IReadOnlyList<(string Path, byte[] Data)> entries)
    {
        var encodedPaths = new byte[entries.Count][];
        long tableSize = 0;
        long payloadSize = 0;

        for (int i = 0; i < entries.Count; i++)
        {
            string norm = NormalizePath(entries[i].Path);
            byte[] pathBytes = Encoding.ASCII.GetBytes(norm);
            encodedPaths[i] = pathBytes;
            tableSize += 8L + pathBytes.Length + 1;
            payloadSize += entries[i].Data.Length;
        }

        long dataStart = 16L + tableSize;
        long totalSize = dataStart + payloadSize;
        if (totalSize > uint.MaxValue)
            throw new InvalidOperationException($"BIG4 archive exceeds 4 GiB limit ({totalSize} bytes).");

        Span<byte> header = stackalloc byte[16];
        MagicBig4.CopyTo(header[..4]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..8], (uint)totalSize);
        BinaryPrimitives.WriteUInt32BigEndian(header[8..12], (uint)entries.Count);
        BinaryPrimitives.WriteUInt32BigEndian(header[12..16], (uint)dataStart);
        output.Write(header);

        Span<byte> recHdr = stackalloc byte[8];
        uint currentOffset = (uint)dataStart;
        for (int i = 0; i < entries.Count; i++)
        {
            uint size = (uint)entries[i].Data.Length;
            BinaryPrimitives.WriteUInt32BigEndian(recHdr[..4], currentOffset);
            BinaryPrimitives.WriteUInt32BigEndian(recHdr[4..8], size);
            output.Write(recHdr);
            output.Write(encodedPaths[i]);
            output.WriteByte(0);
            currentOffset += size;
        }

        for (int i = 0; i < entries.Count; i++)
            output.Write(entries[i].Data);
    }

    public static string NormalizePath(string path)
    {
        return path.Replace('/', '\\').TrimStart('\\');
    }
}
