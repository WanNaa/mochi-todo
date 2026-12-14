using System;
using System.IO;
using System.Linq;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace MoChiTodo;

internal static class GifPlayback
{
    internal static bool IsGif(byte[] bytes) => bytes.AsSpan().StartsWith("GIF89a"u8);

    internal static ObjectAnimationUsingKeyFrames? Create(byte[] bytes)
    {
        if (!IsGif(bytes)) return null;
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var frames = new GifBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames;
            if (frames.Count < 2 || frames.Sum(frame => (long)frame.PixelWidth * frame.PixelHeight) > 24_000_000)
                return null;

            var animation = new ObjectAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
            var time = TimeSpan.Zero;
            foreach (var frame in frames)
            {
                // The Pixiv conversion emits full frames. Leave partially composited GIFs as thumbnails.
                if (frame.PixelWidth != frames[0].PixelWidth || frame.PixelHeight != frames[0].PixelHeight) return null;
                int delay = (frame.Metadata as BitmapMetadata)?.GetQuery("/grctlext/Delay") is ushort units && units > 0
                    ? units * 10 : 100;
                frame.Freeze();
                animation.KeyFrames.Add(new DiscreteObjectKeyFrame(frame, KeyTime.FromTimeSpan(time)));
                time += TimeSpan.FromMilliseconds(delay);
            }
            animation.Duration = time;
            animation.Freeze();
            return animation;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }
}
