using System.Numerics;

namespace ACViewer.AC2;

public sealed class Setup
{
    public uint[] Meshes { get; }
    public Matrix4x4[] RestPose { get; }

    public Setup(byte[] bytes, uint id)
    {
        var r = new RecordReader(bytes, id);
        r.Identity();
        r.U32();
        Meshes = new uint[r.Count(4, 4096)];
        for (var i = 0; i < Meshes.Length; i++) Meshes[i] = r.U32();
        var parents = new uint[r.Count(8, 4096)];
        for (var i = 0; i < parents.Length; i++)
        {
            parents[i] = r.U32();
            r.U32(); // bone name
            if (parents[i] != uint.MaxValue && parents[i] >= i)
                throw new InvalidDataException($"{id:X8}: invalid bone parent.");
        }
        var placementCount = r.Count(8, 4096);
        var local = Enumerable.Repeat(Transform.Identity, parents.Length).ToArray();
        for (var p = 0; p < placementCount; p++)
        {
            r.U32(); // placement key; the first placement is the bind pose
            var count = r.Count(40, 4096);
            if (count != parents.Length) throw new NotSupportedException($"{id:X8}: placement bone count does not match setup.");
            for (var b = 0; b < count; b++)
            {
                var offset = r.Vector();
                var scale = r.Vector();
                var w = r.Float();
                var q = new Quaternion(r.Float(), r.Float(), r.Float(), w);
                q = q.LengthSquared() > 0 ? Quaternion.Normalize(q) : Quaternion.Identity;
                if (p == 0) local[b] = new Transform(offset, scale, q);
            }
        }
        // Validate the rest of the known Setup layout even though preview only uses the pose.
        for (var i = 0; i < 2; i++) r.Take(r.Count(48, 4096) * 48);
        r.Take(r.Count(20, 4096) * 20);
        r.Take(r.Count(16, 4096) * 16);
        r.Take(128);
        for (var i = 0; i < 6; i++) r.Float();
        r.End();
        RestPose = new Matrix4x4[parents.Length];
        for (var i = 0; i < local.Length; i++)
        {
            if (parents[i] != uint.MaxValue) local[i] = local[(int)parents[i]].Compose(local[i]);
            var t = local[i];
            RestPose[i] = Matrix4x4.CreateScale(t.Scale) * Matrix4x4.CreateFromQuaternion(t.Rotation) * Matrix4x4.CreateTranslation(t.Offset);
        }
    }

    private sealed record Transform(Vector3 Offset, Vector3 Scale, Quaternion Rotation)
    {
        public static Transform Identity => new(Vector3.Zero, Vector3.One, Quaternion.Identity);
        public Transform Compose(Transform child) => new(
            Offset + Vector3.Transform(child.Offset * Scale, Rotation),
            Scale * child.Scale, Quaternion.Normalize(Rotation * child.Rotation));
    }
}
