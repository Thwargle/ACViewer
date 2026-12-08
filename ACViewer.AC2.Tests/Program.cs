using System.Numerics;
using ACViewer.AC2;

var checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
    checks++;
}
void Reject(Action action, string name)
{
    try { action(); }
    catch (Exception e) when (e is InvalidDataException or EndOfStreamException or NotSupportedException)
    { checks++; return; }
    throw new Exception($"Expected rejection: {name}");
}
byte[] MeshBytes(uint id = 0x06000001)
{
    using var ms = new MemoryStream();
    using var w = new BinaryWriter(ms);
    w.Write(id); w.Write(0u); w.Write(0u); w.Write(0x112u); w.Write(3u);
    foreach (var p in new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY })
    {
        w.Write(p.X); w.Write(p.Y); w.Write(p.Z);
        w.Write(0f); w.Write(0f); w.Write(1f); w.Write(p.X); w.Write(p.Y);
    }
    for (var i = 0; i < 10; i++) w.Write(0f);
    w.Write(2u);
    for (var lod = 0; lod < 2; lod++)
    {
        w.Write(0u); w.Write(lod == 0 ? 4u : 1u); w.Write(1u);
        w.Write(0u); w.Write(3u);
        w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)2); w.Write((ushort)0);
    }
    return ms.ToArray();
}
var meshBytes = MeshBytes();
var mesh = new Mesh(meshBytes, 0x06000001);
Check(mesh.Vertices.Length == 3 && mesh.Vertices[1].Position == Vector3.UnitX, "vertex decoding");
Check(mesh.HighestDetail == 0 && mesh.Fragments.Count == 2, "LOD separation");
var fallbackBytes = meshBytes.Take(160).Concat(new byte[12]).Concat(meshBytes.Skip(188)).ToArray();
// Empty first degrade followed by a low-detail-only degrade: fall back to the first actual fragment.
var fallbackMesh = new Mesh(fallbackBytes, 0x06000001);
Check(fallbackMesh.HighestDetail == 1 && fallbackMesh.Fragments.Count == 1, "LOD fallback skips empty degrades");
Reject(() => new Mesh(meshBytes, 0x06000002), "embedded ID");
Reject(() => new Mesh(meshBytes[..30], 0x06000001), "truncated vertices");
var bad = (byte[])meshBytes.Clone();
BitConverter.GetBytes(uint.MaxValue).CopyTo(bad, 16);
Reject(() => new Mesh(bad, 0x06000001), "vertex allocation bound");
bad = (byte[])meshBytes.Clone();
BitConverter.GetBytes(float.NaN).CopyTo(bad, 20);
Reject(() => new Mesh(bad, 0x06000001), "NaN position");
bad = (byte[])meshBytes.Clone();
BitConverter.GetBytes((ushort)500).CopyTo(bad, bad.Length - 4);
Reject(() => new Mesh(bad, 0x06000001), "invalid triangle index");

byte[] SetupBytes()
{
    using var ms = new MemoryStream();
    using var w = new BinaryWriter(ms);
    w.Write(0x04000001u); w.Write(0u); w.Write(0u);
    w.Write(2u); // bones
    w.Write(uint.MaxValue); w.Write(0u); w.Write(0u); w.Write(0u);
    w.Write(1u); w.Write(0u); w.Write(2u); // placement
    for (var i = 0; i < 2; i++)
    {
        w.Write(0f); w.Write(0f); w.Write(1f);
        w.Write(1f); w.Write(1f); w.Write(1f);
        w.Write(1f); w.Write(0f); w.Write(0f); w.Write(0f);
    }
    for (var i = 0; i < 4; i++) w.Write(0u); // empty locations and collision shapes
    w.Write(new byte[128 + 24]);
    return ms.ToArray();
}
var setupBytes = SetupBytes();
var setup = new Setup(setupBytes, 0x04000001);
Check(Vector3.Transform(Vector3.Zero, setup.RestPose[1]) == new Vector3(0, 0, 2), "parent-relative placement");
bad = (byte[])setupBytes.Clone();
BitConverter.GetBytes(1u).CopyTo(bad, 24);
Reject(() => new Setup(bad, 0x04000001), "cyclic bone parent");
Reject(() => new Setup(setupBytes[..^1], 0x04000001), "truncated setup");
Reject(() => new Setup(setupBytes.Concat(new byte[4]).ToArray(), 0x04000001), "unknown setup layout");

