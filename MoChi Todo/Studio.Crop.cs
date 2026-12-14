using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.FaceAnalysis;
using System.Runtime.InteropServices.WindowsRuntime;

namespace MoChiTodo;

public partial class MainWindow
{
    private bool composing;
    private Point? startDrag;
    private Rect startBox;
    private BitmapSource? analyzing;
    private Point? autoSubject;
    private void SetupCrop()
    {
        AnimeImage.SizeChanged += (_, _) => ApplyCrop();
        AnimeImage.MouseMove += (_, e) =>
        {
            if (startDrag is not { } p || !AnimeImage.IsMouseCaptured || AnimeImage.Fill is not ImageBrush b) return;
            var v = e.GetPosition(AnimeImage) - p;
            b.Viewbox = new Rect(Math.Clamp(startBox.X - v.X * startBox.Width / Math.Max(1, AnimeImage.ActualWidth), 0, 1 - startBox.Width),
                Math.Clamp(startBox.Y - v.Y * startBox.Height / Math.Max(1, AnimeImage.ActualHeight), 0, 1 - startBox.Height), startBox.Width, startBox.Height);
        };
        AnimeImage.MouseLeftButtonUp += (_, e) =>
        {
            if (startDrag == null || AnimeImage.Fill is not ImageBrush brush) return;
            startDrag = null; AnimeImage.ReleaseMouseCapture(); e.Handled = true;
            var b = brush.Viewbox;
            ChangeFrame(f => { f.AnchorX = b.X + b.Width / 2; f.AnchorY = b.Y + b.Height / 2; });
        };
        AnimeImage.LostMouseCapture += (_, _) => startDrag = null;
    }
    private void ToggleComposition()
    {
        composing = !composing;
        if (composing) SetBannerMode(0);
        AnimeImage.Cursor = composing ? Cursors.SizeAll : null;
    }
    private void ResetComposition()
    {
        ChangeFrame(f => { f.AnchorX = f.AnchorY = null; f.Horizontal = f.Vertical = 1; });
    }
    private bool PressComposition(MouseButtonEventArgs e)
    {
        if (!composing || e.OriginalSource != AnimeImage || AnimeImage.Fill is not ImageBrush b) return false;
        e.Handled = true;
        if (e.ClickCount == 2) { ResetComposition(); return true; }
        startDrag = e.GetPosition(AnimeImage); startBox = b.Viewbox; AnimeImage.CaptureMouse();
        return true;
    }
    internal static Rect SubjectBox(double ratio, double viewRatio, Point center)
    {
        double w = Math.Min(1, viewRatio / ratio), h = Math.Min(1, ratio / viewRatio);
        return new Rect(Math.Clamp(center.X - w / 2, 0, 1 - w), Math.Clamp(center.Y - h / 2, 0, 1 - h), w, h);
    }
    private void PositionSubject(ImageBrush brush, ImageCrop frame)
    {
        brush.Viewbox = new Rect(0, 0, 1, 1);
        if (brush.Stretch != Stretch.UniformToFill || brush.ImageSource is not BitmapSource source ||
            AnimeImage.ActualWidth <= 0 || AnimeImage.ActualHeight <= 0) return;
        bool manual = frame.AnchorX != null || frame.AnchorY != null;
        bool smart = Studio.SmartCrop && frame.Horizontal == 1 && frame.Vertical == 1;
        if (!manual && !smart && !composing) return;
        if (!manual && smart && source != analyzing && source.IsFrozen) FindSubject(source);
        var point = smart && analyzing == source && autoSubject is { } pt ? pt : new Point(Position(frame.Horizontal) / 2d, Position(frame.Vertical) / 2d);
        brush.Viewbox = SubjectBox(source.Width / source.Height, AnimeImage.ActualWidth / AnimeImage.ActualHeight,
            new Point(frame.AnchorX ?? point.X, frame.AnchorY ?? point.Y));
    }
    private async void FindSubject(BitmapSource source)
    {
        analyzing = source; autoSubject = null;
        try
        {
            var point = await Task.Run(async () =>
            {
                double scale = Math.Min(1, 400d / Math.Max(source.PixelWidth, source.PixelHeight));
                var small = new TransformedBitmap(source, new ScaleTransform(scale, scale));
                var gray = new FormatConvertedBitmap(small, PixelFormats.Gray8, null, 0);
                int w = gray.PixelWidth, h = gray.PixelHeight;
                byte[] pixels = new byte[w * h]; gray.CopyPixels(pixels, w, 0);
                try
                {
                    if (FaceDetector.IsSupported && FaceDetector.IsBitmapPixelFormatSupported(BitmapPixelFormat.Gray8))
                    {
                        using var data = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Gray8, w, h, BitmapAlphaMode.Ignore);
                        var detector = await FaceDetector.CreateAsync();
                        var face = (await detector.DetectFacesAsync(data)).OrderByDescending(x => x.FaceBox.Width).FirstOrDefault();
                        if (face != null) { var r = face.FaceBox; return new Point((r.X + r.Width * .5) / w, (r.Y + r.Height * .46) / h); }
                    }
                }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                double sx = 0, sy = 0, mass = 0;
                for (int y = 1; y < h - 1; y++) for (int x = 1; x < w - 1; x++)
                    {
                        int k = y * w + x;
                        double contrast = Math.Abs(pixels[k - 1] - pixels[k + 1]) + Math.Abs(pixels[k - w] - pixels[k + w]);
                        double m = contrast * Math.Sin(Math.PI * x / w) * Math.Sin(Math.PI * y / h) * (1.6 - (double)y / h);
                        sx += x * m; sy += y * m; mass += m;
                    }
                return mass > 0 ? new Point(sx / mass / w, sy / mass / h) : new Point(.5, .5);
            });
            if (analyzing == source && !exitRequested) { autoSubject = point; ApplyCrop(); }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }
}
