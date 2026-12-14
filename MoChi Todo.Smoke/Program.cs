using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MoChiTodo;

static void Check(bool good, string name)
{
    if (!good) throw new Exception(name);
}

Exception? themeFailure = null;
var themeThread = new Thread(() =>
{
    try
    {
        _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var theme = new ResourceDictionary { Source = new Uri(
            "/MoChi Todo;component/UiTheme.xaml", UriKind.Relative) };
        Application.Current.Resources.MergedDictionaries.Add(theme);
        if(Environment.GetEnvironmentVariable("MOCHI_STUDIO_SMOKE")=="1"){StudioWindowScenarios.Run();return;}
        StudioScenarios.Check();
        SettingsScenarios.CheckViews();
        ImageSourceScenarios.CheckGrouping(theme);
        ImageSourceScenarios.CheckArtistPlaylists(theme);
        ImageSourceScenarios.CheckFeedbackPersistence();
        SettingsScenarios.CheckEditFooter();
        SettingsScenarios.CheckLibraryTabLayout();
        SettingsScenarios.CheckLibraryPaging();
        SettingsScenarios.CheckLibraryThumbnails();
        SettingsScenarios.CheckViewerImageSets();
        SettingsScenarios.CheckDatePickerAgenda();
        var input = new TextBox { Style = (Style)theme[typeof(TextBox)] };
        input.ApplyTemplate();
        Check(input.Template.FindName("PART_ContentHost", input) is ScrollViewer,
            "rounded text input keeps content host");
        var combo = new ComboBox { Style = (Style)theme[typeof(ComboBox)] };
        combo.Items.Add(new ComboBoxItem { Content = "one" });
        combo.SelectedIndex = 0;
        combo.ApplyTemplate();
        Check(combo.Template.FindName("PART_Popup", combo) is Popup &&
            combo.SelectedIndex == 0, "rounded combo keeps popup and selection");
        var check = new CheckBox { Style = (Style)theme[typeof(CheckBox)], IsChecked = true };
        check.ApplyTemplate();
        Check(check.Template.FindName("Mark", check) is Border,
            "rounded checkbox keeps toggle mark");
    }
    catch (Exception ex) { themeFailure = ex; }
});
themeThread.SetApartmentState(ApartmentState.STA);
themeThread.Start();
themeThread.Join();
if (themeFailure is not null) throw new Exception("UI theme smoke failed", themeFailure);
if(Environment.GetEnvironmentVariable("MOCHI_STUDIO_SMOKE")=="1")return;

var viewerBounds = new Rect(0, 0, 900, 500);
Check(PlaylistImageViewer.ClickPageDirection(viewerBounds, new Point(20, 250), new Point(20, 250)) == -1 &&
    PlaylistImageViewer.ClickPageDirection(viewerBounds, new Point(400, 250), new Point(400, 250)) == -1 &&
    PlaylistImageViewer.ClickPageDirection(viewerBounds, new Point(500, 250), new Point(500, 250)) == 1 &&
    PlaylistImageViewer.ClickPageDirection(viewerBounds, new Point(880, 310), new Point(880, 310)) == 1,
    "Clicks turn pages throughout both viewport halves, including over the image");
Check(PlaylistImageViewer.ClickPageDirection(viewerBounds, new Point(100, 250), new Point(200, 250)) == 0 &&
    PlaylistImageViewer.ClickPageDirection(viewerBounds, new Point(800, 250), new Point(800, 200)) == 0 &&
    PlaylistImageViewer.ClickPageDirection(viewerBounds, new Point(449, 250), new Point(450, 250)) == 0 &&
    PlaylistImageViewer.ClickPageDirection(viewerBounds, new Point(899, 250), new Point(901, 250)) == 0,
    "Dragging, crossing the center line, and releasing outside the viewport never turn pages");
Check(PlaylistImageViewer.IsFavoriteClick(viewerBounds, new Point(400, 55), new Point(400, 55)) &&
    PlaylistImageViewer.IsFavoriteClick(viewerBounds, new Point(10, 124), new Point(10, 124)) &&
    PlaylistImageViewer.IsFavoriteClick(viewerBounds, new Point(890, 80), new Point(890, 80)) &&
    !PlaylistImageViewer.IsFavoriteClick(viewerBounds, new Point(450, 125), new Point(450, 125)) &&
    !PlaylistImageViewer.IsFavoriteClick(viewerBounds, new Point(50, 80), new Point(150, 80)) &&
    !PlaylistImageViewer.IsFavoriteClick(viewerBounds, new Point(5, -1), new Point(5, -1)),
    "The favorite gesture uses the whole top quarter and rejects drags and clicks outside it");

