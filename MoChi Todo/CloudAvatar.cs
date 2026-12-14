using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MoChiTodo;

internal sealed record PickedAvatar(string Preview, byte[] Png);

internal static class CloudAvatar
{
    public const int MaxJpegBytes = 1200;
    public const int MaxEncodedLength = 1600;

    public static PickedAvatar FromFile(string path)
    {
        using var input = File.OpenRead(path);
        if (input.Length is 0 or > 20_000_000) throw new InvalidDataException("请选择 20 MB 以内的图片");
        var frame = BitmapDecoder.Create(input, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        if (frame.PixelWidth is <= 0 or > 20_000 || frame.PixelHeight is <= 0 or > 20_000)
            throw new InvalidDataException("图片尺寸过大或无效");
        var image = new BitmapImage();
        input.Position = 0;
        image.BeginInit();
        image.StreamSource = input;
        image.CacheOption = BitmapCacheOption.OnLoad;
        int longest = Math.Max(frame.PixelWidth, frame.PixelHeight);
        int shortest = Math.Min(frame.PixelWidth, frame.PixelHeight);
        int decodeSide = (int)Math.Min(4096L, (long)longest * Math.Min(512, shortest) / shortest);
        if (frame.PixelWidth >= frame.PixelHeight) image.DecodePixelWidth = decodeSide;
        else image.DecodePixelHeight = decodeSide;
        image.EndInit();

        int side = Math.Min(image.PixelWidth, image.PixelHeight);
        var crop = new CroppedBitmap(image, new Int32Rect((image.PixelWidth - side) / 2,
            (image.PixelHeight - side) / 2, side, side));
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(crop));
        using var full = new MemoryStream();
        png.Save(full);
        foreach (var (pixels, quality) in new[] { (64, 72), (56, 60), (48, 48), (40, 40), (32, 30) })
        {
            var bitmap = new TransformedBitmap(crop, new ScaleTransform((double)pixels / side, (double)pixels / side));
            var encoder = new JpegBitmapEncoder { QualityLevel = quality };
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = new MemoryStream();
            encoder.Save(output);
            if (output.Length <= MaxJpegBytes) return new(Convert.ToBase64String(output.ToArray()), full.ToArray());
        }
        throw new InvalidDataException("暂时无法压缩这张头像，请换一张图片");
    }

    internal static BitmapSource ReadPng(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var frame = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        frame.Freeze();
        return frame;
    }

    public static BitmapSource? Decode(string? value)
    {
        if (value is not { Length: > 0 and <= MaxEncodedLength }) return null;
        try
        {
            byte[] bytes = Convert.FromBase64String(value);
            if (bytes.Length < 4 || bytes[0] != 0xFF || bytes[1] != 0xD8) return null;
            using var input = new MemoryStream(bytes);
            var decoder = new JpegBitmapDecoder(input, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            var frame = decoder.Frames[0];
            if (frame.PixelWidth is <= 0 or > 64 || frame.PixelHeight is <= 0 or > 64) return null;
            var image = new BitmapImage();
            input.Position = 0;
            image.BeginInit();
            image.StreamSource = input;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is FormatException or IOException or NotSupportedException or ArgumentException)
        { return null; }
    }
}
