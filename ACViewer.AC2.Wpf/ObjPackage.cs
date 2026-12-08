using System.IO;
using System.Numerics;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ACViewer.AC2.Wpf;

internal sealed record ObjExportResult(string MaterialPath, string TextureDirectory, int MaterialCount, int ImageCount, string[] Warnings);

internal static class ObjPackage
{
    public static ObjExportResult Export(IReadOnlyList<ModelPart> parts, ModelTextures textures, string path)
    {
        path = Path.GetFullPath(path);
        if (!Path.GetExtension(path).Equals(".obj", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose an .obj filename for the model export.");
        var directory = Path.GetDirectoryName(path)!;
        // Safe relative names also work in OBJ importers that split filenames on spaces.
        var stem = new string(Path.GetFileNameWithoutExtension(path).Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_').ToArray());
        if (stem.Length == 0) stem = "model";
        string materialPath, textureDirectory, textureFolder;
        var suffix = 0;
        do
        {
            var name = stem + (suffix == 0 ? "" : $"_{suffix}");
            materialPath = Path.Combine(directory, name + ".mtl");
            textureFolder = name + "_textures";
            textureDirectory = Path.Combine(directory, textureFolder);
            suffix++;
        } while (Path.Exists(materialPath) || Path.Exists(textureDirectory));

        var created = new List<string>();
        var temporaryObj = Path.Combine(directory, ".acviewer-" + Guid.NewGuid().ToString("N") + ".tmp");
        var madeDirectory = false;
        var warnings = textures.Warnings.Distinct().ToList();
        var materials = new Dictionary<uint, ObjMaterial>();
        try
        {
            // Never overwrite a pre-existing sidecar. Publish the OBJ only after all dependencies succeed.
            using (var stream = new FileStream(materialPath, FileMode.CreateNew))
            using (var mtl = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                created.Add(materialPath);
                Directory.CreateDirectory(textureDirectory);
                madeDirectory = true;
                foreach (var (id, texture) in textures.Textures.OrderBy(t => t.Key))
                    Save(texture.Image, $"texture_{id:X8}.png");
                foreach (var (id, source) in textures.Materials.OrderBy(m => m.Key))
                {
                    if (source.BaseStage() is not { } pass || !textures.Textures.TryGetValue(pass.Stage.TextureId, out var texture)) continue;
                    if (pass.Stage.Projected)
                    {
                        warnings.Add($"Material {id:X8}: projected coordinates are unsupported; exported neutral material.");
                        continue;
                    }
                    if (parts.Any(p => p.Mesh.Fragments.Any(f => f.Detail == p.Mesh.HighestDetail &&
                        f.Material < p.Mesh.Materials.Length && p.Mesh.Materials[f.Material] == id) && pass.Stage.CoordinateSet >= p.Mesh.TextureCoordinates.Length))
                        warnings.Add($"Material {id:X8}: missing texture coordinates on some parts; those parts use neutral shading.");
                    var bitmap = texture.ForMaterial(pass.Layer, pass.Stage);
                    var colorName = $"material_{id:X8}.png";
                    // Many OBJ importers require a separate grayscale map_d for transparency.
                    var stride = bitmap.PixelWidth * 4;
                    var pixels = new byte[stride * bitmap.PixelHeight];
                    bitmap.CopyPixels(pixels, stride, 0);
                    var alpha = new byte[bitmap.PixelWidth * bitmap.PixelHeight];
                    for (var i = 0; i < alpha.Length; i++)
                    {
                        alpha[i] = pixels[i * 4 + 3];
                        pixels[i * 4 + 3] = 255; // map_d carries opacity, avoiding double application by importers.
                    }
                    Save(BitmapSource.Create(bitmap.PixelWidth, bitmap.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride), colorName);
                    string? opacityMap = null;
                    if (alpha.Any(a => a != 255))
                    {
                        var alphaName = $"material_{id:X8}_opacity.png";
                        Save(BitmapSource.Create(bitmap.PixelWidth, bitmap.PixelHeight, 96, 96, PixelFormats.Gray8, null, alpha, bitmap.PixelWidth), alphaName);
                        opacityMap = textureFolder + "/" + alphaName;
                    }
                    // The preview's tint/opacity is baked into this per-material PNG, not applied twice in MTL.
                    materials.Add(id, new ObjMaterial(Vector4.One, (int)pass.Stage.CoordinateSet, textureFolder + "/" + colorName, opacityMap));
                }
                using var objStream = new FileStream(temporaryObj, FileMode.CreateNew);
                created.Add(temporaryObj);
                using var obj = new StreamWriter(objStream, new UTF8Encoding(false));
                ObjWriter.Write(parts, obj, mtl, Path.GetFileName(materialPath), materials);
            }
            File.Move(temporaryObj, path, true);
            return new ObjExportResult(materialPath, textureDirectory, materials.Count,
                created.Count(f => Path.GetExtension(f) == ".png"), warnings.Distinct().ToArray());
        }
        catch
        {
            // Only remove files created by this attempt; leave earlier exports and the selected OBJ intact.
            foreach (var file in created)
                try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            if (madeDirectory)
                try { Directory.Delete(textureDirectory); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }

        void Save(BitmapSource bitmap, string name)
        {
            var output = Path.Combine(textureDirectory, name);
            using var stream = new FileStream(output, FileMode.CreateNew);
            created.Add(output);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            encoder.Save(stream);
        }
    }
}