var scheduleMorning = new DateTime(2026, 11, 30, 11, 0, 0);
var schedule = JsonSerializer.Deserialize<AppSettings>("{}")!;
Check(schedule.CloudSyncMinute == 720 && !schedule.IsCloudSyncDue(scheduleMorning), "Legacy settings default to noon without an immediate exchange");
schedule.SetCloudSyncTime(schedule.CloudSyncMinute, scheduleMorning);
var noon = scheduleMorning.AddHours(1);
Check(schedule.NextCloudSyncAt == noon && !schedule.IsCloudSyncDue(noon.AddSeconds(-1)) && schedule.IsCloudSyncDue(noon),
    "Due time uses the local wall clock down to the configured minute");
schedule = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(schedule))!;
Check(schedule.IsCloudSyncDue(scheduleMorning.AddDays(2)), "An offline missed run is still due after restart");
schedule.CompleteScheduledCloudSync(scheduleMorning.AddDays(2));
Check(schedule.NextCloudSyncAt == noon.AddDays(3) && !schedule.IsCloudSyncDue(noon.AddDays(2)),
    "Catching up schedules the next day rather than replaying each missed run");
schedule.SetCloudSyncTime(9 * 60 + 20, scheduleMorning);
Check(schedule.NextCloudSyncAt == scheduleMorning.Date.AddDays(1).AddMinutes(560), "A new custom time in today's past starts tomorrow");
schedule.SetCloudSyncTime(-1, scheduleMorning);
Check(schedule.NextCloudSyncAt is null && !schedule.IsCloudSyncDue(scheduleMorning.AddYears(1)), "Manual mode never becomes automatically due");
Console.WriteLine("Cloud sync scheduling: default noon, custom clock, restart catch-up, and manual mode passed");

var legacyImage = JsonSerializer.Deserialize<HistoryImage>("{\"Title\":\"Hyouka\"}")!;
Check(legacyImage.DisplayTitle == "Hyouka", "old image title fallback");
legacyImage.ChineseTitle = "冰菓";
Check(legacyImage.DisplayTitle == "冰菓" &&
    !JsonSerializer.Serialize(legacyImage).Contains("DisplayTitle"),
    "Chinese title display without changing source metadata");
Check(new AppSettings().QuoteIntervalMinutes == 30 &&
    new ImagePlaylistState().IntervalMinutes == 30, "30-minute media defaults");
var translucent = new AppSettings { WindowOpacityPercent = 55 };
translucent.Normalize();
Check(translucent.WindowOpacityPercent == 55, "additional opacity choices remain saved");
var themed = new AppSettings { ThemeKey = "nord" };
themed.Normalize();
Check(themed.ThemeKey == "nord", "selected theme remains saved");
themed.ThemeKey = "unknown";
themed.Normalize();
Check(themed.ThemeKey == "sakura", "unknown theme falls back to Sakura");

var jan31 = new DateOnly(2025, 1, 31);
Check(TaskFeatures.NextOccurrence(jan31, "monthly", 1, jan31) ==
    new DateOnly(2025, 2, 28), "monthly February");
Check(TaskFeatures.NextOccurrence(jan31, "monthly", 1, new DateOnly(2025, 2, 28)) ==
    new DateOnly(2025, 3, 31), "monthly anchor");
Check(TaskFeatures.NextOccurrence(new DateOnly(2026, 11, 6), "weekdays", 1,
    new DateOnly(2026, 11, 6)) == new DateOnly(2026, 11, 9), "weekday weekend");
Check(TaskFeatures.NextOccurrence(new DateOnly(2026, 11, 1), "custom", 3,
    new DateOnly(2026, 11, 9)) == new DateOnly(2026, 11, 10), "custom interval");
Check(TaskFeatures.MatchesDate(null, "undated", new DateOnly(2026, 11, 9)),
    "undated filter");
Check(TaskFeatures.MatchesDate(new DateOnly(2026, 11, 16), "upcoming",
    new DateOnly(2026, 11, 9)), "upcoming boundary");
