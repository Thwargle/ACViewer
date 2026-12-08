using System.Buffers.Binary;

namespace ACViewer.AC2;

public sealed record TextureAsset(uint Id, Surface Surface, string SourcePath);

/// <summary>Resolves texture mip chains using a selected portal and its optional highres companion.</summary>
public sealed class TextureLoader
{
    private readonly DatArchive portal;
    private readonly DatArchive? highres;
    private readonly Dictionary<uint, TextureAsset> cache = new();

    public TextureLoader(DatArchive portal, DatArchive? highres = null)
    {
        if (portal.DataSet != 1) throw new NotSupportedException("Textures require a portal dataset.");
        if (highres != null && (highres.DataSet != 1 || highres.EngineVersion != portal.EngineVersion || highres.GameVersion != portal.GameVersion))
            throw new InvalidDataException("The texture companion is not compatible with this portal archive.");
        this.portal = portal;
        this.highres = highres;
    }

    public TextureAsset Load(uint id)
    {
        if (cache.TryGetValue(id, out var cached)) return cached;
        var surfaceIds = new List<uint>();
        if (id >> 24 == 0x41) surfaceIds.Add(id);
        else if (id >> 24 == 0x40)
        {
            var r = new RecordReader(portal.Read(id), id);
            r.Identity();
            var textureType = r.U32();
            if (textureType != 2) throw new NotSupportedException($"{id:X8}: texture type {textureType} is not a 2D texture.");
            var count = r.Count(4, 32);
            if (count == 0) throw new InvalidDataException("Empty texture mip chain.");
            for (var i = 0; i < count; i++)
            {
                var surface = r.U32();
                if (surface >> 24 != 0x41) throw new InvalidDataException("Texture references a non-surface record.");
                surfaceIds.Add(surface);
            }
            r.End();
        }
        else throw new NotSupportedException($"{id:X8}: not an AC2 texture or surface.");
        TextureAsset? best = null;
        foreach (var surfaceId in surfaceIds)
        {
            var source = highres?.Entries.ContainsKey(surfaceId) == true ? highres : portal;
            if (!source.Entries.ContainsKey(surfaceId)) continue;
            var surface = new Surface(source.Read(surfaceId), surfaceId);
            if (best == null || (long)surface.Width * surface.Height > (long)best.Surface.Width * best.Surface.Height)
                best = new TextureAsset(id, surface, source.FilePath);
        }
        if (best == null) throw new KeyNotFoundException($"{id:X8}: no surface mip is present. Open the matching highres.dat if available.");
        cache[id] = best;
        return best;
    }
}

public sealed class Surface
{
    public const int MaxPixels = 16 * 1024 * 1024;
    public uint Id { get; }
    public int Width { get; }
    public int Height { get; }
    public uint Format { get; }
    public byte[] Payload { get; }
    public bool IsJpeg => Format == 500;
    public string FormatName => Format switch
    {
        20 => "BGR24", 21 => "BGRA32", 28 => "A8", 500 => "JPEG",
        0x31545844 => "DXT1", 0x32545844 => "DXT2", 0x33545844 => "DXT3",
        0x34545844 => "DXT4", 0x35545844 => "DXT5", _ => $"0x{Format:X8}"
    };

    public Surface(byte[] bytes, uint id)
    {
        Id = id;
        var r = new RecordReader(bytes, id);
        r.Identity();
        r.U32();
        Width = checked((int)r.U32());
        Height = checked((int)r.U32());
        Format = r.U32();
        Payload = r.Take(r.Count(1, DatArchive.MaxRecordBytes)).ToArray();
        r.End();
        if (!IsJpeg && (Width < 1 || Height < 1 || (long)Width * Height > MaxPixels))
            throw new InvalidDataException($"{id:X8}: invalid or oversized surface dimensions.");
        var expected = Format switch
        {
            20 => (long)Width * Height * 3,
            21 => (long)Width * Height * 4,
            28 => (long)Width * Height,
            0x31545844 => ((long)Width + 3) / 4 * ((Height + 3L) / 4) * 8,
            0x32545844 or 0x33545844 or 0x34545844 or 0x35545844 => ((long)Width + 3) / 4 * ((Height + 3L) / 4) * 16,
            500 => Payload.Length,
            _ => throw new NotSupportedException($"{id:X8}: unsupported surface format {FormatName}.")
        };
        if (Payload.Length != expected) throw new InvalidDataException($"{id:X8}: pixel data size does not match dimensions.");
    }

