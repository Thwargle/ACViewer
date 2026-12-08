using System.Buffers.Binary;
using System.Numerics;

namespace ACViewer.AC2;

public sealed record MeshVertex(Vector3 Position, Vector3 Normal, Vector2 UV, byte[] Bones, float[] Weights);
public sealed record MeshFragment(int Material, int Detail, uint DetailMask, int[] Indices);

public sealed class Mesh
{
    public uint Id { get; }
    public uint VertexFormat { get; }
    public uint[] Materials { get; }
    public MeshVertex[] Vertices { get; }
    public Vector2[][] TextureCoordinates { get; }
    public IReadOnlyList<MeshFragment> Fragments { get; }
    public int HighestDetail => (Fragments.FirstOrDefault(f => (f.DetailMask & 4) != 0)
        ?? Fragments.FirstOrDefault())?.Detail ?? 0;

    public Mesh(byte[] bytes, uint id)
    {
        Id = id;
        var r = new RecordReader(bytes, id);
        r.Identity();
        r.U32(); // mesh category
        Materials = new uint[r.Count(4)];
        for (var i = 0; i < Materials.Length; i++) Materials[i] = r.U32();
        VertexFormat = r.U32();
        var layout = new VertexLayout(VertexFormat);
        Vertices = new MeshVertex[r.Count(layout.Stride, 1_000_000)];
        TextureCoordinates = Enumerable.Range(0, layout.UVCount).Select(_ => new Vector2[Vertices.Length]).ToArray();
        for (var i = 0; i < Vertices.Length; i++)
        {
            var raw = r.Take(layout.Stride);
            var position = Vector(raw, 0);
            var normal = layout.Normal >= 0 ? Vector(raw, layout.Normal) : Vector3.Zero;
            var uv = layout.UV >= 0 ? new Vector2(Float(raw, layout.UV), Float(raw, layout.UV + 4)) : Vector2.Zero;
            for (var set = 0; set < TextureCoordinates.Length; set++)
                TextureCoordinates[set][i] = new Vector2(Float(raw, layout.UV + set * 8), Float(raw, layout.UV + set * 8 + 4));
            var bones = raw.Slice(layout.Bones, layout.BoneCount).ToArray();
            var weights = new float[layout.BoneCount];
            for (var b = 0; b < weights.Length; b++)
            {
                weights[b] = Float(raw, layout.Bones + layout.BoneCount + b * 4);
                if (weights[b] < 0) throw new InvalidDataException($"{id:X8}: negative skin weight.");
            }
            Vertices[i] = new MeshVertex(position, normal, uv, bones, weights);
        }
        r.Align();
        for (var i = 0; i < 10; i++) r.Float(); // bounding box and sphere
        var levels = r.Count(12);
        var fragments = new List<MeshFragment>();
        for (var level = 0; level < levels; level++)
        {
            r.U32(); // degrade type
            var mask = r.U32();
            var count = r.Count(8);
            for (var f = 0; f < count; f++)
            {
                var material = r.U32();
                var indices = new int[r.Count(2, 3_000_000)];
                if (material >= Math.Max(1, Materials.Length) || indices.Length % 3 != 0)
                    throw new InvalidDataException($"{id:X8}: invalid triangle list.");
                for (var i = 0; i < indices.Length; i++)
                {
                    indices[i] = r.U16();
                    if (indices[i] >= Vertices.Length) throw new InvalidDataException($"{id:X8}: vertex index out of bounds.");
                }
                r.Align();
                fragments.Add(new MeshFragment((int)material, level, mask, indices));
            }
        }
        // The remaining collision polygons and BSP are not needed for a render preview.
        Fragments = fragments.AsReadOnly();
    }

    private static float Float(ReadOnlySpan<byte> data, int offset)
    {
        var value = BitConverter.UInt32BitsToSingle(BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4)));
        if (!float.IsFinite(value)) throw new InvalidDataException("Non-finite vertex value.");
        return value;
    }
    private static Vector3 Vector(ReadOnlySpan<byte> data, int offset) => new(Float(data, offset), Float(data, offset + 4), Float(data, offset + 8));

    private sealed class VertexLayout
    {
        public int Stride { get; }
        public int Normal { get; }
        public int UV { get; }
        public int UVCount { get; }
        public int Bones { get; }
        public int BoneCount { get; }
        public VertexLayout(uint format)
        {
            var position = format & 0xE;
            if (position == 0 || position == 4 || (format & 0x8E00F001) != 0)
                throw new NotSupportedException($"Unsupported vertex format {format:X8}.");
            var blendWords = position >= 6 ? (int)(position - 4) / 2 : 0;
            var size = 12 + blendWords * 4;
            Normal = (format & 0x10) != 0 ? size : -1;
            if (Normal >= 0) size += 12;
            foreach (var bit in new uint[] { 0x20, 0x40, 0x80 }) if ((format & bit) != 0) size += 4;
            foreach (var bit in new uint[] { 0x10000000, 0x20000000, 0x40000000 }) if ((format & bit) != 0) size += 12;
            var uvCount = (int)(format >> 8 & 15);
            UVCount = uvCount;
            if (uvCount > 8) throw new NotSupportedException("More than eight texture coordinate sets.");
            UV = uvCount > 0 ? size : -1;
            size += uvCount * 8;
            Bones = size;
            BoneCount = (int)(format >> 16 & 255);
            size += BoneCount * 5;
            if ((format & 0x01000000) != 0) size = (size + 31) & ~31;
            Stride = size;
        }
    }
}
