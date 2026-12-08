using ACViewer.AC2;

internal static class TextureChecks
{
    private const uint SurfaceId = 0x41000001;
    private const uint TextureId = 0x40000001;
    private const uint TemplateId = 0x2B000001;
    private const uint InstanceId = 0x31000001;
    private const uint ModifierId = 0x30000001;

    public static int Run()
    {
        var checks = 0;
        void Check(bool condition, string name)
        {
            if (!condition) throw new Exception(name);
            checks++;
        }
        void Reject(Action action, string name)
        {
            try { action(); }
            catch (Exception e) when (e is InvalidDataException or NotSupportedException or EndOfStreamException)
            { checks++; return; }
            throw new Exception($"Expected texture rejection: {name}");
        }
        var redGreen = new byte[] { 0x00, 0xF8, 0xE0, 0x07, 0xE4, 0xE4, 0xE4, 0xE4 };
        var dxt1 = new Surface(SurfaceBytes(4, 4, 0x31545844, redGreen), SurfaceId).DecodeBgra();
        Check(dxt1[..4].SequenceEqual(new byte[] { 0, 0, 255, 255 }), "DXT1 red endpoint");
        Check(dxt1[4..8].SequenceEqual(new byte[] { 0, 255, 0, 255 }), "DXT1 green endpoint");
        Check(dxt1[8..12].SequenceEqual(new byte[] { 0, 85, 170, 255 }), "DXT1 interpolated color");
        Check(dxt1[12..16].SequenceEqual(new byte[] { 0, 170, 85, 255 }), "DXT1 second interpolated color");
        var transparent = new byte[] { 0, 0, 255, 255, 255, 255, 255, 255 };
        Check(new Surface(SurfaceBytes(1, 1, 0x31545844, transparent), SurfaceId).DecodeBgra().SequenceEqual(new byte[4]), "DXT1 transparency and partial block");
        var dxt3Block = Enumerable.Repeat((byte)0x88, 8).Concat(redGreen).ToArray();
        Check(new Surface(SurfaceBytes(4, 4, 0x33545844, dxt3Block), SurfaceId).DecodeBgra()[3] == 136, "DXT3 explicit alpha");
        var dxt5Block = new byte[] { 255, 0, 0x88, 0, 0, 0, 0, 0 }.Concat(redGreen).ToArray();
        var dxt5 = new Surface(SurfaceBytes(4, 4, 0x35545844, dxt5Block), SurfaceId).DecodeBgra();
        Check(dxt5[3] == 255 && dxt5[7] == 0 && dxt5[11] == 218, "DXT5 interpolated alpha");
        Check(new Surface(SurfaceBytes(1, 1, 20, new byte[] { 1, 2, 3 }), SurfaceId).DecodeBgra().SequenceEqual(new byte[] { 1, 2, 3, 255 }), "BGR pixel order");
        Check(new Surface(SurfaceBytes(1, 1, 28, new byte[] { 99 }), SurfaceId).DecodeBgra().SequenceEqual(new byte[] { 0, 0, 0, 99 }), "A8 expansion");
        Reject(() => new Surface(SurfaceBytes(4, 4, 0x31545844, redGreen[..7]), SurfaceId), "truncated DXT data");
        Reject(() => new Surface(SurfaceBytes(int.MaxValue, 4, 21, Array.Empty<byte>()), SurfaceId), "pixel allocation limit");
        Reject(() => new Surface(SurfaceBytes(1, 1, 123, Array.Empty<byte>()), SurfaceId), "unknown pixel format");

        var records = new Dictionary<uint, byte[]>
        {
            [TemplateId] = TemplateBytes(),
            [InstanceId] = Words(InstanceId, TemplateId, 0, 1, ModifierId),
            [ModifierId] = Packed(w => { w.Write(ModifierId); WriteProperty(w, TextureId, false); })
        };
        var material = new Material(id => records[id], InstanceId);
        var stage = material.BaseStage()!.Value.Stage;
        Check(stage.TextureId == TextureId, "instance texture overrides template binding");
        Check(stage.AddressU == 1 && stage.CoordinateSet == 0, "stage addressing and coordinates");
        Check(!stage.UsesTextureAlpha, "gloss alpha must not imply opacity");
        Reject(() => new Material(_ => records[TemplateId][..^1], TemplateId), "truncated material");

        var folder = Path.Combine(Path.GetTempPath(), "ACViewer-textures-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var portalPath = Path.Combine(folder, "portal.dat");
            var highresPath = Path.Combine(folder, "highres.dat");
            WriteArchive(portalPath, new Dictionary<uint, byte[]>
            {
                [TextureId] = Words(TextureId, 2, 2, SurfaceId, SurfaceId + 1),
                [SurfaceId + 1] = SurfaceBytes(1, 1, 21, new byte[] { 1, 2, 3, 255 }, SurfaceId + 1)
            });
            WriteArchive(highresPath, new Dictionary<uint, byte[]> { [SurfaceId] = SurfaceBytes(4, 4, 0x31545844, redGreen) });
            using var portal = new DatArchive(portalPath);
            using var highres = new DatArchive(highresPath);
            var small = new TextureLoader(portal).Load(TextureId);
            var large = new TextureLoader(portal, highres).Load(TextureId);
            Check(small.Surface.Width == 1 && small.SourcePath == portalPath, "missing highres falls back to portal mip");
            Check(large.Surface.Width == 4 && large.SourcePath == highresPath, "highres mip resolution and provenance");
            Check(new TextureLoader(highres).Load(SurfaceId).Surface.Id == SurfaceId, "direct surface loading");
        }
        finally
        {
            foreach (var path in Directory.GetFiles(folder)) File.Delete(path);
            Directory.Delete(folder);
        }
        return checks;
    }

