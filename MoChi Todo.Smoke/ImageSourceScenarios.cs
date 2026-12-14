using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MoChiTodo;

internal static class ImageSourceScenarios
{
    private static void Expect(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }

    internal static void CheckGrouping(ResourceDictionary theme)
    {
        var state = new AppSettings { DisabledSources = ["AnimeHistory", PixivImageSource.Key] };
        var added = new List<string>();
        var owner = new StackPanel();
        var saves = 0;
        ImageSourceChoices.AddOptions(state, source => added.Add(source.DisplayName), sources =>
        {
            Expect(sources.Select(source => source.Name).SequenceEqual(
                new[] { "Anime History", "Animation Screencaps", "Anime Screens 4K" }), "Exactly the three screenshot providers");
            added.Add("动画剧照");
            owner.Children.Add(ImageSourceChoices.ScreenshotGroup(owner, sources, () => state,
                change => { saves++; change(state); }, (Style)theme["MoChiSourceCheck"]));
        });
        Expect(added.SequenceEqual(new[] { "Prxiv", "动漫横幅", "动画剧照" }), "Built-in groups in display order");
        var panel = (StackPanel)owner.Children[0];
        var header = (DockPanel)panel.Children[0];
        var all = (CheckBox)header.Children[0];
        var disclosure = (ToggleButton)header.Children[1];
        var children = (StackPanel)panel.Children[1];
        var boxes = children.Children.OfType<CheckBox>().ToArray();
        all.ApplyTemplate();
        disclosure.ApplyTemplate();
        Expect(all.Content is null && disclosure.Template.FindName("Label", disclosure) is ContentPresenter label &&
            Equals(label.Content, "动画剧照"), "The screenshot group name is part of the disclosure button");
        Expect(all.IsChecked is null && all.Template.FindName("Tick", all) is FrameworkElement { Visibility: Visibility.Visible }
            && children.Visibility == Visibility.Collapsed && boxes.Select(box => box.IsChecked).SequenceEqual(new bool?[] { false, true, true })
            && saves == 0, "Mixed state and collapsed detail preserve existing selections");
        var disclosureAction = (IToggleProvider)new ToggleButtonAutomationPeer(disclosure);
        disclosureAction.Toggle();
        Expect(children.Visibility == Visibility.Visible && saves == 0, "Opening the group never changes preferences");
        all.IsChecked = false;
        Expect(all.IsChecked == true && boxes.All(box => box.IsChecked == true) && saves == 1, "Mixed group enables all sources in one change");
        all.IsChecked = false;
        Expect(all.IsChecked == false && boxes.All(box => box.IsChecked == false) && saves == 2, "A checked group disables all sources in one change");
        boxes[1].IsChecked = true;
        Expect(all.IsChecked is null && !state.DisabledSources.Contains("AnimationScreencaps") &&
            state.DisabledSources.Contains("AnimeHistory") && state.DisabledSources.Contains("AnimeScreens4K") &&
            state.DisabledSources.Contains(PixivImageSource.Key) && !state.DisabledSources.Contains("AniList") && saves == 3,
            "Individual changes refresh mixed state and preserve other providers");
        disclosureAction.Toggle();
        Expect(children.Visibility == Visibility.Collapsed && saves == 3, "Closing the group preserves preferences");
        Console.WriteLine("Image source grouping: default collapsed, existing state, group toggle, and individual toggle passed");
    }