// A multi-sector node and record exercise block links independently of a retail archive.
var folder = Path.Combine(Path.GetTempPath(), "ACViewer-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder);
try
{
    var path = Path.Combine(folder, "renamed.dat");
    var data = new byte[4096];
    void Put(int p, uint v) => BitConverter.GetBytes(v).CopyTo(data, p);
    Put(300, 0x5442); Put(304, 1024); Put(308, 4096); Put(312, 1); Put(332, 1024);
    var node = new byte[1228];
    BitConverter.GetBytes(1u).CopyTo(node, 248);
    BitConverter.GetBytes(0x06000001u).CopyTo(node, 252);
    BitConverter.GetBytes(3072u).CopyTo(node, 256);
    BitConverter.GetBytes((uint)meshBytes.Length).CopyTo(node, 260);
    Put(1024, 2048);
    node[..1020].CopyTo(data, 1028); node[1020..].CopyTo(data, 2052);
    meshBytes.CopyTo(data, 3076);
    File.WriteAllBytes(path, data);
    Check(DatArchive.HasAc2Header(path), "header detection independent of filename");
    using (var archive = new DatArchive(path))
    {
        Check(archive.Entries.Count == 1 && archive.Read(0x06000001).SequenceEqual(meshBytes), "B-tree and sector chain");
        var parts = ModelLoader.Load(archive, 0x06000001);
        var obj = Path.Combine(folder, "triangle.obj");
        ModelLoader.ExportObj(parts, obj);
        Check(File.ReadAllLines(obj).Count(l => l.StartsWith("f ")) == 1, "OBJ exports only highest LOD");
    }
    Put(312, 2);
    File.WriteAllBytes(path, data);
    using (var cells = new DatArchive(path))
    {
        Check(!cells.Entries[0x06000001].IsModel, "cell IDs must not be classified as portal meshes");
        Reject(() => ModelLoader.Load(cells, 0x06000001), "cell dataset cannot be decoded as a mesh");
    }
    Put(312, 1); Put(1024, 1024);
    File.WriteAllBytes(path, data);
    Reject(() => { using var ignored = new DatArchive(path); }, "cyclic sector chain");
    Put(1024, 2048); Put(2048, 3072);
    File.WriteAllBytes(path, data);
    Reject(() => { using var ignored = new DatArchive(path); }, "overlong sector chain");
    Put(2048, 0); Put(1028 + 248, 62);
    File.WriteAllBytes(path, data);
    Reject(() => { using var ignored = new DatArchive(path); }, "invalid B-tree count");
}
finally
{
    foreach (var path in Directory.GetFiles(folder)) File.Delete(path);
    Directory.Delete(folder);
}
checks += TextureChecks.Run();
checks += ObjChecks.Run();
Console.WriteLine($"PASS: {checks} synthetic checks.");

// Optional read-only sweep. No copyrighted fixtures are stored in the repository.
foreach (var path in args)
{
    using var archive = new DatArchive(path);
    Console.WriteLine($"{path}: {archive.Entries.Count:N0} records, dataset {archive.DataSet}, subset {archive.Subset}, engine {archive.EngineVersion}, game {archive.GameVersion}");
    var success = 0;
    var failures = new List<string>();
    var formats = new SortedSet<uint>();
    foreach (var entry in archive.Entries.Values.Where(e => e.IsModel))
    {
        try
        {
            if (entry.Id >> 24 == 6) formats.Add(new Mesh(archive.Read(entry.Id), entry.Id).VertexFormat);
            else
            {
                _ = new Setup(archive.Read(entry.Id), entry.Id);
                // Also resolve mesh dependencies and placements, as the viewer does.
                _ = ModelLoader.Load(archive, entry.Id);
            }
            success++;
        }
        catch (Exception ex) { failures.Add($"{entry.HexId}: {ex.Message}"); }
    }
    Console.WriteLine($"Decoded {success:N0} meshes/setups; {failures.Count:N0} failures. Vertex formats: {string.Join(", ", formats.Select(v => v.ToString("X8")))}");
    foreach (var failure in failures.Take(15)) Console.WriteLine(failure);
    if (failures.Count > 0) Environment.ExitCode = 1;
    if (archive.DataSet == 1 && archive.Subset == 0) TextureChecks.CheckArchive(archive);
}