Check(!TaskFeatures.MatchesDate(new DateOnly(2026, 11, 17), "upcoming",
    new DateOnly(2026, 11, 9)), "upcoming outside");

var old = JsonSerializer.Deserialize<List<TodoTask>>("[{\"Text\":\"old task\",\"Done\":false}]")!;
Check(old[0].Subtasks.Count == 0 && old[0].RepeatKind == "none", "legacy task defaults");
var task = new TodoTask
{
    Text = "new", RepeatKind = "weekly", Subtasks = [new TodoSubtask { Text = "child" }]
};
var roundtrip = JsonSerializer.Deserialize<TodoTask>(JsonSerializer.Serialize(task))!;
Check(roundtrip.RepeatKind == "weekly" && roundtrip.Subtasks.Count == 1,
    "new task roundtrip");
roundtrip.PlannedDate = new DateOnly(2026, 11, 9);
roundtrip.Subtasks[0].Done = true;
roundtrip.Note = "keep details";
roundtrip.Reference = "https://example.com";
var nextTask = TaskFeatures.CreateNextTask(roundtrip, new DateOnly(2026, 11, 9),
    DateTimeOffset.Now)!;
Check(nextTask.PlannedDate == new DateOnly(2026, 11, 16) &&
    nextTask.Subtasks.Count == 1 && !nextTask.Subtasks[0].Done &&
    nextTask.Id != roundtrip.Id, "repeat instance with reset checklist");
Check(nextTask.Note == roundtrip.Note && nextTask.Reference == roundtrip.Reference,
    "repeat detail fields");

var day = new DateOnly(2026, 11, 24);
var recognized = TaskOrganization.ParseQuickAdd("明天下午三点交材料", day);
Check(recognized is { Title: "交材料", Date: var planned, Reminder: { Hour: 15 } } && planned == day.AddDays(1),
    "Chinese quick add finds date, time and title");
Check(TaskOrganization.ParseQuickAdd("今天 19:70 错误时间", day) is null, "invalid reminder time rejected");
Check(TaskFeatures.MatchesDate(day.AddDays(-1), "agenda", day) &&
    TaskFeatures.MatchesDate(day, "agenda", day) && !TaskFeatures.MatchesDate(day.AddDays(1), "agenda", day),
    "agenda includes overdue and today");
var stamp = new DateTimeOffset(2026, 11, 24, 15, 0, 0, TimeSpan.FromHours(8));
Check(TaskFeatures.MoveReminder(stamp, day, day.AddDays(7)) == stamp.AddDays(7) &&
    TaskFeatures.MoveReminder(stamp, day, null) is null, "reschedule moves or cancels an attached reminder");
var parentId = Guid.Parse("00000000-0000-4000-8000-000000000010");
Check(TaskFeatures.RepeatedId(parentId) == Guid.Parse("7ebc72c5-4b51-8955-b8ba-b93dda6d5acb"),
    "shared Android and Windows repeat identifier");
var baseline = new TodoTask { Id = parentId, Text = "Draft", Note = "original", PlannedDate = day,
    ReminderAt = stamp, Priority = 3, ListName = "科研", RepeatKind = "daily" };
var localEdit = JsonSerializer.Deserialize<TodoTask>(JsonSerializer.Serialize(baseline))!;
var remoteEdit = JsonSerializer.Deserialize<TodoTask>(JsonSerializer.Serialize(baseline))!;
localEdit.Text = "Windows title";
remoteEdit.Note = "Android note";
Check(TaskOrganization.Merge(baseline, localEdit, remoteEdit) is { Text: "Windows title", Note: "Android note" },
    "non-overlapping synced fields are merged");
remoteEdit.Text = "Android title";
Check(TaskOrganization.Merge(baseline, localEdit, remoteEdit) is null &&
    TaskOrganization.Merge(baseline, localEdit, remoteEdit, true) is { Text: "Windows title", Note: "Android note" },
    "resolving a field conflict keeps the other device's independent edit");
localEdit.TrashedAt = stamp;
Check(JsonSerializer.Deserialize<TodoTask>(JsonSerializer.Serialize(localEdit)) is { TrashedAt: not null, ListName: "科研", Priority: 3 },
    "trashed task retains its metadata across restart");