    internal static void CheckHistoryCleanup(string scratch)
    {
        string root = Path.Combine(scratch, "scheduled-history-cleanup");
        var store = new AppSettingsStore(root);
        var start = new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);
        Expect(store.State.ImageCleanupDays == 7 && !store.State.IsImageCleanupDue(start), "First run is not immediately due");
        store.Change(s => s.ScheduleImageCleanup(s.ImageCleanupDays, start));
        var saved = new AppSettingsStore(root).State;
        Expect(!saved.IsImageCleanupDue(start.AddDays(6)) && saved.IsImageCleanupDue(start.AddDays(7)),
            "Weekly schedule persists and becomes due after seven days");
        store.Change(s => s.ScheduleImageCleanup(12, start.AddDays(1)));
        saved = new AppSettingsStore(root).State;
        Expect(saved.ImageCleanupDays == 12 && saved.NextImageCleanupAt == start.AddDays(13), "Custom interval reschedules from the setting change");
        store.Change(s => s.ScheduleImageCleanup(0, start));
        saved = new AppSettingsStore(root).State;
        Expect(saved.NextImageCleanupAt is null && !saved.IsImageCleanupDue(start.AddYears(1)), "Turning it off cancels the schedule");

        var history = new MediaHistoryStore(root);
        HistoryImage Online(int id)
        {
            history.RecordAnime(new AnimeCache { MediaId = id, Title = $"Image {id}", ImageData = [(byte)id, 10] });
            return history.FindAnime(id, $"Image {id}")!;
        }
        var current = Online(1);
        var remembered = Online(2);
        var playlist = Online(3);
        var favorite = Online(4);
        var legacyFavorite = Online(5);
        var clean = Online(6);
        var busy = Online(7);
        var local = history.ImportLocalImage("local", [8, 10]);
        var lists = new ImagePlaylistState { CurrentImageId = remembered.Id, FavoriteImageIds = [favorite.Id],
            CustomLists = [new CustomImagePlaylist { ImageIds = [playlist.Id] }] };
        var prefs = new MediaPreferences { FavoriteAnime = [new AnimeFavorite { MediaId = legacyFavorite.MediaId }] };
        HashSet<Guid> Eligible() => PictureUsageSnapshot.Capture(root, history, lists, prefs, current.Id).EligibleIds;
        Expect(Eligible().SetEquals([clean.Id, busy.Id]), "Only uncollected and unreferenced online history is eligible");

        string PathOf(HistoryImage item) => MediaHistoryStore.GetImagePath(MediaHistoryStore.GetImageDirectory(root), item);
        string lockedPath = PathOf(busy);
        using (File.Open(lockedPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Expect(history.CleanOnlineHistory(Eligible()) == (1, 1), "Locked cache is retained while other images are cleaned");
            Expect(File.Exists(lockedPath) && history.Images.Any(item => item.Id == busy.Id), "Failed deletion remains retryable");
        }
        Expect(history.CleanOnlineHistory(Eligible()) == (1, 0), "Retry clears the released file");
        var reloaded = new MediaHistoryStore(root);
        Expect(reloaded.Images.Select(i => i.Id).ToHashSet().SetEquals(
            [current.Id, remembered.Id, playlist.Id, favorite.Id, legacyFavorite.Id, local.Id]) &&
            reloaded.Images.All(i => File.Exists(PathOf(i))) && !File.Exists(lockedPath),
            "Protected images remain in the index and on disk");
        Expect(reloaded.HasShownOnlineAnime(clean.MediaId, clean.Title) && reloaded.HasShownOnlineImage([6, 10]),
            "Cleaned images retain their seen identities");
        Console.WriteLine("Automatic image cleanup: schedule, custom interval, protected files, retry and deduplication passed");
    }

