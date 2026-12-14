using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MoChiTodo;

internal static class AttachmentPictures
{
    // Keep native pixels for ordinary originals, including ultrawide images.
    internal static BitmapSource ReadViewer(Stream input) => Read(input,0);
    internal static BitmapSource Read(Stream input, int edge)
    {
        var frame = BitmapDecoder.Create(input, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        int width = frame.PixelWidth, height = frame.PixelHeight;
        if (width is < 1 or > 40000 || height is < 1 or > 40000) throw new InvalidDataException("图片尺寸无效");
        if(edge==0)
        {
            var mem=GC.GetGCMemoryInfo();
            long budget=mem.HighMemoryLoadThresholdBytes>0 && mem.MemoryLoadBytes>mem.HighMemoryLoadThresholdBytes*.85 ? 12000000L : 32000000L;
            edge=(int)Math.Min(16384,Math.Max(width,height)*Math.Min(1,Math.Sqrt(budget/((double)width*height))));
        }
        int orientation = 1;
        if (frame.Metadata is BitmapMetadata meta)
        {
            try { orientation = Convert.ToInt32(meta.GetQuery("/app1/ifd/{ushort=274}") ?? 1); }
            catch (NotSupportedException) { }
        }
        input.Position = 0;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.StreamSource = input;
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        if (width >= height) bitmap.DecodePixelWidth = Math.Min(width, edge);
        else bitmap.DecodePixelHeight = Math.Min(height, edge);
        bitmap.EndInit();
        var transform = new TransformGroup();
        if (orientation is 2 or 4 or 5 or 7) transform.Children.Add(new ScaleTransform(-1, 1));
        int angle = orientation switch { 3 or 4 => 180, 5 or 8 => 270, 6 or 7 => 90, _ => 0 };
        if (angle != 0) transform.Children.Add(new RotateTransform(angle));
        BitmapSource output = transform.Children.Count == 0 ? bitmap : new TransformedBitmap(bitmap, transform);
        output.Freeze();
        return output;
    }
    internal static TaskAttachment Compress(string path, int budget)
    {
        using var input = File.OpenRead(path);
        foreach (int edge in new[] { 1600, 1100, 800, 480, 256 })
        {
            input.Position = 0;
            var image = Read(input, edge);
            var encoder = new JpegBitmapEncoder { QualityLevel = 79 };
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var bytes = new MemoryStream();
            encoder.Save(bytes);
            if (bytes.Length <= budget) return new TaskAttachment(Path.GetFileNameWithoutExtension(path) + ".jpg", bytes.ToArray());
        }
        throw new IOException("剩余空间太小，请先移除其他附件。");
    }
}
