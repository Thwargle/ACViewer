using System.IO;

namespace ACViewer.AC2.Wpf;

internal sealed class ModelTextures
{
    public Dictionary<uint, AC2.Material> Materials { get; } = new();
    public Dictionary<uint, TexturePreview> Textures { get; } = new();
    public List<string> Warnings { get; } = new();

    public static ModelTextures Load(DatArchive archive, IReadOnlyList<ModelPart>? parts, uint recordId, bool useHighres)
    {
        var result = new ModelTextures();
        DatArchive? companion = null;
        try
        {
            if (useHighres)
            {
                var path = Path.Combine(Path.GetDirectoryName(archive.FilePath)!, "highres.dat");
                if (!path.Equals(archive.FilePath, StringComparison.OrdinalIgnoreCase) && File.Exists(path))
                {
                    try
                    {
                        companion = new DatArchive(path);
                        // Do not use an unrelated archive merely because it was named highres.dat.
                        if (companion.DataSet != 1 || companion.Subset != 0x69466948 || // "HiFi"
                            companion.EngineVersion != archive.EngineVersion || companion.GameVersion != archive.GameVersion)
                            throw new InvalidDataException("highres.dat does not match this archive's format metadata.");
                    }
                    catch (Exception e) when (IsAssetError(e))
                    {
                        companion?.Dispose(); companion = null;
                        result.Warnings.Add(e.Message + " Using available portal textures.");
                    }
                }
            }
            var loader = new TextureLoader(archive, companion);
            var textureIds = new HashSet<uint>();
            if (parts == null) textureIds.Add(recordId);
            else
            {
                foreach (var id in parts.SelectMany(p => p.Mesh.Fragments.Where(f => f.Detail == p.Mesh.HighestDetail)
                    .Where(f => f.Material < p.Mesh.Materials.Length).Select(f => p.Mesh.Materials[f.Material])).Where(id => id != 0).Distinct())
                {
                    try
                    {
                        var material = new AC2.Material(archive.Read, id);
                        result.Materials.Add(id, material);
                        foreach (var texture in material.Layers.SelectMany(l => l.Stages).Select(s => s.TextureId).Where(t => t != 0)) textureIds.Add(texture);
                        if (material.BaseStage() == null) result.Warnings.Add($"{id:X8}: no supported base-texture pass; using neutral shading.");
                    }
                    catch (Exception e) when (IsAssetError(e)) { result.Warnings.Add($"Material {id:X8}: {e.Message}"); }
                }
            }
            long pixelBudget = 0;
            foreach (var id in textureIds)
            {
                try
                {
                    var asset = loader.Load(id);
                    // Bound the aggregate decoded image memory for a single selected model.
                    pixelBudget += asset.Surface.IsJpeg ? Surface.MaxPixels : (long)asset.Surface.Width * asset.Surface.Height;
                    if (pixelBudget > 64 * 1024 * 1024) throw new NotSupportedException("Model texture budget exceeded.");
                    result.Textures.Add(id, TexturePreview.Create(asset));
                }
                catch (Exception e) when (IsAssetError(e)) { result.Warnings.Add($"Texture {id:X8}: {e.Message}"); }
            }
        }
        finally { companion?.Dispose(); }
        return result;
    }

    private static bool IsAssetError(Exception e) => e is IOException or InvalidDataException or
        NotSupportedException or KeyNotFoundException or ArgumentException or FormatException or OverflowException;
}
