using System.Numerics;

namespace ACViewer.AC2;

/// <summary>The fixed-function material data needed for a static base-color preview.</summary>
public sealed class MaterialStage
{
    public uint TextureId { get; internal set; }
    public uint ColorOperation { get; internal set; }
    public uint AlphaOperation { get; internal set; }
    public uint AlphaArgument1 { get; internal set; }
    public uint AlphaArgument2 { get; internal set; }
    public uint AddressU { get; internal set; }
    public uint AddressV { get; internal set; }
    public uint CoordinateSet { get; internal set; }
    public bool Projected { get; internal set; }
    public bool UsesTextureAlpha => AlphaOperation switch
    {
        0 or 1 => false,
        2 => (AlphaArgument1 & 15) == 2,
        3 => (AlphaArgument2 & 15) == 2,
        _ => (AlphaArgument1 & 15) == 2 || (AlphaArgument2 & 15) == 2
    };
}

public sealed class MaterialLayer
{
    public uint RequiredFlags { get; internal set; }
    public uint ForbiddenFlags { get; internal set; }
    public List<MaterialStage> Stages { get; } = new();
    public Vector4 Diffuse { get; internal set; } = Vector4.One;
    public bool UseDiffuse { get; internal set; }
    public uint SourceBlend { get; internal set; }
    public uint DestinationBlend { get; internal set; }
    public uint AlphaTest { get; internal set; }
    public bool HasEffects { get; internal set; }
}

public sealed class Material
{
    public uint Id { get; }
    public uint TemplateId { get; }
    public IReadOnlyList<MaterialLayer> Layers { get; }
    private sealed record Field(uint Type, uint Layer, uint Index);
    private sealed record Property(uint Name, byte[] Value, Field[] Fields);

    public Material(Func<uint, byte[]> read, uint id)
    {
        Id = id;
        var modifiers = new List<uint>();
        TemplateId = id;
        if (id >> 24 == 0x31)
        {
            var instance = new RecordReader(read(id), id);
            instance.Identity();
            TemplateId = instance.U32();
            instance.U32(); // appearance slot
            var count = instance.Count(4, 4096);
            for (var i = 0; i < count; i++)
            {
                var modifier = instance.U32();
                if (modifier != 0) modifiers.Add(modifier);
            }
            instance.End();
        }
        if (TemplateId >> 24 != 0x2B) throw new NotSupportedException($"{id:X8}: not an AC2 render material.");
        var r = new RecordReader(read(TemplateId), TemplateId);
        r.Identity();
        r.U32(); // embedded MaterialModifier header
        var properties = ReadProperties(r);
        var layers = new List<MaterialLayer>();
        var layerCount = r.Count(8, 64);
        for (var i = 0; i < layerCount; i++) layers.Add(ReadLayer(r));
        r.U32(); // sort mode
        r.End();
        // Instance values write through the matching template's field bindings, in order.
        foreach (var modifier in modifiers)
        {
            if (modifier >> 24 != 0x30) throw new InvalidDataException($"{id:X8}: invalid modifier ID {modifier:X8}.");
            var m = new RecordReader(read(modifier), modifier);
            m.Identity();
            foreach (var property in ReadProperties(m))
            {
                var templateProperty = properties.FirstOrDefault(p => p.Name == property.Name);
                if (templateProperty == null) continue;
                foreach (var field in templateProperty.Fields)
                {
                    if (field.Layer >= layers.Count) throw new InvalidDataException("Material property references a missing layer.");
                    var layer = layers[(int)field.Layer];
                    if (field.Type == 1)
                    {
                        var color = new RecordReader(property.Value, modifier);
                        layer.Diffuse = new Vector4(color.Float(), color.Float(), color.Float(), color.Float());
                    }
                    else if (field.Type is 8 or 10 or 11 or 12)
                    {
                        var word = new RecordReader(property.Value, modifier).U32();
                        if (field.Type == 8) { layer.AlphaTest = word != 0 ? 1u : 0u; continue; }
                        if (field.Index >= layer.Stages.Count) throw new InvalidDataException("Material property references a missing stage.");
                        var stage = layer.Stages[(int)field.Index];
                        if (field.Type == 10) stage.TextureId = word;
                        else if (field.Type == 11) stage.AddressU = word == 0 ? 3u : 1u;
                        else stage.AddressV = word == 0 ? 3u : 1u;
                    }
                    else if (field.Type >= 33) layer.HasEffects = true;
                }
            }
            m.End();
        }
        Layers = layers.AsReadOnly();
    }

