using System.Buffers.Binary;
using System.Numerics;

namespace ACViewer.AC2;

internal sealed class RecordReader(byte[] data, uint id)
{
    public int Position { get; private set; }
    public int Remaining => data.Length - Position;
    public ReadOnlySpan<byte> Take(int size)
    {
        if (size < 0 || size > Remaining) throw new InvalidDataException($"{id:X8}: truncated record at byte {Position}.");
        var span = data.AsSpan(Position, size);
        Position += size;
        return span;
    }
    public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
    public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
    public float Float()
    {
        var value = BitConverter.UInt32BitsToSingle(U32());
        if (!float.IsFinite(value)) throw new InvalidDataException($"{id:X8}: non-finite geometry value.");
        return value;
    }
    public Vector3 Vector() => new(Float(), Float(), Float());
    public int Count(int itemBytes, int max = 65536)
    {
        var count = U32();
        if (count > max || (ulong)count * (uint)itemBytes > (ulong)Remaining)
            throw new InvalidDataException($"{id:X8}: invalid item count {count} at byte {Position - 4}.");
        return (int)count;
    }
    public void Identity()
    {
        if (U32() != id) throw new InvalidDataException($"{id:X8}: embedded record ID does not match the index.");
    }
    public void Align() => Take((4 - Position % 4) % 4);
    public void End()
    {
        if (Remaining != 0) throw new NotSupportedException($"{id:X8}: unsupported layout ({Remaining} trailing bytes).");
    }
}