    public static void CheckArchive(DatArchive archive)
    {
        var materials = 0; var failures = new List<string>();
        foreach (var entry in archive.Entries.Values.Where(e => e.Id >> 24 is 0x2B or 0x31))
        {
            try { _ = new Material(archive.Read, entry.Id); materials++; }
            catch (Exception ex) { failures.Add($"{entry.HexId}: {ex.Message}"); }
        }
        Console.WriteLine($"Resolved {materials:N0} materials/instances; {failures.Count:N0} failures.");
        foreach (var failure in failures.Take(10)) Console.WriteLine(failure);
        if (failures.Count > 0) Environment.ExitCode = 1;
        var highresPath = Path.Combine(Path.GetDirectoryName(archive.FilePath)!, "highres.dat");
        using var highres = File.Exists(highresPath) ? new DatArchive(highresPath) : null;
        var loader = new TextureLoader(archive, highres);
        // Exercise representative real textures plus the requested model's material chain.
        var ids = archive.Entries.Keys.Where(id => id >> 24 == 0x40).Order().Where((_, i) => i % 25 == 0).ToHashSet();
        if (archive.Entries.ContainsKey(0x04000041))
        {
            foreach (var id in ModelLoader.Load(archive, 0x04000041).SelectMany(p => p.Mesh.Materials))
            {
                var material = new Material(archive.Read, id);
                foreach (var textureId in material.Layers.SelectMany(l => l.Stages).Select(s => s.TextureId).Where(t => t != 0)) ids.Add(textureId);
            }
        }
        var textures = 0;
        foreach (var id in ids)
        {
            var texture = loader.Load(id);
            if (texture.Surface.IsJpeg) continue; // JPEG is exercised by the WPF viewer.
            var pixels = texture.Surface.DecodeBgra();
            if (pixels.Length != texture.Surface.Width * texture.Surface.Height * 4) throw new Exception("Incorrect decoded image length");
            textures++;
        }
        Console.WriteLine($"Decoded {textures:N0} sampled texture chains, including setup 04000041's textures.");
    }

    private static byte[] Packed(Action<BinaryWriter> action)
    {
        using var ms = new MemoryStream(); using var w = new BinaryWriter(ms);
        action(w); return ms.ToArray();
    }
    internal static byte[] Words(params uint[] words) => Packed(w => { foreach (var value in words) w.Write(value); });
    internal static byte[] SurfaceBytes(int width, int height, uint format, byte[] pixels, uint id = SurfaceId) => Packed(w =>
    { w.Write(id); w.Write(0); w.Write(width); w.Write(height); w.Write(format); w.Write(pixels.Length); w.Write(pixels); });
    private static void WriteProperty(BinaryWriter w, uint textureId, bool fields)
    {
        w.Write(1); w.Write(7); w.Write(0); w.Write(4); w.Write(textureId); w.Write(fields ? 1 : 0);
        if (fields) { w.Write(10); w.Write(0); w.Write(0); w.Write(0); }
    }
    internal static byte[] TemplateBytes(bool transparent = false) => Packed(w =>
    {
        w.Write(TemplateId); w.Write(0); WriteProperty(w, 0x400000FF, true);
        w.Write(1); w.Write(0x00140000); w.Write(0); w.Write(1);
        foreach (var word in new uint[] { 0x400000FF, 2, 2, 0, transparent ? 2u : 3u, 2, 0, 1, 1, 2, 2, 0, 0, 0 }) w.Write(word);
        w.Write(0);
        foreach (var word in new uint[] { 5, 6, 4, 1, 2, 0 }) w.Write(word);
        w.Write(new byte[44]);
        for (var i = 0; i < 14; i++) w.Write(i == 7 ? 1 : 0);
        w.Write(new byte[16]);
        for (var i = 0; i < 4; i++) w.Write(1f);
        w.Write(new byte[16 + 44 + 8 + 8 + 4]);
        w.Write(0); w.Write(0); w.Write(0);
    });

    private static void WriteArchive(string path, Dictionary<uint, byte[]> records)
    {
        var ordered = records.OrderBy(p => p.Key).ToArray();
        var blocks = 3 + ordered.Sum(p => (p.Value.Length + 1019) / 1020);
        var bytes = new byte[blocks * 1024];
        void Put(int offset, uint value) => BitConverter.GetBytes(value).CopyTo(bytes, offset);
        void Chain(int start, byte[] data)
        {
            for (var p = 0; p < data.Length; p += 1020)
            {
                var take = Math.Min(1020, data.Length - p);
                Put(start, p + take < data.Length ? (uint)(start + 1024) : 0);
                Array.Copy(data, p, bytes, start + 4, take); start += 1024;
            }
        }
        Put(300, 0x5442); Put(304, 1024); Put(308, (uint)bytes.Length); Put(312, 1); Put(332, 1024);
        var node = new byte[1228];
        using var writer = new BinaryWriter(new MemoryStream(node));
        writer.BaseStream.Position = 248; writer.Write(ordered.Length);
        var offset = 3072;
        foreach (var entry in ordered)
        {
            writer.Write(entry.Key); writer.Write(offset); writer.Write(entry.Value.Length); writer.Write(0);
            Chain(offset, entry.Value); offset += (entry.Value.Length + 1019) / 1020 * 1024;
        }
        Chain(1024, node); File.WriteAllBytes(path, bytes);
    }
}
