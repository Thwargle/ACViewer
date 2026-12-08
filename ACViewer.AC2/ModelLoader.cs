using System.Numerics;

namespace ACViewer.AC2;

public sealed record ModelPart(Mesh Mesh, Matrix4x4 Transform);

public static class ModelLoader
{
    public static IReadOnlyList<ModelPart> Load(DatArchive archive, uint id)
    {
        if (archive.DataSet != 1) throw new NotSupportedException("Model previews require the portal dataset. Cell and language IDs use different record types.");
        if ((id >> 24) == 6) return new[] { new ModelPart(new Mesh(archive.Read(id), id), Matrix4x4.Identity) };
        if ((id >> 24) != 4) throw new NotSupportedException("3D preview supports AC2 Mesh (06) and Setup (04) records.");
        var setup = new Setup(archive.Read(id), id);
        var parts = new List<ModelPart>();
        long totalVertices = 0;
        for (var i = 0; i < setup.Meshes.Length; i++)
        {
            var meshId = setup.Meshes[i];
            if (meshId == 0) continue;
            if ((meshId >> 24) != 6) throw new NotSupportedException($"Setup references unsupported mesh type {meshId:X8}.");
            var mesh = new Mesh(archive.Read(meshId), meshId);
            totalVertices += mesh.Vertices.Length;
            if (totalVertices > 2_000_000) throw new NotSupportedException("Model exceeds the preview vertex limit.");
            // Skinned vertices are authored in setup space. Rigid pieces use their bone placement.
            var skinned = mesh.Vertices.Any(v => v.Bones.Length != 0);
            parts.Add(new ModelPart(mesh, !skinned && i < setup.RestPose.Length ? setup.RestPose[i] : Matrix4x4.Identity));
        }
        return parts;
    }

    public static void ExportObj(IReadOnlyList<ModelPart> parts, string path)
    {
        using var writer = new StreamWriter(path);
        ObjWriter.Write(parts, writer);
    }
}