var plannedRepeat = TaskFeatures.CreateNextTask(baseline, day, stamp);
Check(plannedRepeat is { ListName: "科研", Priority: 3, ReminderAt: { } nextAlarm } && nextAlarm == stamp.AddDays(1),
    "next repeat inherits list, priority and reminder");
var config = CloudConnection.PairingCode("https://sample.supabase.co/", "sb_publishable_sample-only-test-value");
Check(config.StartsWith("mochi-cloud:v1:", StringComparison.Ordinal), "QR is scoped to portable public configuration");

string scratch = Path.Combine(Path.GetTempPath(), "MochiTodo-smoke-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(scratch);
try
{
    const string project = "https://sample.supabase.co", publicKey = "sb_publishable_sample-only-test-value", email = "sample@example.test";
    using (var mock = new AccountStub())
    using (var client = new HttpClient(mock, disposeHandler: false))
    {
        var cloud = new CloudSync(Path.Combine(scratch, "account"), client);
        await cloud.SendRecoveryEmailAsync(project, publicKey, email);
        await cloud.ResetPasswordAsync(project, publicKey, email,
            project + "/auth/v1/verify?type=recovery&token=test-verification-token-1234", "reset-password-for-test");
        Check(mock.RecoveryRequests == 1 && mock.Verifications == 1 && mock.PasswordUpdates == 1 && cloud.Session is null,
            "password recovery verifies a one-time link without becoming signed in");
        await cloud.LoginAsync(project, publicKey, email, "reset-password-for-test");
        await cloud.ChangePasswordAsync("reset-password-for-test", "changed-password-for-test");
        Check(mock.LoginRequests == 2 && mock.PasswordUpdates == 2 && cloud.Session?.Email == email,
            "changing the password verifies the current password and preserves account binding");
        cloud.RememberSuccess(4, hasPending: false);
        var lastTasks = cloud.LastSync!;
        cloud.RememberLibrarySuccess();
        var lastLibrary = new CloudSync(Path.Combine(scratch, "account"), client).LastSync;
        Check(lastLibrary is { RemoteCount: 4 } && lastLibrary.At >= lastTasks.At && cloud.Status == "共享资料库已同步",
            "library-only synchronization records its time and preserves the last known task count");
    }
    string source = Path.Combine(scratch, "source");
    string target = Path.Combine(scratch, "target");
    Directory.CreateDirectory(source);
    Directory.CreateDirectory(target);
    File.WriteAllText(Path.Combine(source, "tasks.json"), JsonSerializer.Serialize(new[]
    {
        new TodoTask { Id = Guid.NewGuid(), Text = "imported", Note = "details",
            Reference = "https://example.com", FocusDate = new DateOnly(2026, 11, 9) }
    }));
    File.WriteAllText(Path.Combine(target, "tasks.json"), "[]");
    var templates = new TaskTemplateStore(source);
    templates.Change(items => items.Add(new TaskTemplate
    { Name = "paper", Title = "submit", Subtasks = ["check", "upload"] }));
    var settings = new AppSettingsStore(source);
    settings.Change(state =>
    {
        state.QuoteAutoUpdate = false;
        state.QuoteIntervalMinutes = 240;
        state.CloseToTray = false;
        state.AlwaysOnTop = true;
        state.RememberWindowBounds = true;
        state.WindowBounds = new WindowBounds { Left = 100, Top = 80, Width = 700, Height = 800 };
        state.DefaultTaskView = "focus";
        state.WindowOpacityPercent = 95;
        state.InterfaceScalePercent = 110;
        state.BannerHeight = 333;
    });
    var history = new MediaHistoryStore(source);
    var image = history.ImportLocalImage("sample", [1, 2, 3, 4]);
    var oldBanner = new AnimeCache { MediaId = 123, Title = "old banner", ImageData = [5, 6, 7] };
    var recentBanner = new AnimeCache { MediaId = 456, Title = "recent banner", ImageData = [8, 9, 10] };
    history.RecordAnime(oldBanner);
    history.RecordAnime(recentBanner);
    string historyPath = Path.Combine(source, "media-history.json");
    File.WriteAllText(historyPath, JsonSerializer.Serialize(new { history.Images, history.Quotes }));
    history = new MediaHistoryStore(source);
    Check(history.HasShownOnlineAnime(123, "renamed banner") &&
        !history.HasShownOnlineAnime(789, "unseen"), "online refresh skips historical media IDs");
    history.DeleteImages([history.FindAnime(123, oldBanner.Title)!.Id]);
    history.LoadLegacyOnlineImageHashesAsync().GetAwaiter().GetResult();
    Check(history.HasShownOnlineImage(recentBanner.ImageData) &&
        !history.HasShownOnlineImage(history.ReadImage(image)),
        "older online banners participate in content matching");
    history.RecordAnime(new AnimeCache { MediaId = 789, Title = "unseen", ImageData = [11, 12] });
    var reopenedHistory = new MediaHistoryStore(source);
    Check(reopenedHistory.HasShownOnlineAnime(123, "renamed banner") &&
        reopenedHistory.HasShownOnlineImage(oldBanner.ImageData) &&
        reopenedHistory.HasShownOnlineImage(recentBanner.ImageData) &&
        reopenedHistory.FindAnime(123, oldBanner.Title) is null,
        "deleted banners are still excluded after reopening");
    var blocked = new BlockedAnime { MediaId = oldBanner.MediaId, Title = oldBanner.Title,
        ImageHash = MediaHistoryStore.ImageHash(oldBanner.ImageData) };
    var restoredBlock = JsonSerializer.Deserialize<BlockedAnime>(JsonSerializer.Serialize(blocked))!;
    Check(restoredBlock.MatchesImageHash(MediaHistoryStore.ImageHash(oldBanner.ImageData)) &&
        !restoredBlock.MatchesImageHash(MediaHistoryStore.ImageHash(recentBanner.ImageData)),
        "a blocked image's content identity survives saving independently of history");

    string folders = Path.Combine(scratch, "image-folders");
    var layout = new MediaHistoryStore(folders);
    layout.RecordAnime(recentBanner);
    var folderImage = layout.FindAnime(recentBanner.MediaId, recentBanner.Title)!;
    string imageRoot = MediaHistoryStore.GetImageDirectory(folders);
    string indexedName = folderImage.Id.ToString("N") + folderImage.Extension;
    string legacyFile = Path.Combine(imageRoot, Guid.NewGuid().ToString("N") + ".png");
    File.WriteAllBytes(legacyFile, [1, 2, 3]);
    File.Move(MediaHistoryStore.GetImagePath(imageRoot, folderImage), Path.Combine(imageRoot, indexedName));
    var favorite = new AnimeFavorite { MediaId = recentBanner.MediaId, Title = recentBanner.Title,
        ImageData = recentBanner.ImageData };
    layout.ReconcileImageFolders([favorite], migrateLegacy: true);
    string favoriteFolder = Path.Combine(imageRoot, MediaHistoryStore.FavoriteImageFolder);
    string favoritePath = Path.Combine(favoriteFolder, indexedName);
    Check(!File.Exists(legacyFile) && File.Exists(Path.Combine(imageRoot, "旧版缓存", Path.GetFileName(legacyFile))) &&
        !File.Exists(Path.Combine(imageRoot, indexedName)) && File.Exists(favoritePath) &&
        layout.ReadImage(folderImage).SequenceEqual(recentBanner.ImageData), "legacy and favorite files are moved without changing bytes");
    Check(layout.FindBlockedImageHash(new BlockedAnime { MediaId = recentBanner.MediaId, Title = recentBanner.Title }) ==
        MediaHistoryStore.ImageHash(recentBanner.ImageData), "older blocks can recover hashes from categorized image files");
    layout.ReconcileImageFolders([]);
    Check(!File.Exists(favoritePath) && File.Exists(Path.Combine(imageRoot, "在线历史", indexedName)),
        "unfavoriting a history image returns it to its original category");
    layout.ReconcileImageFolders([favorite]);
    layout.DeleteImages([folderImage.Id]);
    string detached = Directory.GetFiles(favoriteFolder).Single();
    Check(File.ReadAllBytes(detached).SequenceEqual(recentBanner.ImageData) &&
        new MediaHistoryStore(folders).HasShownOnlineImage(recentBanner.ImageData),
        "removing a favorited image from history retains the favorite and the online deduplication record");
    var folderUsage = PictureUsageSnapshot.Capture(folders, layout, new(), new(), null).Measure();
    Check(folderUsage.Legacy == 3 && folderUsage.Favorites == recentBanner.ImageData.Length &&
        folderUsage.Total == folderUsage.Legacy + folderUsage.Favorites && folderUsage.Ids.Count == 0,
        "storage totals include legacy and detached favorite files without making them eligible for cleanup");
    string imageBundle = Path.Combine(scratch, "image-folders.zip");
    DataTransfer.Export(folders, imageBundle, "image-folders");
    string restoredFolders = Path.Combine(scratch, "restored-image-folders");
    Check(DataTransfer.Import(restoredFolders, imageBundle) is null &&
        File.Exists(Path.Combine(MediaHistoryStore.GetImageDirectory(restoredFolders),
            MediaHistoryStore.FavoriteImageFolder, Path.GetFileName(detached))),
        "categorized image files round-trip in a data package");
    layout.ReconcileImageFolders([]);
    Check(!File.Exists(detached), "unfavoriting removes a generated detached copy");

    var webScreenshot = new AnimeCache
    {
        Title = "Web gallery anime",
        SourcePage = "https://animehistory.org/gallery/screencaps/example/",
        ImageData = [13, 14, 15]
    };
    history.RecordAnime(webScreenshot);
    history.SetChineseTitle(0, webScreenshot.Title, "网页动画");
    Check(history.FindAnime(0, webScreenshot.Title) is { ChineseTitle: "网页动画" } shown &&
        shown.SourcePage == webScreenshot.SourcePage, "web image keeps its title and original page");
    var ids = new[] { image.Id, Guid.NewGuid(), Guid.NewGuid() };
    string playlistPath = Path.Combine(source, "image-playlists.json");
    File.WriteAllText(playlistPath, JsonSerializer.Serialize(new
    {
        CurrentImageId = ids[0],
        CropPositions = new Dictionary<Guid, object>
        {
            [ids[0]] = new { Horizontal = 0, Vertical = 2, Mode = "fit" },
            [ids[1]] = new { Horizontal = 2, Vertical = 1, Mode = "original" }
        }
    }));
    var playlist = new ImagePlaylistStore(source);
    Check(playlist.State.BannerMode == "fit", "migrate current image mode to the shared banner");
    var key = Guid.NewGuid().ToString("N");
    playlist.Change(state =>
    {
        state.CustomLists.Add(new CustomImagePlaylist
        { Id = Guid.ParseExact(key, "N"), Name = "sample list", ImageIds = ids.ToList() });
        state.BannerMode = "stretch";
    });
    playlist.Select(key);
    playlist.SetCurrent(ids[0]);
    var images = ids.Select(id => new HistoryImage { Id = id }).ToList();
    Guid second = playlist.NextRandomId(images, ids[0])!.Value;
    playlist.SetCurrent(second);
    Guid third = playlist.NextRandomId(images, second)!.Value;
    Check(third != ids[0] && third != second, "shuffle without repeat");
    playlist.SetCurrent(third);
    Check(playlist.NextRandomId(images, third) is { } nextImage && nextImage != third,
        "shuffle starts a new round");

    string bundle = Path.Combine(scratch, "export.zip");
    DataTransfer.Export(source, bundle);
    Check(DataTransfer.Inspect(bundle) is { Tasks.Count: 1, HasSettings: true }, "preview archive before importing");
    Check(DataTransfer.Import(target, bundle) is null, "bundle import");
    var imported = JsonSerializer.Deserialize<List<TodoTask>>(
        File.ReadAllText(Path.Combine(target, "tasks.json")))!;
    Check(imported.Count == 1 && imported[0].Text == "imported" &&
        imported[0].Note == "details", "task data roundtrip");
    Check(new TaskTemplateStore(target).Templates.Single().Subtasks.Count == 2,
        "template roundtrip");
    var importedSettings = new AppSettingsStore(target).State;
    Check(!importedSettings.QuoteAutoUpdate && importedSettings.QuoteIntervalMinutes == 240 &&
        !importedSettings.CloseToTray && importedSettings.WindowOpacityPercent == 95 &&
        importedSettings.InterfaceScalePercent == 110 && importedSettings.AlwaysOnTop &&
        importedSettings.RememberWindowBounds && importedSettings.DefaultTaskView == "focus" &&
        importedSettings.BannerHeight == 333 && importedSettings.WindowBounds is { Left: 100, Width: 700 },
        "settings roundtrip");
    Check(importedSettings.WindowBounds!.IsVisibleOn(0, 0, 1920, 1080, 560, 590) &&
        !new WindowBounds { Left = 2500, Top = 100, Width = 700, Height = 800 }
            .IsVisibleOn(0, 0, 1920, 1080, 560, 590) &&
        !new WindowBounds { Left = 100, Top = -700, Width = 700, Height = 800 }
            .IsVisibleOn(0, 0, 1920, 1080, 560, 590), "window placement visibility");
    var importedPlaylist = new ImagePlaylistStore(target).State;
    Check(importedPlaylist.BannerMode == "stretch" && importedPlaylist.CurrentImageId == third &&
        importedPlaylist.CropPositions[ids[0]] is { Horizontal: 0, Vertical: 2 } &&
        importedPlaylist.CropPositions[ids[1]].Horizontal == 2,
        "shared banner mode survives playlist changes, navigation and reload with per-image alignment");
    var importedHistory = new MediaHistoryStore(target);
    Check(importedHistory.ReadImage(importedHistory.Images.Single(item => item.Id == image.Id)).Length == 4 &&
        importedHistory.HasShownOnlineAnime(123, oldBanner.Title) &&
        importedHistory.HasShownOnlineImage(oldBanner.ImageData) &&
        importedHistory.FindAnime(0, webScreenshot.Title)?.SourcePage == webScreenshot.SourcePage,
        "history image and online refresh exclusions roundtrip");

    string invalid = Path.Combine(scratch, "invalid.zip");
    using (var archive = ZipFile.Open(invalid, ZipArchiveMode.Create))
        archive.CreateEntry("../escape");
    bool rejected = false;
    try { DataTransfer.Import(target, invalid); }
    catch (InvalidDataException) { rejected = true; }
    Check(rejected && File.Exists(Path.Combine(target, "tasks.json")),
        "invalid bundle rejected without replacing data");
    await ImageSourceScenarios.Run(scratch);
    ImageSourceScenarios.CheckHistoryCleanup(scratch);
    await SettingsScenarios.CheckData(scratch, project, publicKey, email);
    WorkspaceScenarios.Run(Path.Combine(scratch, "workspace-activity"));
    ConflictCleanupScenarios.Run(scratch);
    PlanningLibraryScenarios.Run(scratch);
    await LiveSyncScenarios.Run(scratch);
    Console.WriteLine("Task planning, account, playlist, and transfer smoke passed");
}
finally { Directory.Delete(scratch, true); }

sealed class AccountStub : HttpMessageHandler
{
    public int TaskRequests, LibraryRequests;
    public int RecoveryRequests { get; private set; }
    public int LoginRequests { get; private set; }
    public int Verifications { get; private set; }
    public int PasswordUpdates { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var body = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(token));
        object reply = new { };
        var user = new { id = "test-owner", email = "sample@example.test" };
        var credentials = new { user, access_token = "test-access", refresh_token = "test-refresh", expires_in = 3600 };
        switch (request.RequestUri!.AbsolutePath)
        {
            case "/auth/v1/recover" when body.RootElement.GetProperty("email").GetString() == user.email:
                RecoveryRequests++;
                break;
            case "/auth/v1/verify" when body.RootElement.GetProperty("type").GetString() == "recovery" &&
                body.RootElement.GetProperty("token_hash").GetString() == "test-verification-token-1234":
                Verifications++;
                reply = credentials;
                break;
            case "/auth/v1/token" when body.RootElement.GetProperty("password").GetString() == "reset-password-for-test":
                LoginRequests++;
                reply = credentials;
                break;
            case "/auth/v1/user" when request.Method == HttpMethod.Put && request.Headers.Authorization?.Parameter == "test-access" &&
                body.RootElement.TryGetProperty("password", out _):
                PasswordUpdates++;
                reply = user;
                break;
            case "/rest/v1/rpc/mochi_library_v1":
                LibraryRequests++;
                reply = new { Known = new Dictionary<string,string>(), Rows = Array.Empty<object>() };
                break;
            case "/rest/v1/rpc/mochi_sync_v1":
                TaskRequests++;
                reply = new { Tasks = Array.Empty<object>(), Conflicts = Array.Empty<object>(), Deleted = Array.Empty<object>() };
                break;
            default:
                throw new InvalidOperationException("Unexpected fake account endpoint");
        }
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(reply)) };
    }
}
