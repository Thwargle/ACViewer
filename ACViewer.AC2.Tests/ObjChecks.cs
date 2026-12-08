using System.Globalization;
using System.Numerics;
using ACViewer.AC2;

internal static class ObjChecks
{
    public static Mesh Triangle()
    {
        using var ms = new MemoryStream(); using var w = new BinaryWriter(ms);
        w.Write(0x06000001u); w.Write(0); w.Write(2); w.Write(0x31000001u); w.Write(0x31000002u);
        w.Write(0x212u); w.Write(3);
        foreach (var p in new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY })
        {
            w.Write(p.X); w.Write(p.Y); w.Write(p.Z);
            w.Write(1f); w.Write(1f); w.Write(0f);
            w.Write(p.X); w.Write(p.Y); w.Write(p.X + 0.25f); w.Write(p.Y + 0.25f);
        }
        w.Write(new byte[40]); w.Write(2);
        for (var lod = 0; lod < 2; lod++)
        {
            w.Write(0); w.Write(lod == 0 ? 4 : 1); w.Write(2);
            for (var material = 0; material < 2; material++)
            {
                w.Write(material); w.Write(3);
                w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)2); w.Write((ushort)0);
            }
        }
        return new Mesh(ms.ToArray(), 0x06000001);
    }

    public static int Run()
    {
        var count = 0;
        void Check(bool value, string name) { if (!value) throw new Exception(name); count++; }
        var mesh = Triangle();
        ModelPart[] parts = [new(mesh, Matrix4x4.CreateScale(2, 1, 1)), new(mesh, Matrix4x4.CreateScale(-1, 1, 1))];
        var materials = new Dictionary<uint, ObjMaterial>
        {
            [0x31000001] = new(Vector4.One, 1, "triangle_textures/color.png", "triangle_textures/alpha.png"),
            [0x31000002] = new(new Vector4(0.25f, 0.5f, 0.75f, 0.5f))
        };
        using var obj = new StringWriter(); using var mtl = new StringWriter();
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            ObjWriter.Write(parts, obj, mtl, "triangle.mtl", materials);
        }
        finally { CultureInfo.CurrentCulture = culture; }
        var text = obj.ToString(); var library = mtl.ToString();
        Check(text.Contains("mtllib triangle.mtl"), "OBJ references material library");
        Check(text.Split('\n').Count(l => l.StartsWith("f ")) == 4, "export selects highest LOD across parts");
        Check(text.Contains("f 1/4/1 2/5/2 3/6/3"), "material selects second UV set");
        Check(text.Contains("f 4/10/4 6/12/6 5/11/5"), "mirrored part winding and independent offsets");
        Check(text.Contains("vt 0.25 0.75"), "UV V is flipped and numeric output is culture independent");
        var normal = text.Split('\n').First(l => l.StartsWith("vn ")).Split(' ').Skip(1).Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();
        Check(Math.Abs(normal[0] - 0.4472136f) < 0.00001f && Math.Abs(normal[1] - 0.8944272f) < 0.00001f, "inverse transpose normals for nonuniform scale");
        Check(library.Split('\n').Count(l => l.StartsWith("newmtl ")) == 2, "materials are shared across parts");
        Check(library.Contains("Kd 0.25 0.5 0.75") && library.Contains("d 0.5"), "MTL color and opacity");
        Check(library.Contains("map_Kd triangle_textures/color.png") && library.Contains("map_d triangle_textures/alpha.png"), "relative color and opacity maps");
        materials[0x31000001] = materials[0x31000001] with { CoordinateSet = 8 };
        using var fallbackObj = new StringWriter(); using var fallbackMtl = new StringWriter();
        ObjWriter.Write(parts, fallbackObj, fallbackMtl, "fallback.mtl", materials);
        Check(fallbackObj.ToString().Contains("usemtl neutral_0") && !fallbackMtl.ToString().Contains("map_Kd"), "unsupported coordinates use neutral material");
        return count;
    }
}
