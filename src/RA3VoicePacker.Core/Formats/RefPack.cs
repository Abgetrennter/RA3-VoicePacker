namespace RA3VoicePacker.Core.Formats;

/// <summary>
/// EA RefPack (0x10FB) decompression used by RA3 .big entries.
/// </summary>
public static class RefPack
{
    public static bool IsRefPack(ReadOnlySpan<byte> data)
    {
        return data.Length >= 5 && (data[0] & 0x3E) == 0x10 && data[1] == 0xFB;
    }

    public static byte[] DecompressIfNeeded(byte[] data)
    {
        return IsRefPack(data) ? Decompress(data) : data;
    }

    public static byte[] Decompress(ReadOnlySpan<byte> input)
    {
        if (!IsRefPack(input))
            throw new InvalidDataException("Data does not start with a valid RefPack (0x10FB) header.");

        byte flags = input[0];
        int pos = 2;

        // Bit 0: compressed size field present before uncompressed size
        bool longSizes = (flags & 0x80) != 0;
        int sizeBytes = longSizes ? 4 : 3;

        if ((flags & 0x01) != 0)
            pos += sizeBytes;

        if (pos + sizeBytes > input.Length)
            throw new InvalidDataException("Truncated RefPack header.");

        int uncompressedSize = 0;
        for (int i = 0; i < sizeBytes; i++)
            uncompressedSize = (uncompressedSize << 8) | input[pos++];

        if (uncompressedSize < 0 || uncompressedSize > 512 * 1024 * 1024)
            throw new InvalidDataException($"Invalid RefPack uncompressed size: {uncompressedSize}");

        byte[] output = new byte[uncompressedSize];
        int outPos = 0;

        while (pos < input.Length)
        {
            byte b0 = input[pos++];

            if (b0 < 0x80)
            {
                // 2-byte command: 0-3 literals, 3-10 copy, 1-1024 offset
                byte b1 = input[pos++];
                int plainLen = b0 & 0x03;
                CopyLiterals(input, ref pos, output, ref outPos, plainLen);

                int copyLen = ((b0 & 0x1C) >> 2) + 3;
                int copyOff = ((b0 & 0x60) << 3) + b1 + 1;
                CopyBackRef(output, ref outPos, copyOff, copyLen);
            }
            else if (b0 < 0xC0)
            {
                // 3-byte command: 0-3 literals, 4-67 copy, 1-16384 offset
                byte b1 = input[pos++];
                byte b2 = input[pos++];
                int plainLen = (b1 & 0xC0) >> 6;
                CopyLiterals(input, ref pos, output, ref outPos, plainLen);

                int copyLen = (b0 & 0x3F) + 4;
                int copyOff = ((b1 & 0x3F) << 8) + b2 + 1;
                CopyBackRef(output, ref outPos, copyOff, copyLen);
            }
            else if (b0 < 0xE0)
            {
                // 4-byte command: 0-3 literals, 5-1028 copy, 1-131072 offset
                byte b1 = input[pos++];
                byte b2 = input[pos++];
                byte b3 = input[pos++];
                int plainLen = b0 & 0x03;
                CopyLiterals(input, ref pos, output, ref outPos, plainLen);

                int copyLen = ((b0 & 0x0C) << 6) + b3 + 5;
                int copyOff = ((b0 & 0x10) << 12) + (b1 << 8) + b2 + 1;
                CopyBackRef(output, ref outPos, copyOff, copyLen);
            }
            else if (b0 < 0xFC)
            {
                // 1-byte literal run: 4..112 bytes
                int plainLen = ((b0 & 0x1F) + 1) * 4;
                CopyLiterals(input, ref pos, output, ref outPos, plainLen);
            }
            else
            {
                // Stop code with 0..3 trailing literals
                int plainLen = b0 & 0x03;
                CopyLiterals(input, ref pos, output, ref outPos, plainLen);
                break;
            }
        }

        if (outPos != uncompressedSize)
            throw new InvalidDataException($"RefPack size mismatch: expected {uncompressedSize}, got {outPos}.");

        return output;
    }

    private static void CopyLiterals(ReadOnlySpan<byte> input, ref int pos, byte[] output, ref int outPos, int count)
    {
        if (count == 0) return;
        if (pos + count > input.Length || outPos + count > output.Length)
            throw new InvalidDataException("RefPack literal copy out of bounds.");

        input.Slice(pos, count).CopyTo(output.AsSpan(outPos, count));
        pos += count;
        outPos += count;
    }

    private static void CopyBackRef(byte[] output, ref int outPos, int offset, int count)
    {
        int src = outPos - offset;
        if (src < 0 || outPos + count > output.Length)
            throw new InvalidDataException($"RefPack back-reference out of bounds (src={src}, outPos={outPos}, count={count}).");

        for (int i = 0; i < count; i++)
            output[outPos++] = output[src++];
    }
}