    private static Property[] ReadProperties(RecordReader r)
    {
        var properties = new Property[r.Count(16, 4096)];
        for (var i = 0; i < properties.Length; i++)
        {
            var name = r.U32();
            r.U32(); // RMDataType
            var value = r.Take(r.Count(1, 65536)).ToArray();
            var fields = new Field[r.Count(16, 4096)];
            for (var j = 0; j < fields.Length; j++)
            {
                var type = r.U32();
                r.U32();
                fields[j] = new Field(type, r.U32(), r.U32());
            }
            properties[i] = new Property(name, value, fields);
        }
        return properties;
    }

    private static MaterialLayer ReadLayer(RecordReader r)
    {
        var layer = new MaterialLayer { RequiredFlags = r.U32(), ForbiddenFlags = r.U32() };
        var stages = r.Count(56, 4);
        for (var i = 0; i < stages; i++)
        {
            var stage = new MaterialStage { TextureId = r.U32(), ColorOperation = r.U32() };
            r.Take(8); // color arguments
            stage.AlphaOperation = r.U32();
            stage.AlphaArgument1 = r.U32();
            stage.AlphaArgument2 = r.U32();
            stage.AddressU = r.U32();
            stage.AddressV = r.U32();
            r.Take(8); // min/mag filters
            stage.CoordinateSet = r.U32();
            stage.Projected = r.U32() != 0;
            r.U32(); // special texture
            layer.Stages.Add(stage);
        }
        var modifiers = r.Count(8, 4096);
        layer.HasEffects = modifiers != 0;
        for (var i = 0; i < modifiers; i++)
        {
            var kind = r.U32();
            r.U32();
            r.Take(kind switch { 4 or 6 => 88, 5 => 44, 7 => 64,
                _ => throw new NotSupportedException($"Unsupported material layer modifier {kind}.") });
        }
        layer.SourceBlend = r.U32();
        layer.DestinationBlend = r.U32();
        r.Take(12); // depth test/write, culling
        layer.AlphaTest = r.U32();
        r.Take(44); // alpha threshold waveform
        for (var i = 0; i < 14; i++)
        {
            var flag = r.U32();
            if (i == 7) layer.UseDiffuse = flag != 0;
        }
        r.Take(16); // ambient color
        layer.Diffuse = new Vector4(r.Float(), r.Float(), r.Float(), r.Float());
        r.Take(16 + 44 + 8 + 8 + 4); // specular, waveform, options, reserved, vertex format
        var vertexProgram = r.Count(1, 1_048_576);
        r.Take(vertexProgram);
        var pixelProgram = r.Count(1, 1_048_576);
        r.Take(pixelProgram);
        layer.HasEffects |= vertexProgram > 0 || pixelProgram > 0;
        return layer;
    }

    // Choose the first textured pass eligible for high detail on fixed-function hardware.
    public (MaterialLayer Layer, MaterialStage Stage)? BaseStage()
    {
        const uint enabled = 0x00140000; // high detail, fixed-function class 1
        foreach (var layer in Layers.Where(l => (l.RequiredFlags & enabled) == l.RequiredFlags && (l.ForbiddenFlags & enabled) == 0))
        {
            var stage = layer.Stages.FirstOrDefault(s => s.TextureId != 0 && s.ColorOperation > 1);
            if (stage != null) return (layer, stage);
        }
        return null;
    }
}
