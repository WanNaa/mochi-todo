using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MoChiTodo;

// Codex identifies a local pet by the package directory. Older manifests may omit id.
internal sealed record PetPackage(string Id, string Name, string? Sheet)
{
    internal static readonly PetPackage Mochi = new("", "糯米团子", null);

    internal static readonly PetPackage Natsuki = BuiltInPortrait("mochi-natsuki-minamiya", "Natsuki Minamiya", "NatsukiMinamiya");
    internal static readonly PetPackage Victorique = BuiltInPortrait("mochi-victorique-de-blois", "Victorique de Blois", "VictoriqueDeBlois");

    private static PetPackage BuiltInPortrait(string id, string name, string resource) => new(id, name, null)
    {
        Portrait = new Lazy<BitmapSource>(() =>
        {
            using var stream = typeof(PetPackage).Assembly.GetManifestResourceStream($"MoChiTodo.Pets.{resource}.png")
                ?? throw new FileNotFoundException("找不到内置桌宠立绘");
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = stream;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelHeight = 704;
            image.EndInit();
            image.Freeze();
            return image;
        })
    };

    // Portraits have no animation timer, gesture tracks or automatic movement.
    private Lazy<BitmapSource>? Portrait { get; init; }
    internal bool HasArtwork => Sheet != null || Portrait != null;
    internal bool IsPortrait => Portrait != null;
    internal PetArtwork LoadArtwork()
    {
        if (Portrait != null) return new PetArtwork(Portrait.Value, null);
        var frames = new PetFrames(Sheet ?? throw new InvalidOperationException("没有图片素材"));
        return new PetArtwork(frames[PetMotion.Idle, 0], frames);
    }

    internal static PetPackage[] Discover(string? folder = null)
    {
        var home = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (string.IsNullOrWhiteSpace(home))
            home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        folder ??= Path.Combine(home, "pets");
        var pets = new List<PetPackage> { Mochi, Natsuki, Victorique };
        if (!Directory.Exists(folder)) return pets.ToArray();
        try
        {
            foreach (var dir in Directory.GetDirectories(folder).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var manifest = new FileInfo(Path.Combine(dir, "pet.json"));
                    if (!manifest.Exists || manifest.Length > 65536) continue;
                    using var doc = JsonDocument.Parse(File.ReadAllText(manifest.FullName));
                    var json = doc.RootElement;
                    string id = Path.GetFileName(dir);
                    // Keep the original empty selection ID and the customizable native renderer
                    // for 糯米团子 when its Codex copy is installed alongside the other pets.
                    if (id.Equals("mochi-dango", StringComparison.OrdinalIgnoreCase) ||
                        pets.Any(p => id.Equals(p.Id, StringComparison.OrdinalIgnoreCase))) continue;
                    string name = json.TryGetProperty("displayName", out var label) ? label.GetString()?.Trim() ?? "" : "";
                    string? file = json.TryGetProperty("spritesheetPath", out var sheet) ? sheet.GetString() : "spritesheet.webp";
                    if (string.IsNullOrEmpty(file) || file != Path.GetFileName(file) || file.Contains(':') ||
                        Path.GetExtension(file).ToLowerInvariant() is not (".webp" or ".png")) continue;
                    var path = Path.Combine(dir, file);
                    if (File.Exists(path)) pets.Add(new(id, name.Length == 0 ? id : name, path));
                }
                catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
                { Debug.WriteLine(e); }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Debug.WriteLine(e); }
        return pets.ToArray();
    }

    internal static PetPackage Selected(PetPackage[] choices, StudioOptions state)
    {
        if (state.PetId == null && !state.Pet)
            return choices.FirstOrDefault(x => x.Name.Equals("Inori", StringComparison.OrdinalIgnoreCase)) ?? Mochi;
        return choices.FirstOrDefault(x => x.Id == state.PetId) ?? Mochi;
    }
}

internal sealed record PetArtwork(BitmapSource Image, PetFrames? Frames)
{
    internal PetPlayer? Attach(Image target)
    {
        if (Frames != null) return new PetPlayer(Frames, target);
        RenderOptions.SetBitmapScalingMode(target, BitmapScalingMode.HighQuality);
        target.Source = Image;
        return null;
    }
}

internal enum PetMotion { Idle, Right, Left, Wave, Jump, Failed, Waiting, Working, Review }

internal sealed class PetFrames
{
    // Durations in milliseconds, including the longer hold on the last frame of each strip.
    internal static readonly int[][] Timing = [
        [280,110,110,140,140,320],
        [120,120,120,120,120,120,120,220],
        [120,120,120,120,120,120,120,220],
        [140,140,140,280],
        [140,140,140,140,280],
        [140,140,140,140,140,140,140,240],
        [150,150,150,150,150,260],
        [120,120,120,120,120,220],
        [150,150,150,150,150,280]
    ];
    private const int Width = 192, Height = 208;
    private readonly BitmapSource[][] images = new BitmapSource[Timing.Length][];
    internal BitmapSource this[PetMotion row, int col] => images[(int)row][col];

    internal PetFrames(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length > 32 * 1024 * 1024) throw new InvalidDataException("桌宠素材过大");
        var source = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
        if (source.PixelWidth != Width * 8 || source.PixelHeight != Height * 9)
            throw new InvalidDataException("桌宠动作表应为 1536 × 1872 像素");
        var atlas = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
        var data = new byte[Width * Height * 4];
        for (int row = 0; row < images.Length; row++)
        {
            images[row] = new BitmapSource[Timing[row].Length];
            for (int col = 0; col < images[row].Length; col++)
            {
                atlas.CopyPixels(new Int32Rect(col * Width, row * Height, Width, Height), data, Width * 4, 0);
                var frame = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Pbgra32, null, data, Width * 4);
                frame.Freeze();
                images[row][col] = frame;
            }
        }
    }
}

// Only the visible pet owns a timer. The waiting/working loop resumes after a one-shot gesture.
internal sealed class PetPlayer : IDisposable
{
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background);
    private readonly PetFrames frames;
    private readonly Image target;
    private PetMotion loop;
    private int column;
    private bool oneShot;
    internal PetMotion Motion { get; private set; }

    internal PetPlayer(PetFrames frames, Image target)
    {
        this.frames = frames;
        this.target = target;
        RenderOptions.SetBitmapScalingMode(target, BitmapScalingMode.HighQuality);
        timer.Tick += Next;
        Play(PetMotion.Idle, false);
    }
    internal void SetLoop(PetMotion value)
    {
        loop = value;
        if (!oneShot && Motion != value) Play(value, false);
    }
    internal void Gesture(PetMotion value)
    {
        if (oneShot && Motion == value && value is PetMotion.Right or PetMotion.Left) return;
        Play(value, true);
    }
    private void Play(PetMotion value, bool once)
    {
        timer.Stop();
        Motion = value;
        oneShot = once;
        column = 0;
        Render();
        timer.Start();
    }
    private void Next(object? sender, EventArgs e)
    {
        if (++column >= PetFrames.Timing[(int)Motion].Length)
        {
            column = 0;
            if (oneShot) { Motion = loop; oneShot = false; }
        }
        Render();
    }
    private void Render()
    {
        target.Source = frames[Motion, column];
        timer.Interval = TimeSpan.FromMilliseconds(PetFrames.Timing[(int)Motion][column]);
    }
    internal void Pause(bool value)
    {
        if (value) timer.Stop();
        else if (!timer.IsEnabled) timer.Start();
    }
    public void Dispose()
    {
        timer.Stop();
        timer.Tick -= Next;
        target.Source = null;
    }
}