    public byte[] DecodeBgra()
    {
        if (IsJpeg) throw new NotSupportedException("JPEG surfaces are decoded by the image viewer.");
        var pixels = new byte[checked(Width * Height * 4)];
        if (Format is 20 or 21 or 28)
        {
            var stride = Format == 20 ? 3 : Format == 21 ? 4 : 1;
            for (var i = 0; i < Width * Height; i++)
            {
                if (Format != 28) Array.Copy(Payload, i * stride, pixels, i * 4, 3);
                pixels[i * 4 + 3] = Format == 28 ? Payload[i] : Format == 21 ? Payload[i * 4 + 3] : (byte)255;
            }
            return pixels;
        }
        var blockSize = Format == 0x31545844 ? 8 : 16;
        var blocksWide = (Width + 3) / 4;
        Span<byte> colors = stackalloc byte[16];
        Span<byte> alpha = stackalloc byte[8];
        for (var by = 0; by < (Height + 3) / 4; by++)
        for (var bx = 0; bx < blocksWide; bx++)
        {
            var block = Payload.AsSpan((by * blocksWide + bx) * blockSize, blockSize);
            var colorBlock = block[(blockSize - 8)..];
            var c0 = BinaryPrimitives.ReadUInt16LittleEndian(colorBlock);
            var c1 = BinaryPrimitives.ReadUInt16LittleEndian(colorBlock[2..]);
            Rgb565(c0, colors[..4]); Rgb565(c1, colors[4..8]);
            var transparent = blockSize == 8 && c0 <= c1;
            for (var channel = 0; channel < 3; channel++)
            {
                colors[8 + channel] = (byte)(transparent ? (colors[channel] + colors[4 + channel]) / 2 : (2 * colors[channel] + colors[4 + channel]) / 3);
                colors[12 + channel] = transparent ? (byte)0 : (byte)((colors[channel] + 2 * colors[4 + channel]) / 3);
            }
            colors[11] = 255; colors[15] = transparent ? (byte)0 : (byte)255;
            var indices = BinaryPrimitives.ReadUInt32LittleEndian(colorBlock[4..]);
            ulong alphaBits = 0;
            var dxt5 = Format is 0x34545844 or 0x35545844;
            if (dxt5)
            {
                alpha[0] = block[0]; alpha[1] = block[1];
                if (alpha[0] > alpha[1])
                    for (var k = 2; k < 8; k++) alpha[k] = (byte)(((8 - k) * alpha[0] + (k - 1) * alpha[1]) / 7);
                else
                {
                    for (var k = 2; k < 6; k++) alpha[k] = (byte)(((6 - k) * alpha[0] + (k - 1) * alpha[1]) / 5);
                    alpha[6] = 0; alpha[7] = 255;
                }
                for (var k = 0; k < 6; k++) alphaBits |= (ulong)block[2 + k] << (k * 8);
            }
            for (var p = 0; p < 16; p++)
            {
                var x = bx * 4 + p % 4; var y = by * 4 + p / 4;
                if (x >= Width || y >= Height) continue;
                var output = pixels.AsSpan((y * Width + x) * 4, 4);
                colors.Slice((int)(indices >> (2 * p) & 3) * 4, 4).CopyTo(output);
                if (blockSize == 16)
                    output[3] = dxt5 ? alpha[(int)(alphaBits >> (3 * p) & 7)] : (byte)((block[p / 2] >> (4 * (p % 2)) & 15) * 17);
                if (Format is 0x32545844 or 0x34545844 && output[3] > 0)
                    for (var c = 0; c < 3; c++) output[c] = (byte)Math.Min(255, output[c] * 255 / output[3]);
            }
        }
        return pixels;
    }

    private static void Rgb565(ushort value, Span<byte> color)
    {
        var b = value & 31; var g = value >> 5 & 63; var r = value >> 11 & 31;
        color[0] = (byte)((b << 3) | (b >> 2));
        color[1] = (byte)((g << 2) | (g >> 4));
        color[2] = (byte)((r << 3) | (r >> 2));
        color[3] = 255;
    }
}