    internal static void CheckArtistPlaylists(ResourceDictionary theme)
    {
        string root = Path.Combine(Path.GetTempPath(), $"MoChi-artists-{Guid.NewGuid():N}");
        string imageRoot = Path.Combine(root, "history-images");
        string legacy = Path.Combine(imageRoot, WbossCoverSource.Folder);
        Directory.CreateDirectory(legacy);
        try
        {
            var cover = WbossCoverSource.Covers[0];
            var bitmap = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgr24, null,
                new byte[] { 20, 40, 60, 30, 60, 90, 60, 90, 120, 70, 100, 130 }, 6);
            var encoder = new JpegBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var jpeg = new MemoryStream();
            encoder.Save(jpeg);
            byte[] bytes = jpeg.ToArray();
            File.WriteAllBytes(Path.Combine(legacy, cover.FileName), bytes);
            var lists = new ImagePlaylistStore(root);
            lists.Select(WbossCoverSource.Key);
            lists.SetCurrent(cover.ImageId);
            var history = new MediaHistoryStore(root);
            Expect(!Directory.Exists(legacy) && history.ArtistImages(WbossCoverSource.Key).Single().Id == cover.ImageId &&
                new ImagePlaylistStore(root).State.CurrentImageId == cover.ImageId &&
                history.ReadImage(cover.PlaylistItem()).SequenceEqual(bytes), "Artist migration moves covers without changing identity");

            var artist = lists.AddArtist("测试画师", history);
            var unavailable = Path.Combine(root, "unavailable-playlist");
            Directory.CreateDirectory(Path.Combine(unavailable, "image-playlists.json"));
            var unavailableLists = new ImagePlaylistStore(unavailable);
            try { unavailableLists.AddArtist("无法保存", new MediaHistoryStore(unavailable)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            Expect(unavailableLists.Artists.Count() == ArtistImagePlaylist.Builtins.Length &&
                !Directory.EnumerateDirectories(Path.Combine(unavailable, "history-images", ArtistImagePlaylist.GroupName)).Any(),
                "Failed folder registration clears the empty directory and never exposes a folder in the list");
            var publicPage = "https://www.deviantart.com/wlop/art/North-529723856";
            var imported = history.ImportArtistImage(artist.Key, "上传图片", bytes);
            var seeded = history.ImportArtistImage(ArtistImagePlaylist.Wlop, "North", bytes, publicPage);
            Expect(history.ImportArtistImage(ArtistImagePlaylist.Wlop, "North", bytes, publicPage).Id == seeded.Id &&
                new MediaHistoryStore(root).ReadImage(imported).SequenceEqual(bytes),
                "Local artist uploads and public work attribution persist without duplicate seed entries");
            lists.Select(artist.Key);
            Expect(new ImagePlaylistStore(root).Items(history, new()).Single().Id == imported.Id,
                "New artist playlist remains playable after reload");

            var settings = new AppSettingsStore(root);
            var groups = ImageSourceChoices.ArtistOptions(lists, settings.State);
            var owner = new StackPanel();
            var panel = ImageSourceChoices.ArtistGroup(owner, groups, () => settings.State, settings.Change,
                (Style)theme["MoChiSourceCheck"]);
            owner.Children.Add(panel);
            var header = (DockPanel)panel.Children[0];
            var children = (StackPanel)panel.Children[1];
            var disclosure = (ToggleButton)header.Children[1];
            disclosure.ApplyTemplate();
            Expect(((CheckBox)header.Children[0]).Content is null &&
                disclosure.Template.FindName("Label", disclosure) is ContentPresenter label && Equals(label.Content, "高质量画师") &&
                children.Children.OfType<CheckBox>().Select(box => box.Content.ToString())
                    .SequenceEqual(new[] { "万老板", "WLOP", "测试画师" }), "Source group shares the saved artist names");
            ((IToggleProvider)new ToggleButtonAutomationPeer(disclosure)).Toggle();
            Expect(children.Visibility == Visibility.Visible && new AppSettingsStore(root).State.EnabledArtistSources.Count == 0,
                "Opening the artist group preserves its enabled sources");
            ((CheckBox)children.Children[2]).IsChecked = true;
            Expect(children.Visibility == Visibility.Visible &&
                new AppSettingsStore(root).State.EnabledArtistSources.SequenceEqual(new[] { artist.Key }),
                "Artist checkbox settings persist independently");
            var dialog = new ImagePlaylistDialog(lists, history, () => new());
            var sidebar = (ListBox)typeof(ImagePlaylistDialog)
                .GetField("playlistList", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(dialog)!;
            var actions = (WrapPanel)typeof(ImagePlaylistDialog)
                .GetField("actions", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(dialog)!;
            Expect(sidebar.Items.Cast<object>().Select(item => item.ToString())
                .Where(label => label is "高质量画师" or "万老板" or "WLOP" or "测试画师")
                .SequenceEqual(new[] { "高质量画师", "万老板", "WLOP", "测试画师" }) &&
                actions.Children.OfType<Button>().Any(button => Equals(button.Content, "导入图片")),
                "Playlist sidebar and artist image import action are visible");
            var expand = typeof(ImagePlaylistDialog).GetMethod("SetArtistsExpanded",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            expand.Invoke(dialog, [false]);
            Expect(sidebar.SelectedItem?.ToString() == "高质量画师" &&
                !sidebar.Items.Cast<object>().Any(item => item.ToString() == "WLOP") &&
                actions.Children.OfType<Button>().Any(button => Equals(button.Content, "＋ 新增画师")),
                "Artist folders collapse while the group keeps its add action");
            dialog.Close();
            history.RecordArtistOnline(seeded, MediaHistoryStore.ImageHash(bytes));
            lists.Select(ImagePlaylistStore.Online);
            Expect(lists.Items(history, new()).Single().Id == seeded.Id &&
                OnlineImageGroup.Build(history.Images, [], lists.Artists).Single(group => group.Key == ArtistImagePlaylist.Wlop)
                    .Images.Single().SourcePage == publicPage, "Online artist history keeps its original work and source");
            var paths = DataTransfer.IncludedPaths(root).ToArray();
            Expect(paths.Contains($"history-images/高质量画师/万老板/{cover.FileName}") &&
                paths.Contains($"history-images/高质量画师/WLOP/{seeded.Id:N}.jpg") &&
                paths.Contains($"history-images/高质量画师/{artist.Key}/{imported.Id:N}.jpg"),
                "Artist category files are included in data exports");
            string archive = Path.Combine(root, "artist-test.zip");
            string restored = Path.Combine(root, "restored");
            File.WriteAllText(Path.Combine(root, "tasks.json"), "[]");
            DataTransfer.Export(root, archive);
            DataTransfer.Import(restored, archive);
            var restoredHistory = new MediaHistoryStore(restored);
            Expect(restoredHistory.ArtistImages(artist.Key).Single().Id == imported.Id &&
                restoredHistory.ArtistImages(ArtistImagePlaylist.Wlop).Single().SourcePage == publicPage &&
                restoredHistory.ArtistImages(WbossCoverSource.Key).Single().Id == cover.ImageId,
                "Artist files and metadata survive data export and import");
            Expect(!lists.DeleteArtist(ArtistImagePlaylist.Wlop, history), "Built-in artist folders cannot be deleted");
            var empty = lists.AddArtist("空文件夹", history);
            string emptyPath = Path.Combine(root, "history-images", ArtistImagePlaylist.GroupName, empty.Key);
            Expect(lists.DeleteArtist(empty.Key, history) && !Directory.Exists(emptyPath), "Deleting an empty custom folder removes the directory");
            lists.Select(artist.Key);
            lists.SetCurrent(imported.Id);
            Expect(lists.DeleteArtist(artist.Key, history), "A nonempty custom folder can be removed from the list");
            var reopenedLists = new ImagePlaylistStore(root);
            var reopenedHistory = new MediaHistoryStore(root);
            Expect(!reopenedLists.IsArtist(artist.Key) && reopenedLists.State.ActiveKey == ImagePlaylistStore.Online &&
                reopenedLists.State.CurrentImageId is null && reopenedHistory.Images.Any(item => item.Id == imported.Id) &&
                reopenedHistory.ReadImage(imported).SequenceEqual(bytes),
                "Deleting the current folder restores online playback and keeps the picture readable after reload");
            Console.WriteLine("Artist folders: legacy migration, import, attribution, source selection, playback, export and deletion passed");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    internal static void CheckFeedbackPersistence()
    {
        string root = Path.Combine(Path.GetTempPath(), "Mochi-feedback-smoke-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(root, "media-preferences.json");
        var oldContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            var payload = new byte[1_500_000];
            Random.Shared.NextBytes(payload);
            var current = new MediaPreferences
            {
                FavoriteAnime = Enumerable.Range(1, 35).Select(i => new AnimeFavorite
                    { MediaId = i, Title = "Fixture " + i, ImageData = payload }).ToList()
            };
            void WriteCurrent() => File.Move(MediaPreferencesFile.Stage(path, current), path, overwrite: true);
            T Finish<T>(Task<T> task)
            {
                var frame = new DispatcherFrame();
                var dispatcher = Dispatcher.CurrentDispatcher;
                _ = task.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)),
                    TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
                return task.GetAwaiter().GetResult();
            }

            WriteCurrent();
            var save = MediaPreferencesFile.SaveAsync(path, () => current,
                prefs => prefs.BlockedAnime.Add(new BlockedAnime { MediaId = 900, Title = "Fixture block" }), () => true);
            Expect(!save.IsCompleted, "Writing the large preference file yields to the UI");
            var newer = MediaPreferencesFile.Copy(current);
            newer.FavoriteQuotes.Add(new QuoteFavorite { Text = "concurrent edit" });
            current = newer;
            WriteCurrent();
            current = Finish(save)!;
            var persisted = PictureCatalog.Read(path);
            Expect(new FileInfo(path).Length < 25000 && PictureCatalog.ManifestAssets(root).Count()==1, "Compact manifest, one asset per unique byte stream");
            Expect(persisted.BlockedAnime.Single().MediaId == 900 && persisted.FavoriteQuotes.Single().Text == "concurrent edit" &&
                persisted.FavoriteAnime.Count == 35 && persisted.FavoriteAnime[0].ImageData.SequenceEqual(payload),
                "Disk save rebases onto intervening edits and retains original image bytes");
            bool publish = true;
            var cancelled = MediaPreferencesFile.SaveAsync(path, () => current,
                prefs => prefs.FavoriteAnime.Clear(), () => publish);
            publish = false;
            Expect(Finish(cancelled) is null && !Directory.EnumerateFiles(root, "*.tmp-*").Any() &&
                JsonSerializer.Deserialize<MediaPreferences>(File.ReadAllBytes(path))!.FavoriteAnime.Count == 35,
                "A cancelled draft leaves disk preferences intact and leaves no temporary file");
            using var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            bool denied = false;
            try
            {
                _ = Finish(MediaPreferencesFile.SaveAsync(path, () => current,
                    prefs => prefs.FavoriteAnime.Clear(), () => true));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { denied = true; }
            Expect(denied && !Directory.EnumerateFiles(root, "*.tmp-*").Any() &&
                JsonSerializer.Deserialize<MediaPreferences>(locked)!.FavoriteAnime.Count == 35,
                "A failed replacement leaves the saved favorites readable and removes its draft");
            Console.WriteLine("Image feedback persistence: large write yields, concurrent edit rebase, and cancellation/failure cleanup passed");
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(oldContext);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private sealed class Gallery : HttpMessageHandler
    {
        internal int Images;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var route = request.RequestUri!.AbsolutePath;
            var reply = new HttpResponseMessage(HttpStatusCode.OK);
            if (route == "/redirect")
            {
                reply.StatusCode = HttpStatusCode.Found; reply.Headers.Location = new Uri("/photo",UriKind.Relative);
            }
            else if (route == "/photo" || route == "/image.png")
            {
                Images++;
                var pixels = Enumerable.Repeat((byte)(Images*33),320*150*3).ToArray();
                var image = BitmapSource.Create(320,150,96,96,PixelFormats.Bgr24,null,pixels,320*3);
                var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(image));
                using var output = new MemoryStream(); png.Save(output);
                reply.Content = new ByteArrayContent(output.ToArray());
                reply.Content.Headers.ContentType = new("image/png");
            }
            else if (route == "/text")
                reply.Content = new StringContent("https://fixture.test/photo",Encoding.UTF8,"text/plain");
            else if (route == "/page")
                reply.Content = new StringContent("<html><img alt='动画剧照' data-src='image.png'></html>",Encoding.UTF8,"text/html");
            else if (route == "/json")
                reply.Content = new StringContent("""{"data":[{"title":"作品甲","asset":{"large":"image.png"}}]}""",Encoding.UTF8,"application/json");
            else if (route == "/common")
                reply.Content = new StringContent("""[{"title":"作品乙","image_url":"image.png"}]""",Encoding.UTF8,"application/json");
            else if (route == "/invalid")
                reply.Content = new StringContent("<html><img src='file:///invalid'></html>",Encoding.UTF8,"text/html");
            else if (route == "/oversize")
            {
                reply.Content = new ByteArrayContent([1]);
                reply.Content.Headers.ContentLength=15_000_000;
            }
            else throw new Exception("Unexpected request " + route);
            return Task.FromResult(reply);
        }
    }

    internal static async Task Run(string scratch)
    {
        using var handler = new Gallery(); using var client = new HttpClient(handler);
        var id = Guid.NewGuid();
        CustomImageSource Source(string route, string field = "") => CustomImageFeed.Make(id,"测试图源","https://fixture.test/"+route,field,true,[]);
        async Task<AnimeCache?> Read(CustomImageSource source)
        {
            await foreach (var item in CustomImageFeed.ReadImages(source,default,client)) return item;
            return null;
        }
        var first = await Read(Source("redirect")) ?? throw new Exception("Redirect failed");
        var second = await Read(Source("redirect")) ?? throw new Exception("Random image failed");
        Expect(first.Title != second.Title && first.CustomCaption == "测试图源","Random response deduplicated by endpoint");
        Expect(await Read(Source("text")) != null, "Plain URL response");
        Expect((await Read(Source("json","data.asset.large")))?.CustomCaption == "作品甲","Nested JSON path and per-image title");
        Expect((await Read(Source("common")))?.CustomCaption == "作品乙","Automatic JSON field");
        Expect((await Read(Source("page")))?.CustomCaption == "动画剧照","Static HTML lazy image and title");
        Expect(await Read(Source("invalid")) == null,"Non-web image link");
        bool rejected=false;
        try { await Read(Source("oversize")); } catch (InvalidDataException) { rejected=true; }
        Expect(rejected,"Response limit");
        var root = Path.Combine(scratch,"image-sources"); Directory.CreateDirectory(root);
        var history = new MediaHistoryStore(root); history.RecordAnime(first); history.RecordAnime(second);
        Expect(history.Images.Count == 2 && history.Images.All(i=>i.DisplayTitle=="测试图源") && history.HasShownOnlineImage(second.ImageData),
            "History deduplication and captions");
        var store = new AppSettingsStore(root);
        var original=Source("common");store.Change(s=>s.CustomImageSources.Add(original));
        rejected=false;
        try { CustomImageFeed.Make(Guid.NewGuid(),"重复",original.Address,"",true,store.State.CustomImageSources); } catch (ArgumentException) { rejected=true; }
        Expect(rejected,"Duplicate subscription");
        store.Change(s=>s.CustomImageSources[0]=CustomImageFeed.Make(id,"改名",original.Address,"",false,s.CustomImageSources));
        Expect(new AppSettingsStore(root).State.CustomImageSources.Single() is {Name:"改名",Enabled:false},"Edit and disable persist");
        store.Change(s=>s.CustomImageSources.RemoveAll(v=>v.Id==id));
        Expect(new AppSettingsStore(root).State.CustomImageSources.Count==0 && new MediaHistoryStore(root).Images.Count==2,"Removing source preserves history");
        Console.WriteLine("Custom sources: direct, redirect, same-URL rotation, JSON, static HTML, validation, persistence and history passed");
    }
}
