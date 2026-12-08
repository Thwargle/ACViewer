using System.Globalization;
using System.Numerics;

namespace ACViewer.AC2;

public sealed record ObjMaterial(Vector4 Color, int CoordinateSet = 0, string? ColorMap = null, string? OpacityMap = null);

/// <summary>Writes static OBJ/MTL data; image encoding belongs to the caller.</summary>
public static class ObjWriter
{
    public static Vector4 NeutralColor(int slot)
    {
        uint[] colors = [0xB9CFDC, 0xA8BDC9, 0xD8C8AF, 0x92B3B5, 0xBBB4CF];
        var rgb = colors[slot % colors.Length];
        return new Vector4((rgb >> 16 & 255) / 255f, (rgb >> 8 & 255) / 255f, (rgb & 255) / 255f, 1);
    }

    public static void Write(IReadOnlyList<ModelPart> parts, TextWriter obj,
        TextWriter? mtl = null, string? libraryName = null, IReadOnlyDictionary<uint, ObjMaterial>? materials = null)
    {
        if ((mtl == null) != (libraryName == null)) throw new ArgumentException("MTL writer and name must be supplied together.");
        obj.WriteLine("# ACViewer AC2 static bind pose; base-color materials only.");
        if (libraryName != null) obj.WriteLine($"mtllib {libraryName}");
        var usedMaterials = new Dictionary<string, ObjMaterial>();
        var vertexOffset = 1; var uvOffset = 1; var normalOffset = 1;
        foreach (var part in parts)
        {
            var mesh = part.Mesh;
            obj.WriteLine($"o mesh_{mesh.Id:X8}_{vertexOffset}");
            foreach (var vertex in mesh.Vertices)
            {
                var p = Vector3.Transform(vertex.Position, part.Transform);
                obj.WriteLine(FormattableString.Invariant($"v {p.X:R} {p.Y:R} {p.Z:R}"));
            }
            // Keep separate UV indices: different fragments can select different coordinate sets.
            var sets = mesh.TextureCoordinates.Length > 0 ? mesh.TextureCoordinates : [new Vector2[mesh.Vertices.Length]];
            foreach (var set in sets)
                foreach (var uv in set) obj.WriteLine(FormattableString.Invariant($"vt {uv.X:R} {1 - uv.Y:R}"));
            var hasNormals = Matrix4x4.Invert(part.Transform, out var inverse) && mesh.Vertices.All(v => v.Normal.LengthSquared() > 0);
            if (hasNormals)
            {
                var normalMatrix = Matrix4x4.Transpose(inverse);
                foreach (var vertex in mesh.Vertices)
                {
                    var n = Vector3.Normalize(Vector3.TransformNormal(vertex.Normal, normalMatrix));
                    obj.WriteLine(FormattableString.Invariant($"vn {n.X:R} {n.Y:R} {n.Z:R}"));
                }
            }
            var mirrored = part.Transform.GetDeterminant() < 0;
            foreach (var fragment in mesh.Fragments.Where(f => f.Detail == mesh.HighestDetail && f.Indices.Length > 0))
            {
                var id = fragment.Material < mesh.Materials.Length ? mesh.Materials[fragment.Material] : 0;
                var name = $"neutral_{fragment.Material}";
                var material = new ObjMaterial(NeutralColor(fragment.Material));
                if (materials != null && materials.TryGetValue(id, out var candidate) &&
                    (candidate.ColorMap == null || candidate.CoordinateSet >= 0 && candidate.CoordinateSet < mesh.TextureCoordinates.Length))
                {
                    name = $"material_{id:X8}";
                    material = candidate;
                }
                if (mtl != null)
                {
                    usedMaterials.TryAdd(name, material);
                    obj.WriteLine($"usemtl {name}");
                }
                var setOffset = uvOffset + (material.ColorMap == null ? 0 : material.CoordinateSet) * mesh.Vertices.Length;
                string Index(int i) => hasNormals
                    ? string.Create(CultureInfo.InvariantCulture, $"{vertexOffset + i}/{setOffset + i}/{normalOffset + i}")
                    : string.Create(CultureInfo.InvariantCulture, $"{vertexOffset + i}/{setOffset + i}");
                for (var i = 0; i < fragment.Indices.Length; i += 3)
                {
                    var a = fragment.Indices[i];
                    var b = fragment.Indices[i + (mirrored ? 2 : 1)];
                    var c = fragment.Indices[i + (mirrored ? 1 : 2)];
                    obj.WriteLine($"f {Index(a)} {Index(b)} {Index(c)}");
                }
            }
            vertexOffset += mesh.Vertices.Length;
            uvOffset += sets.Length * mesh.Vertices.Length;
            if (hasNormals) normalOffset += mesh.Vertices.Length;
        }
        if (mtl == null) return;
        mtl.WriteLine("# ACViewer AC2 base-color materials; additional game shader passes are not represented.");
        foreach (var (name, material) in usedMaterials)
        {
            var color = Vector4.Clamp(material.Color, Vector4.Zero, Vector4.One);
            mtl.WriteLine($"newmtl {name}");
            mtl.WriteLine("Ka 0 0 0");
            mtl.WriteLine(FormattableString.Invariant($"Kd {color.X:R} {color.Y:R} {color.Z:R}"));
            mtl.WriteLine("Ks 0 0 0");
            mtl.WriteLine(FormattableString.Invariant($"d {color.W:R}"));
            mtl.WriteLine("illum 1");
            if (material.ColorMap != null) mtl.WriteLine($"map_Kd {material.ColorMap}");
            if (material.OpacityMap != null) mtl.WriteLine($"map_d {material.OpacityMap}");
            mtl.WriteLine();
        }
    }
}
