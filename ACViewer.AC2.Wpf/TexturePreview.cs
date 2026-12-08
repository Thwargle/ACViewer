using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ACViewer.AC2.Wpf;

public sealed record TexturePreview(TextureAsset Asset, BitmapSource Image)
{
    public string Label => $"{Asset.Id:X8} · {Image.PixelWidth} × {Image.PixelHeight} · {Asset.Surface.FormatName}";
    public string Description => $"Texture {Asset.Id:X8} → Surface {Asset.Surface.Id:X8}\n{Image.PixelWidth} × {Image.PixelHeight} · {Asset.Surface.FormatName}\nSource: {Asset.SourcePath}";
    public override string ToString() => Label;

    public static TexturePreview Create(TextureAsset asset)
    {
        BitmapSource image;
        if (asset.Surface.IsJpeg)
        {
            using var stream = new MemoryStream(asset.Surface.Payload, false);
            var decoder = new JpegBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
            var frame = decoder.Frames[0];
            if ((long)frame.PixelWidth * frame.PixelHeight > Surface.MaxPixels)
                throw new InvalidDataException("JPEG exceeds the texture pixel limit.");
            var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            var stride = checked(converted.PixelWidth * 4);
            var pixels = new byte[checked(stride * converted.PixelHeight)];
            converted.CopyPixels(pixels, stride, 0);
            image = BitmapSource.Create(converted.PixelWidth, converted.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        }
        else image = BitmapSource.Create(asset.Surface.Width, asset.Surface.Height, 96, 96,
            PixelFormats.Bgra32, null, asset.Surface.DecodeBgra(), asset.Surface.Width * 4);
        image.Freeze();
        return new TexturePreview(asset, image);
    }

    public BitmapSource ForMaterial(MaterialLayer layer, MaterialStage stage)
    {
        var stride = Image.PixelWidth * 4;
        var pixels = new byte[stride * Image.PixelHeight];
        Image.CopyPixels(pixels, stride, 0);
        // AC2 often stores gloss masks in alpha. Only use alpha when the material requests it.
        var textureAlpha = stage.UsesTextureAlpha || layer.AlphaTest != 0;
        var tint = layer.UseDiffuse ? layer.Diffuse : System.Numerics.Vector4.One;
        for (var p = 0; p < pixels.Length; p += 4)
        {
            pixels[p] = (byte)Math.Clamp(pixels[p] * tint.Z, 0, 255);
            pixels[p + 1] = (byte)Math.Clamp(pixels[p + 1] * tint.Y, 0, 255);
            pixels[p + 2] = (byte)Math.Clamp(pixels[p + 2] * tint.X, 0, 255);
            pixels[p + 3] = (byte)Math.Clamp((textureAlpha ? pixels[p + 3] : 255) * tint.W, 0, 255);
        }
        var image = BitmapSource.Create(Image.PixelWidth, Image.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        image.Freeze();
        return image;
    }

    public void SavePng(string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Image));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
