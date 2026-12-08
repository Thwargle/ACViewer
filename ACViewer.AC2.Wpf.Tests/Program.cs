using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ACViewer.AC2;
using ACViewer.AC2.Wpf;

internal static class Program
{
    private static int checks;
    private static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        checks++;
    }

    [STAThread]
    private static void Main(string[] args)
    {
        var folder = Path.Combine(Path.GetTempPath(), "ACViewer-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var textures = new ModelTextures();
            var records = new Dictionary<uint, byte[]>
            {
                [0x2B000001] = TextureChecks.TemplateBytes(true),
                [0x31000001] = TextureChecks.Words(0x31000001, 0x2B000001, 0, 0)
            };
            textures.Materials.Add(0x31000001, new Material(id => records[id], 0x31000001));
            var surface = new Surface(TextureChecks.SurfaceBytes(1, 1, 21, [20, 40, 80, 128]), 0x41000001);
            textures.Textures.Add(0x400000FF, TexturePreview.Create(new TextureAsset(0x400000FF, surface, "synthetic.dat")));
            ModelPart[] parts = [new(ObjChecks.Triangle(), Matrix4x4.Identity)];
            var path = Path.Combine(folder, "test model #1.obj");
            var result = ObjPackage.Export(parts, textures, path);
            ValidatePackage(path);
            Check(Path.GetFileName(result.MaterialPath) == "test_model__1.mtl", "portable sidecar names");
            Check(result.ImageCount == 3, "original texture, material color, and opacity PNGs");
            Check(Pixels(Path.Combine(result.TextureDirectory, "material_31000001.png"))[3] == 255, "color map opacity is not applied twice");
            Check(Pixels(Path.Combine(result.TextureDirectory, "material_31000001_opacity.png"))[0] == 128, "opacity map preserves alpha");
            Check(Pixels(Path.Combine(result.TextureDirectory, "texture_400000FF.png"))[3] == 128, "original texture retains alpha");
            var originalMtl = File.ReadAllBytes(result.MaterialPath);
            var again = ObjPackage.Export(parts, textures, path);
            Check(again.MaterialPath != result.MaterialPath && File.ReadAllBytes(result.MaterialPath).SequenceEqual(originalMtl), "re-export preserves earlier sidecars");
            ValidatePackage(path);
            var beforeFailure = Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Order().ToArray();
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                try { ObjPackage.Export(parts, textures, path); throw new Exception("Expected locked OBJ failure"); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { checks++; }
            }
            Check(Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Order().SequenceEqual(beforeFailure), "failed export removes only its temporary files");
            ValidatePackage(path);
            // JPEG goes through WIC, while DXT and raw surfaces use the core decoder.
            using var jpegBytes = new MemoryStream();
            var jpeg = new JpegBitmapEncoder(); jpeg.Frames.Add(BitmapFrame.Create(textures.Textures[0x400000FF].Image)); jpeg.Save(jpegBytes);
            var jpegSurface = new Surface(TextureChecks.SurfaceBytes(0, 0, 500, jpegBytes.ToArray()), 0x41000001);
            Check(TexturePreview.Create(new TextureAsset(0x400000FE, jpegSurface, "synthetic.dat")).Image.PixelWidth == 1, "JPEG texture decoding");

            foreach (var archivePath in args)
            {
                using var archive = new DatArchive(archivePath);
                var model = ModelLoader.Load(archive, 0x04000041);
                var loaded = ModelTextures.Load(archive, model, 0x04000041, true);
                Check(loaded.Warnings.Count == 0 && loaded.Textures.Count == 2, "04000041 resolves both textures");
                var output = Path.Combine(folder, "04000041.obj");
                var exported = ObjPackage.Export(model, loaded, output);
                ValidatePackage(output);
                Check(File.ReadLines(output).Count(l => l.StartsWith("f ")) == 1716, "04000041 triangle count");
                Check(loaded.Textures[0x400000A3].Image.PixelWidth == 1024, "highres texture selected");
                var lower = ModelTextures.Load(archive, model, 0x04000041, false);
                Check(lower.Textures[0x400000A3].Image.PixelWidth < 1024, "portal-only texture fallback");
                Check(!File.ReadAllText(exported.MaterialPath).Contains("map_d"), "gloss alpha does not become opacity");
                Console.WriteLine($"Verified setup 04000041: 1,716 triangles, {exported.MaterialCount} textured material, {exported.ImageCount} PNGs; highres and portal-only fallback.");
            }
            Console.WriteLine($"PASS: {checks} Windows image/export checks.");
        }
        finally
        {
            // This unique directory contains only files created by this test run.
            Directory.Delete(folder, true);
        }
    }

    private static byte[] Pixels(string path)
    {
        using var stream = File.OpenRead(path);
        var frame = new PngBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        var bitmap = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        return pixels;
    }

    private static void ValidatePackage(string path)
    {
        var directory = Path.GetDirectoryName(path)!;
        var lines = File.ReadAllLines(path);
        var library = lines.Single(l => l.StartsWith("mtllib "))[7..];
        Check(!Path.IsPathRooted(library) && File.Exists(Path.Combine(directory, library)), "OBJ library reference resolves");
        var mtl = File.ReadAllLines(Path.Combine(directory, library));
        var names = mtl.Where(l => l.StartsWith("newmtl ")).Select(l => l[7..]).ToHashSet();
        Check(lines.Where(l => l.StartsWith("usemtl ")).All(l => names.Contains(l[7..])), "all used materials are defined");
        foreach (var line in mtl.Where(l => l.StartsWith("map_")))
        {
            var image = line[(line.IndexOf(' ') + 1)..];
            Check(!Path.IsPathRooted(image) && Pixels(Path.Combine(directory, image)).Length > 0, "relative material PNG resolves and decodes");
        }
        var counts = new[] { "v ", "vt ", "vn " }.Select(prefix => lines.Count(l => l.StartsWith(prefix))).ToArray();
        foreach (var face in lines.Where(l => l.StartsWith("f ")))
            foreach (var corner in face[2..].Split(' '))
                foreach (var (value, index) in corner.Split('/').Select((v, i) => (v, i)))
                    if (int.Parse(value) < 1 || int.Parse(value) > counts[index]) throw new Exception("OBJ index out of range");
        checks++;
    }
}
