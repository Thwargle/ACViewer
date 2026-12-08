using System.Buffers.Binary;
using System.Collections.ObjectModel;

namespace ACViewer.AC2;

public sealed record DatEntry(uint Id, uint Offset, uint Size, uint Stamp, uint DataSet)
{
    public string HexId => Id.ToString("X8");
    public bool IsModel => DataSet == 1 && Id >> 24 is 4 or 6;
    public string Kind => DataSet != 1 ? DataSet switch
    {
        2 => "Cell record", 3 => "Language record", _ => "Record"
    } : (Id >> 24) switch
    {
        0x01 => "Cell mesh", 0x04 => "Setup", 0x06 => "Mesh",
        0x1F => "Visual description", 0x2B => "Material", 0x30 => "Material modifier",
        0x31 => "Material instance", 0x40 => "Texture", 0x41 => "Surface", _ => "Record"
    };
    public override string ToString() => $"{HexId}  {Kind}  ({Size:N0} bytes)";
}

/// <summary>Read-only AC2 BT archive. All offsets and sizes are checked before reading.</summary>
public sealed class DatArchive : IDisposable
{
    public const int HeaderOffset = 300;
    public const int MaxRecordBytes = 64 * 1024 * 1024;
    private const int NodeBytes = 1228;
    private readonly FileStream file;
    private readonly object readLock = new();
    public string FilePath { get; }
    public uint BlockSize { get; }
    public uint DataSet { get; }
    public uint Subset { get; }
    public uint EngineVersion { get; }
    public uint GameVersion { get; }
    public IReadOnlyDictionary<uint, DatEntry> Entries { get; }

    // AC1's header is at 0x140. Check the signature, never infer the game from a filename.
    public static bool HasAc2Header(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length < HeaderOffset + 80) return false;
        stream.Position = HeaderOffset;
        Span<byte> magic = stackalloc byte[4];
        stream.ReadExactly(magic);
        return BinaryPrimitives.ReadUInt32LittleEndian(magic) == 0x5442;
    }

    public DatArchive(string path)
    {
        FilePath = Path.GetFullPath(path);
        file = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (file.Length < HeaderOffset + 80) throw Invalid("Truncated header");
            file.Position = HeaderOffset;
            var header = new byte[80];
            file.ReadExactly(header);
            if (Word(header, 0) != 0x5442) throw Invalid("Not an AC2 BT DAT archive");
            BlockSize = Word(header, 4);
            if (BlockSize < 256 || BlockSize > 65536 || (BlockSize & (BlockSize - 1)) != 0 ||
                Word(header, 8) != file.Length || file.Length % BlockSize != 0)
                throw Invalid("Invalid archive or block size");
            DataSet = Word(header, 12);
            Subset = Word(header, 16);
            EngineVersion = Word(header, 52);
            GameVersion = Word(header, 56);
            var entries = new Dictionary<uint, DatEntry>();
            var pending = new Stack<(uint Offset, ulong Min, ulong Max)>();
            var visited = new HashSet<uint>();
            pending.Push((Word(header, 32), 0, (ulong)uint.MaxValue + 1));
            while (pending.TryPop(out var next))
            {
                if (!visited.Add(next.Offset) || visited.Count > 1_000_000)
                    throw Invalid("Cyclic or excessively large B-tree");
                var node = ReadChain(next.Offset, NodeBytes);
                var count = Word(node, 248);
                if (count > 61) throw Invalid("Invalid B-tree node count");
                ulong lower = next.Min;
                var hasChildren = Word(node, 0) != 0;
                for (var i = 0; i < count; i++)
                {
                    var p = 252 + i * 16;
                    var entry = new DatEntry(Word(node, p), Word(node, p + 4), Word(node, p + 8), Word(node, p + 12), DataSet);
                    if (entry.Id < lower || entry.Id >= next.Max || entry.Size > MaxRecordBytes ||
                        (entry.Size > 0 && !ValidBlock(entry.Offset)) ||
                        (entry.Size == 0 && entry.Offset != 0) || !entries.TryAdd(entry.Id, entry))
                        throw Invalid("Invalid, duplicate, or unsorted B-tree entry");
                    if (hasChildren) pending.Push((Word(node, i * 4), lower, entry.Id));
                    lower = (ulong)entry.Id + 1;
                }
                if (hasChildren) pending.Push((Word(node, (int)count * 4), lower, next.Max));
            }
            Entries = new ReadOnlyDictionary<uint, DatEntry>(entries);
        }
        catch { file.Dispose(); throw; }
    }

    public byte[] Read(uint id)
    {
        if (!Entries.TryGetValue(id, out var entry))
            throw new KeyNotFoundException($"Record {id:X8} is not in {Path.GetFileName(FilePath)}.");
        lock (readLock) return ReadChain(entry.Offset, checked((int)entry.Size));
    }

    private bool ValidBlock(uint offset) => offset >= 1024 && offset % BlockSize == 0 &&
        (ulong)offset + BlockSize <= (ulong)file.Length;

    private byte[] ReadChain(uint offset, int length)
    {
        if (length < 0 || length > MaxRecordBytes || length > file.Length) throw Invalid("Invalid record size");
        var bytes = new byte[length];
        var visited = new HashSet<uint>();
        Span<byte> link = stackalloc byte[4];
        for (var position = 0; position < length;)
        {
            if (!ValidBlock(offset) || !visited.Add(offset)) throw Invalid("Invalid or cyclic block chain");
            file.Position = offset;
            file.ReadExactly(link);
            offset = BinaryPrimitives.ReadUInt32LittleEndian(link);
            if ((offset & 0x80000000) != 0) throw Invalid("Record points to a free block");
            var take = Math.Min(length - position, (int)BlockSize - 4);
            file.ReadExactly(bytes.AsSpan(position, take));
            position += take;
        }
        if (offset != 0) throw Invalid("Block chain exceeds declared length");
        return bytes;
    }

    private InvalidDataException Invalid(string message) => new($"{Path.GetFileName(FilePath)}: {message}.");
    private static uint Word(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset, 4));
    public void Dispose() { lock (readLock) file.Dispose(); }
    public override string ToString() => FilePath;
}
