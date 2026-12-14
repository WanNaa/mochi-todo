using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace MoChiTodo;

public partial class MainWindow : Window
{
    private readonly List<TodoTask> tasks = [];
    private readonly string dataPath = Path.Combine(StoragePaths.Root, "tasks.json");
    private readonly string quotePath = Path.Combine(StoragePaths.Root, "saying.json");
    private readonly string animePath = Path.Combine(StoragePaths.Root, "anime.json");
    private readonly string mediaPreferencesPath = Path.Combine(StoragePaths.Root,
        "media-preferences.json");
    private static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private static readonly HttpClient imageHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(18),
        MaxResponseContentBufferSize = 6_000_000
    };
    private static readonly TimeSpan MediaRetryInterval = TimeSpan.FromMinutes(5);
    private TimeSpan ImageUpdateInterval =>
        TimeSpan.FromMinutes(imagePlaylists?.ActiveIntervalMinutes ?? 30);
    private bool IsWbossPlaylist => imagePlaylists?.State.ActiveKey == WbossCoverSource.Key;
    private TimeSpan QuoteUpdateInterval =>
        TimeSpan.FromMinutes(appSettings?.State.QuoteIntervalMinutes ?? 30);
    private string filter = "focus";
    private string dateView = "all";
    private DateOnly lastViewDate = DateOnly.FromDateTime(DateTime.Today);
    private readonly HashSet<Guid> expandedTasks = [];
    private TaskJournal? journal;
    private List<TodoTask> journalBaseline = [];
    private JournalEntry? toastEntry;
    private readonly DispatcherTimer undoTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private readonly DispatcherTimer taskSearchTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer windowBoundsTimer = new() { Interval = TimeSpan.FromMilliseconds(650) };
    private bool boundsSaveFailed;
    private Forms.NotifyIcon? trayIcon;
    private Forms.ContextMenuStrip? trayMenu;
    private Drawing.Font? trayMenuFont;
    private Drawing.Icon? trayOwnedIcon;
    private bool exitRequested;
    private bool importing;
    private bool animeRefreshRunning;
    private bool quoteRefreshRunning;
    private bool animeAutoUpdateRunning;
    private bool quoteAutoUpdateRunning;
    private object? refreshAnimeGlyph;
    private DateTimeOffset nextAnimeRefreshAt = DateTimeOffset.MinValue;
    private DateTimeOffset nextQuoteRefreshAt = DateTimeOffset.MinValue;
    private bool mediaPreferencesAvailable = true;
    private MediaPreferences mediaPreferences = new();
    private MediaHistoryStore? mediaHistory;
    private ImagePlaylistStore? imagePlaylists;
    private TaskTemplateStore? taskTemplates;
    private AppSettingsStore? appSettings;
    private PhoneSyncServer? phoneSync;
    private Task? phoneSyncStartup;
    private CloudSync? cloudSync;
    private string? cloudStartupError;
    private bool historyRecordingAvailable = true;
    private AnimeCache? currentAnime;
    private Guid? currentImageHistoryId;
    private readonly Dictionary<string, string> chineseAnimeTitles = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> resolvingAnimeTitles = new(StringComparer.OrdinalIgnoreCase);
    private SayingCache? currentSaying;
    private LastDislike? lastDislike;
    private int animeRequestVersion;
    private int quoteRequestVersion;
    private int imageAnimationVersion;
    private ObjectAnimationUsingKeyFrames? bannerGif;
    private Brush? animePlaceholderBrush;
    private TaskDragAdorner? dragAdorner;
    private AdornerLayer? dragAdornerLayer;
    private Border? activeDropIndicator;

    private static readonly Brush Ink = Brush("#443A56");
    private static readonly Brush Muted = Brush("#A99DAF");
    private static readonly Brush Pink = Brush("#E7A8C8");

    public MainWindow()
    {
        InitializeComponent();
        HeaderBar.SizeChanged += (sender, e) =>
        {
            if (e.WidthChanged) LayoutHeaderStatus();
            if (e.HeightChanged) UpdateQuoteLayout(sender, e);
        };
        AppMenu.SizeChanged += (_, e) => { if (e.WidthChanged) LayoutHeaderStatus(); };
        LayoutHeaderStatus();
        refreshAnimeGlyph = RefreshAnimeButton.Content;
        AnimeBanner.ContextMenu = new ContextMenu();
        animePlaceholderBrush = AnimeImage.Fill;
        AnimeImage.IsVisibleChanged += (_, _) =>
        {
            if (bannerGif != null && AnimeImage.Fill is ImageBrush brush)
                brush.BeginAnimation(ImageBrush.ImageSourceProperty, AnimeImage.IsVisible ? bannerGif : null);
        };
        try
        {
            if (File.Exists(dataPath))
                tasks = JsonSerializer.Deserialize<List<TodoTask>>(File.ReadAllText(dataPath)) ?? [];
            foreach (var task in tasks)
            {
                task.Subtasks ??= [];
                task.RepeatKind ??= "none";
                if (task.RepeatKind is not ("none" or "daily" or "weekdays" or "weekly" or "monthly" or "custom"))
                    task.RepeatKind = "none";
                task.RepeatEveryDays = Math.Clamp(task.RepeatEveryDays, 1, 365);
                task.Note ??= "";
                task.Reference ??= "";
                task.ListName = TaskOrganization.ListName(task.ListName);
                task.Priority = Math.Clamp(task.Priority, 0, 3);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"待办数据读取失败，原文件未更改。\n\n{dataPath}\n\n{ex.Message}",
                "MoChi Todo", MessageBoxButton.OK, MessageBoxImage.Error);
            Loaded += (_, _) => Close();
            return;
        }
        try
        {
            if (File.Exists(mediaPreferencesPath))
                mediaPreferences = PictureCatalog.Read(mediaPreferencesPath, migrate: true);
            mediaPreferences.FavoriteAnime ??= [];
            mediaPreferences.FavoriteQuotes ??= [];
            mediaPreferences.BlockedAnime ??= [];
            mediaPreferences.BlockedQuotes ??= [];
        }
        catch (Exception ex)
        {
            mediaPreferencesAvailable = false;
            MessageBox.Show($"收藏与屏蔽数据读取失败，原文件未更改。\n\n{mediaPreferencesPath}\n\n{ex.Message}",
                "MoChi Todo", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        try { mediaHistory = new MediaHistoryStore(); }
        catch (Exception ex)
        {
            MessageBox.Show($"历史记录读取失败，原文件未更改。\n\n{ex.Message}",
                "MoChi Todo", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        if (mediaHistory is not null)
        {
            try
            {
                mediaHistory.ImportExisting(ReadMediaCache<AnimeCache>(animePath),
                    ReadMediaCache<SayingCache>(quotePath), mediaPreferences,
                    CacheFileTime(animePath), CacheFileTime(quotePath));
                if (mediaPreferencesAvailable)
                    mediaHistory.ReconcileImageFolders(mediaPreferences.FavoriteAnime.ToArray(), migrateLegacy: true);
            }
            catch (Exception ex)
            {
                historyRecordingAvailable = false;
                MessageBox.Show($"历史记录初始化失败：{ex.Message}",
                    "MoChi Todo", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        try { imagePlaylists = new ImagePlaylistStore(); }
        catch (Exception ex)
        {
            MessageBox.Show($"图片播放列表读取失败，暂时使用在线更新。\n\n{ex.Message}",
                "MoChi Todo", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        try { taskTemplates = new TaskTemplateStore(); }
        catch (Exception ex)
        {
            TemplateButton.IsEnabled = false;
            MessageBox.Show($"任务模板读取失败，原文件未更改。\n\n{ex.Message}",
                "MoChi Todo", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        try
        {
            appSettings = new AppSettingsStore();
            ApplyAppearance();
            ApplySavedWindowBounds();
            filter = appSettings.State.DefaultTaskView;
            if (filter == "agenda") { filter = "all"; DateViewInput.SelectedIndex = 1; }
        }
        catch (Exception ex)
        {
            SettingsButton.IsEnabled = false;
            MessageBox.Show($"设置读取失败，原文件未更改。\n\n{ex.Message}",
                "MoChi Todo", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        try { journal = new TaskJournal(StoragePaths.Root); journalBaseline = SnapshotTasks(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "操作记录读取失败"); }
        UpdateMediaButtons();
        Refresh();
        phoneSync = new PhoneSyncServer(StoragePaths.Root, (request, cancellation) =>
            Dispatcher.InvokeAsync(() => SyncPhoneTasks(request), DispatcherPriority.Background, cancellation).Task)
        { ReadScopes = () => (appSettings?.State.SyncTasks != false, appSettings?.State.SyncLibrary != false) };
        try { cloudSync = new CloudSync(StoragePaths.Root) { TaskSyncEnabled = () => appSettings?.State.SyncTasks != false }; }
        catch (Exception ex) { cloudStartupError = ex.Message; }
        try { shelf = new SharedShelf(StoragePaths.Root); }
        catch (Exception ex) { MessageBox.Show(this,ex.Message,"共享资料库读取失败"); }
        Loaded += (_,_)=>Dispatcher.BeginInvoke(CaptureLibrary, DispatcherPriority.Background);
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += WindowsPreferenceChanged;
        Closed += (_, _) => Microsoft.Win32.SystemEvents.UserPreferenceChanged -= WindowsPreferenceChanged;
        PlanDateInput.SelectedDateChanged += (_, _) => { if (!settingComposerDate) composerDateEdited = true; };
        ResetComposerDate();
        InitializeStorageMaintenance();
        InitializePlanner();
        InitializeAppMenu();
        InitializeStudio();
        RefreshTaskLists();
        InitializeCloudSchedule();
        undoTimer.Tick += (_, _) => ClearUndo();
        taskSearchTimer.Tick += (_, _) => { taskSearchTimer.Stop(); RefreshTaskResults(); };
        windowBoundsTimer.Tick += (_, _) =>
        {
            windowBoundsTimer.Stop();
            SaveWindowBounds();
        };
        LocationChanged += (_, _) => QueueWindowBoundsSave();
        SizeChanged += (_, _) => QueueWindowBoundsSave();
        SetupTray();
        Loaded += async (_, _) =>
        {
            TaskInput.Focus();
            AddLegacyBlockedImageHashes();
            phoneSyncStartup ??= ResumePhoneSyncAsync();
            if (IsWbossPlaylist)
                await LoadWbossPlaylistAsync(restoreCurrent: true);
            else if (imagePlaylists is { } playlist &&
                playlist.State.ActiveKey != ImagePlaylistStore.Online)
                await ShowCurrentPlaylistImageAsync();
            else if (imagePlaylists is { State.AutoAdvance: false })
            {
                await LoadAnimeAsync(restoreCache: true);
                nextAnimeRefreshAt = DateTimeOffset.MaxValue;
            }
            if (appSettings?.State.QuoteAutoUpdate == false)
            {
                await LoadSayingAsync(cacheOnly: true);
                nextQuoteRefreshAt = DateTimeOffset.MaxValue;
            }
            await CheckMediaUpdatesAsync(restoreAnimeCache: true);
            mediaStartupComplete = true;
            await CheckImageCleanupAsync();
        };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        timer.Tick += async (_, _) =>
        {
            timer.Interval = TimeSpan.FromMinutes(1);
            var today = DateOnly.FromDateTime(DateTime.Today);
            if (today != lastViewDate) { lastViewDate = today; Refresh(); }
            await CheckMediaUpdatesAsync();
            var remaining = nextAnimeRefreshAt - DateTimeOffset.UtcNow;
            if (remaining > TimeSpan.Zero && remaining < TimeSpan.FromMinutes(1))
                timer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, Math.Ceiling(remaining.TotalMilliseconds)));
        };
        timer.Start();
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        Closing += (_, e) =>
        {
            windowBoundsTimer.Stop();
            SaveWindowBounds();
            if (exitRequested || appSettings?.State.CloseToTray == false)
            {
                if (ImageFeedbackSaving)
                {
                    e.Cancel = true;
                    closeAfterImageFeedback = true;
                    return;
                }
                exitRequested = true;
                return;
            }
            e.Cancel = true;
            HideToTray();
        };
        Closed += (_, _) =>
        {
            _ = phoneSync?.StopAsync();
            windowBoundsTimer.Stop();
            taskSearchTimer.Stop();
            if (trayIcon is not null) trayIcon.Visible = false;
            trayIcon?.Dispose();
            trayMenu?.Dispose();
            trayMenuFont?.Dispose();
            trayOwnedIcon?.Dispose();
        };
    }

    private void SetupTray()
    {
        trayMenu = new Forms.ContextMenuStrip();
        trayMenuFont = new Drawing.Font(((FontFamily)FindResource("MoChiUiFont")).Source, trayMenu.Font.SizeInPoints + 2);
        trayMenu.Font = trayMenuFont;
        trayMenu.Items.Add("打开待办", null, (_, _) => Dispatcher.Invoke(RestoreFromTray));
        trayMenu.Items.Add("快速添加待办", null, (_, _) => Dispatcher.Invoke(OpenQuickAdd));
        trayMenu.Items.Add("手机同步…", null, (_, _) => Dispatcher.Invoke(OpenPhoneSync));
        trayMenu.Items.Add("账号云同步…", null, (_, _) => Dispatcher.Invoke(OpenCloudSync));
        trayMenu.Items.Add("退出", null, (_, _) => Dispatcher.Invoke(ExitFromTray));
        try
        {
            if (Environment.ProcessPath is { } path)
                trayOwnedIcon = Drawing.Icon.ExtractAssociatedIcon(path);
        }
        catch { /* The standard Windows icon is sufficient when extraction fails. */ }
        trayIcon = new Forms.NotifyIcon
        {
            Icon = trayOwnedIcon ?? Drawing.SystemIcons.Application,
            Text = "MoChi Todo",
            ContextMenuStrip = trayMenu,
            Visible = true
        };
        trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) Dispatcher.Invoke(RestoreFromTray);
        };
    }

    private void HideToTray()
    {
        if (trayIcon is null) return;
        windowBoundsTimer.Stop();
        SaveWindowBounds();
        ShowInTaskbar = false;
        Hide();
    }

    internal void StartHidden()
    {
        HideToTray();
        ApplyAppearance();
    }

    private void WindowsPreferenceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (!Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(() => { if (!exitRequested && appSettings?.State.Brightness == "system") ApplyAppearance(); });
    }

    private void ApplyAppearance()
    {
        ThemeManager.Apply(appSettings?.State.ThemeKey, appSettings?.State.Brightness);
        int opacity = appSettings?.State.WindowOpacityPercent ?? 100;
        int scale = appSettings?.State.InterfaceScalePercent ?? 100;
        Opacity = opacity / 100d;
        RootGrid.LayoutTransform = new ScaleTransform(scale / 100d, scale / 100d);
        MinWidth = 560 + 6 * Math.Max(0, scale - 100);
        // Include the window frame and root margins around the scaled content.
        MinHeight = appSettings?.State.CompactMode == true
            ? Math.Ceiling(445 * scale / 100d + 80)
            : Math.Max(590, Math.Ceiling(540 * scale / 100d + 80));
        Topmost = appSettings?.State.AlwaysOnTop ?? false;
        ApplyCompactMode();
        ApplyQuickAddHotkey();
        taskRows.Clear();
        Refresh();
    }

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) ArrangeTaskFilters();
        if (e.HeightChanged) UpdateQuoteLayout(sender, e);
    }

    private void SelectionActions_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) ArrangeTaskFilters();
    }

    private void ArrangeTaskFilters()
    {
        double width = RootGrid.ActualWidth - TaskFilters.Margin.Left - TaskFilters.Margin.Right;
        if (width <= 0) return;
        double actions = SelectionActions.DesiredSize.Width;
        double views = ViewTabs.DesiredSize.Width;
        double syncWidth = SyncSummaryButton.MaxWidth + actions;
        double fieldsAndSync = 269 + 64 + syncWidth;
        bool oneRow = width >= views + 260 + 466 + syncWidth + 48;
        bool moveEndSelection = selectingTasks && width < 630;
        bool overflow = width < fieldsAndSync || moveEndSelection;

        FilterRowGap.Height = new GridLength(oneRow ? 0 : 6);
        Grid.SetRow(FilterFields, oneRow ? 0 : 2);
        Grid.SetColumn(FilterFields, oneRow ? 2 : 0);
        Grid.SetColumnSpan(FilterFields, oneRow ? 1 : overflow ? 5 : 3);
        FilterFields.Width = oneRow ? 466 : double.NaN;
        FilterFields.HorizontalAlignment = oneRow ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;

        Grid.SetRow(SelectionActions, oneRow || overflow ? 0 : 2);
        SelectTasksButton.Visibility = moveEndSelection ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetRow(SyncSummaryButton, oneRow ? 0 : 2);
        SyncSummaryButton.Visibility = overflow ? Visibility.Collapsed : Visibility.Visible;
        FilterMoreButton.Visibility = overflow ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumnSpan(FilterSummary, oneRow || overflow ? 1 : 4);
        FilterSummary.HorizontalAlignment = oneRow || overflow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        FilterSummary.Visibility = overflow ? Visibility.Collapsed : Visibility.Visible;
    }

    private void FilterMore_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = FilterMoreButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        if (!SelectTasksButton.IsVisible)
            AddMenuAction(menu, "结束多选", () => SelectTasks_Click(SelectTasksButton, new RoutedEventArgs()));
        if (!FilterSummary.IsVisible)
            menu.Items.Add(new MenuItem { Header = $"待办 {PendingCount.Text}　已完成 {DoneCount.Text}　聚焦 {FocusCount.Text}", IsEnabled = false });
        if (cloudSync?.IsConfigured == true)
        {
            menu.Items.Add(new MenuItem { Header = LastCloudSyncLabel.Text, IsEnabled = false });
            var manual = new MenuItem { Header = SyncActionLabel.Text, IsEnabled = SyncSummaryButton.IsEnabled };
            manual.Click += async (_, _) => await RunManualSyncAsync();
            menu.Items.Add(manual);
        }
        else AddMenuAction(menu, "账号云同步设置", OpenCloudSync);
        menu.IsOpen = true;
    }

    private void UpdateQuoteLayout(object sender, SizeChangedEventArgs e)
    {
        if (RootGrid.ActualHeight <= 0 || MediaFooter.Visibility != Visibility.Visible) return;
        // Reserve room for the banner, its toolbar and the first task on short windows.
        double available = RootGrid.ActualHeight - HeaderBar.DesiredSize.Height
            - TaskComposer.DesiredSize.Height - TaskFilters.DesiredSize.Height
            - MediaToolbar.DesiredSize.Height - MediaFooter.Margin.Bottom - QuoteCard.Margin.Top
            - QuoteCard.Padding.Top - QuoteCard.Padding.Bottom - QuoteCard.BorderThickness.Top
            - QuoteCard.BorderThickness.Bottom - TaskListRow.MinHeight - BannerRow.MinHeight;
        int lines = Math.Clamp((int)Math.Floor(available / QuoteText.LineHeight), 1, 5);
        QuoteText.MaxHeight = lines * QuoteText.LineHeight;
    }

    private void ApplySavedWindowBounds()
    {
        if (appSettings?.State is not { RememberWindowBounds: true,
            WindowBounds: { } bounds }) return;
        if (!bounds.IsVisibleOn(SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth,
            SystemParameters.VirtualScreenHeight, MinWidth, MinHeight)) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = bounds.Left;
        Top = bounds.Top;
        Width = bounds.Width;
        Height = bounds.Height;
    }

    private void QueueWindowBoundsSave()
    {
        if (appSettings?.State.RememberWindowBounds != true || !IsLoaded || boundsSaveFailed) return;
        windowBoundsTimer.Stop();
        windowBoundsTimer.Start();
    }

    private void SaveWindowBounds()
    {
        if (importing || appSettings?.State.RememberWindowBounds != true || !IsLoaded || boundsSaveFailed) return;
        Rect rect = RestoreBounds;
        var saved = new WindowBounds
        {
            Left = WindowState == System.Windows.WindowState.Normal ? Left : rect.Left,
            Top = WindowState == System.Windows.WindowState.Normal ? Top : rect.Top,
            Width = WindowState == System.Windows.WindowState.Normal ? ActualWidth : rect.Width,
            Height = WindowState == System.Windows.WindowState.Normal ? ActualHeight : rect.Height
        };
        if (!saved.HasValidSize()) return;
        var old = appSettings.State.WindowBounds;
        if (old is not null && Math.Abs(old.Left - saved.Left) < 0.5 &&
            Math.Abs(old.Top - saved.Top) < 0.5 &&
            Math.Abs(old.Width - saved.Width) < 0.5 &&
            Math.Abs(old.Height - saved.Height) < 0.5) return;
        try { appSettings.Change(state => state.WindowBounds = saved); }
        catch (Exception ex)
        {
            boundsSaveFailed = true;
            MessageBox.Show($"窗口位置保存失败：{ex.Message}", "MoChi Todo",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal void RestoreFromTray()
    {
        if (Application.Current.Windows.OfType<PlaylistImageViewer>().FirstOrDefault(window => window.IsVisible) is { } viewer)
        {
            if (viewer.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(viewer);
            viewer.Activate();
            return;
        }
        ShowInTaskbar = true;
        Show();
        if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
        Activate();
        TaskInput.Focus();
    }

    internal void ExitFromTray()
    {
        if (ImageFeedbackSaving)
        {
            closeAfterImageFeedback = true;
            return;
        }
        exitRequested = true;
        quickAddWindow?.Close();
        Close();
    }

    private async Task ResumePhoneSyncAsync()
    {
        try { if (phoneSync?.Enabled == true) await phoneSync.StartAsync(); }
        catch { /* Report startup errors in the pairing dialog when requested. */ }
    }

    private async void OpenPhoneSync()
    {
        RestoreFromTray();
        await ShowPhoneSyncAsync(this);
    }

    internal async Task ShowPhoneSyncAsync(Window owner)
    {
        if (phoneSync is null) return;
        if (phoneSyncStartup is not null) await phoneSyncStartup;
        if (owner.IsVisible && !exitRequested)
            new PhoneSyncDialog(phoneSync) { Owner = owner }.ShowDialog();
    }

    private bool ModalBlocksSync => ComponentDispatcher.IsThreadModal &&
        !OwnedWindows.OfType<SettingsDialog>().Any(settings => settings.CanReceiveSync);

    private string? SyncPhoneTasks(PhoneTaskRequest request)
    {
        if (exitRequested || importing || previewingImport || ((request.Edits.Count > 0 || request.Library?.Rows.Count > 0 || request.FolderMarks?.Count > 0 || request.ListNames?.Count > 0) && ModalBlocksSync))
            return null;
        bool syncTasks = appSettings?.State.SyncTasks != false;
        bool changed = false;
        var reply = PhoneTaskSync.ApplyForScope(syncTasks, tasks, request, DateTimeOffset.Now, () =>
        {
            Save("局域网同步", false);
            MarkCloudPending();
            changed = true;
        });
        if (reply == null) return null;
        if (changed)
        {
            ClearUndo();
            Refresh();
        }
        if (!reply.TasksPaused && appSettings is { } settings)
        {
            var marks = new FolderCatalog(Folders.Values.Concat(request.FolderMarks ?? [])).Values.Order(StringComparer.Ordinal).ToList();
            var names = settings.State.TaskLists.Concat(request.ListNames ?? []).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
            if (!marks.SequenceEqual(settings.State.FolderMarks.Order(StringComparer.Ordinal)) ||
                !names.SequenceEqual(settings.State.TaskLists.Order(StringComparer.OrdinalIgnoreCase)))
            {
                settings.Change(state => { state.TaskLists = names; state.FolderMarks = marks; });
                NotifyCatalogSaved();
                Refresh();
            }
            reply = reply with { FolderMarks = marks, ListNames = AllListNames().Take(100).ToList() };
        }
        if (appSettings?.State.SyncLibrary != false && shelf is not null && request.Library is {} packet)
        {
            FlushFeedbackLibrary();
            if(ReceiveLibrary(packet.Rows)) NotifyCatalogSaved();
            reply=reply with { Library=shelf.Packet(packet.Known) };
        }
        return PhoneSyncServer.Serialize(reply with { ChangeToken = phoneSync?.Changes.Current });
    }

    private async void OpenCloudSync()
    {
        RestoreFromTray();
        await ShowCloudSyncAsync(this);
    }

    internal async Task ShowCloudSyncAsync(Window owner)
    {
        if (cloudSync is not { } cloud)
        {
            MessageBox.Show(owner, "云同步资料无法读取：" + cloudStartupError, "MoChi Todo");
            return;
        }
        var dialog = new CloudSyncDialog(cloud, () => SyncCloudAsync(fromCloudDialog: true)) { Owner = owner };
        dialog.ShowDialog();
        if (exitRequested || !owner.IsVisible) return;
        if (dialog.ResolveConflict && ResolveCloudConflict(cloud, owner))
            await SyncCloudAsync(fromCloudDialog: true);
    }

    private async Task<bool> SyncCloudAsync(bool fromCloudDialog = false)
    {
        bool Blocked() => dragAdorner is not null || (!fromCloudDialog && ModalBlocksSync);
        if (!CloudExchangeAvailable || cloudSync is not { Busy: false } cloud || exchangeRunning || Blocked())
            return false;
        exchangeRunning = true;
        try
        {
            RefreshSyncSummary();
            bool moreTasks = appSettings?.State.SyncTasks != false;
            bool moreLibrary = appSettings?.State.SyncLibrary != false;
            if (!moreTasks && !moreLibrary)
            {
                cloud.Status = "同步范围已关闭";
                return false;
            }
            const int batchLimit = 32;
            for (int batch = 0; batch < batchLimit; batch++)
            {
                if (!CloudExchangeAvailable || Blocked()) return false;
                if (moreTasks && appSettings?.State.SyncTasks != false)
                {
                    var snapshot = SnapshotTasks();
                    var edits = cloud.Plan(snapshot);
                    var reply = await cloud.ExchangeAsync(edits, refreshProfile: batch == 0);
                    if (!CloudExchangeAvailable || appSettings?.State.SyncTasks == false)
                    {
                        cloud.Status = cloud.IsPaused ? "已暂停" : "等待同步";
                        return false;
                    }
                    if (Blocked())
                    {
                        cloud.Status = "等待编辑结束后更新列表";
                        return false;
                    }
                    var merged = cloud.Merge(tasks, snapshot, edits, reply);
                    ApplyCloudTasks(merged.Tasks);
                    cloud.SaveLedger(merged.Ledger);
                    moreTasks = cloud.Plan(tasks).Count > 0;
                    cloud.RememberSuccess(reply.Tasks.Count, moreTasks);
                }
                else moreTasks = false;
                if (moreLibrary && appSettings?.State.SyncLibrary != false)
                {
                    var library = await ExchangeLibrary(cloud, fromCloudDialog);
                    if (library == LibraryExchange.Deferred) return false;
                    moreLibrary = library == LibraryExchange.More;
                }
                else moreLibrary = false;
                if (!moreTasks && !moreLibrary) return true;
            }
            cloud.Status = "部分资料待同步";
            return false;
        }
        catch (HttpRequestException ex) when (ex.StatusCode is not null) { cloud.Status = ex.Message; return false; }
        catch (Exception) { cloud.Status = "云同步暂未完成，本地修改仍在待办中"; return false; }
        finally { exchangeRunning = false; RefreshSyncSummary(); }
    }

    private void ApplyCloudTasks(List<TodoTask> next)
    {
        if (tasks.Count == next.Count && tasks.Zip(next).All(pair => CloudSync.Same(pair.First, pair.Second)))
            return;
        var previous = tasks.ToList();
        tasks.Clear();
        tasks.AddRange(next);
        try { Save("账号云同步", false); }
        catch
        {
            tasks.Clear();
            tasks.AddRange(previous);
            throw;
        }
        ClearUndo();
        Refresh();
    }

    private bool ResolveCloudConflict(CloudSync cloud, Window owner)
    {
        if (appSettings?.State.SyncTasks == false) { MessageBox.Show(owner, "请先在同步范围中开启待办。"); return false; }
        if (cloud.Ledger.Conflicts.Count == 0) return false;
        var (id, remote) = cloud.Ledger.Conflicts.First();
        var local = tasks.FirstOrDefault(task => task.Id == id);
        var original = cloud.Ledger.Baseline.GetValueOrDefault(id)?.Task;
        static string Summary(TodoTask? task) => task is null ? "已删除" :
            $"{task.Text} · {(task.Done ? "已完成" : "待办")}\n{task.PlannedDate:yyyy-MM-dd} {task.Note}";
        string body = $"当前电脑版本\n{Summary(local)}\n改动  {TaskOrganization.ChangedFields(original, local)}\n\n" +
            $"云端版本\n{Summary(remote.Task)}\n改动  {TaskOrganization.ChangedFields(original, remote.Task)}\n\n" +
            "两端独立的修改会合并，下面的选择用于冲突字段。";
        var dialog = new CloudConflictDialog(body) { Owner = owner };
        if (dialog.ShowDialog() != true) return false;
        var ledger = new CloudLedger(new(cloud.Ledger.Baseline), new(cloud.Ledger.Conflicts));
        ledger.Conflicts.Remove(id);
        try
        {
            var combined = TaskOrganization.Merge(original, local, remote.Task, preferLocal: !dialog.KeepCloud);
            if (combined is not null || dialog.KeepCloud)
            {
                var next = tasks.ToList();
                int index = next.FindIndex(task => task.Id == id);
                if ((combined ?? remote.Task) is { } selected)
                {
                    if (index < 0) next.Insert(0, selected);
                    else next[index] = selected;
                }
                else if (index >= 0) next.RemoveAt(index);
                ApplyCloudTasks(next);
            }
            if (remote.Tag is null) ledger.Baseline.Remove(id);
            else ledger.Baseline[id] = remote;
            cloud.SaveLedger(ledger);
            return true;
        }
        catch (Exception ex) { MessageBox.Show(owner, "同步冲突保存失败：" + ex.Message, "MoChi Todo"); return false; }
    }

    private static SolidColorBrush Brush(string hex) =>
        ThemeManager.Brush(hex);

    private async Task CheckMediaUpdatesAsync(bool restoreAnimeCache = false)
    {
        if (!mediaPreferencesAvailable || importing) return;
        var now = DateTimeOffset.UtcNow;
        Task quote = appSettings?.State.QuoteAutoUpdate != false &&
            now >= nextQuoteRefreshAt && !quoteAutoUpdateRunning && !quoteRefreshRunning
            ? UpdateQuoteAutomaticallyAsync() : Task.CompletedTask;
        Task anime = now >= nextAnimeRefreshAt && !animeAutoUpdateRunning && !animeRefreshRunning
            ? UpdateAnimeAutomaticallyAsync(restoreAnimeCache) : Task.CompletedTask;
        await Task.WhenAll(quote, anime);
    }

    private async Task UpdateQuoteAutomaticallyAsync()
    {
        quoteAutoUpdateRunning = true;
        try
        {
            if (!await LoadSayingAsync() && nextQuoteRefreshAt <= DateTimeOffset.UtcNow)
                nextQuoteRefreshAt = DateTimeOffset.UtcNow.Add(MediaRetryInterval);
        }
        catch { nextQuoteRefreshAt = DateTimeOffset.UtcNow.Add(MediaRetryInterval); }
        finally { quoteAutoUpdateRunning = false; }
    }

    private async Task UpdateAnimeAutomaticallyAsync(bool restoreCache)
    {
        animeAutoUpdateRunning = true;
        UpdateAnimeRefreshIndicator();
        try
        {
            if (imagePlaylists is { State.AutoAdvance: false })
            {
                nextAnimeRefreshAt = DateTimeOffset.MaxValue;
                return;
            }
            if (IsWbossPlaylist)
            {
                if (!await LoadWbossPlaylistAsync() && nextAnimeRefreshAt <= DateTimeOffset.UtcNow)
                    nextAnimeRefreshAt = DateTimeOffset.UtcNow.Add(MediaRetryInterval);
                return;
            }
            if (imagePlaylists is { } playlist &&
                playlist.State.ActiveKey != ImagePlaylistStore.Online)
            {
                if (playlist.State.AutoAdvance)
                {
                    if (playlist.State.Shuffle) await ShowRandomImageAsync();
                    else await MoveImageAsync(1);
                }
                nextAnimeRefreshAt = DateTimeOffset.UtcNow.Add(ImageUpdateInterval);
                return;
            }
            if (!await LoadAnimeAsync(restoreCache) && nextAnimeRefreshAt <= DateTimeOffset.UtcNow)
                nextAnimeRefreshAt = DateTimeOffset.UtcNow.Add(MediaRetryInterval);
        }
        catch { nextAnimeRefreshAt = DateTimeOffset.UtcNow.Add(MediaRetryInterval); }
        finally
        {
            animeAutoUpdateRunning = false;
            if (!animeRefreshRunning) HideBlockedAnime();
            UpdateAnimeRefreshIndicator();
        }
    }

    private static DateTimeOffset? CacheUpdatedAt(DateTimeOffset? updatedAt,
        string cachedDate, string today, string path)
    {
        if (updatedAt is not null) return updatedAt;
        if (cachedDate != today) return null;
        var modified = File.GetLastWriteTimeUtc(path);
        return modified > DateTime.UnixEpoch ? new DateTimeOffset(modified) : null;
    }

    private static bool CacheIsFresh(DateTimeOffset? updatedAt, TimeSpan interval)
    {
        var now = DateTimeOffset.UtcNow;
        return updatedAt is { } time && time <= now && now - time < interval;
    }

    private static T? ReadMediaCache<T>(string path) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : null; }
        catch { return null; }
    }

    private static DateTimeOffset? CacheFileTime(string path) => File.Exists(path)
        ? new DateTimeOffset(File.GetLastWriteTimeUtc(path)) : null;

    private void RecordHistory(Action<MediaHistoryStore> record)
    {
        if (mediaHistory is null || !historyRecordingAvailable) return;
        try { record(mediaHistory); }
        catch (Exception ex)
        {
            historyRecordingAvailable = false;
            MessageBox.Show($"历史记录保存失败，图片与一言仍可正常显示。\n\n{ex.Message}",
                "MoChi Todo", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Save(string label = "修改待办", bool local = true, bool record = true)
    {
        if (local && record && journal is not null)
        {
            var previous = journalBaseline.ToDictionary(t => t.Id);
            foreach (var item in tasks)
                if (previous.TryGetValue(item.Id, out var old) && old.PlannedDate < item.PlannedDate &&
                    old.PlannedDate is not null && item.PlannedDate is not null)
                    item.Postponements = (old.Postponements ?? []).Append(DateTimeOffset.Now).TakeLast(64).ToList();
        }
        Directory.CreateDirectory(Path.GetDirectoryName(dataPath)!);
        string temp = dataPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(tasks, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, dataPath, true);
        phoneSync?.Changes.Advance();
        if (local) MarkCloudPending();
        if (journal is not null)
        {
            var snapshot = SnapshotTasks();
            try { if (record) journal.Record(journalBaseline, snapshot, label, local); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "待办已保存，活动记录未写入"); }
            journalBaseline = snapshot;
        }
    }

    private bool SaveAndRefresh(string label = "修改待办")
    {
        try
        {
            Save(label);
            ClearUndo();
            Refresh();
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"保存失败：{ex.Message}", "MoChi Todo",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private List<TodoTask> SnapshotTasks() =>
        tasks.Select(TaskWorkspace.Clone).ToList();

    private void RestoreTasks(List<TodoTask> snapshot)
    {
        tasks.Clear();
        tasks.AddRange(snapshot);
        Refresh();
    }

    private void ChangeTask(Action change, string undoMessage)
    {
        var before = SnapshotTasks();
        try { change(); }
        catch (Exception ex) { RestoreTasks(before); MessageBox.Show(this, ex.Message, "修改未保存"); return; }
        var last = journal?.Entries.FirstOrDefault();
        if (SaveAndRefresh(undoMessage.Replace("，可撤销", ""))) { if (journal?.Entries.FirstOrDefault() is { Reversible: true } entry && entry != last) ShowUndo(undoMessage, entry); }
        else RestoreTasks(before);
    }

    private void ShowUndo(string message, JournalEntry entry)
    {
        toastEntry = entry;
        UndoText.Text = message;
        UndoToast.Visibility = Visibility.Visible;
        undoTimer.Stop();
        undoTimer.Start();
    }

    private void ClearUndo()
    {
        undoTimer.Stop();
        toastEntry = null;
        UndoToast.Visibility = Visibility.Collapsed;
    }

    private void UndoTask_Click(object sender, RoutedEventArgs e)
    {
        if (toastEntry is { } entry) UndoActivity(entry);
    }

    private void AddTask()
    {
        string title = TaskInput.Text.Trim();
        if (title.Length == 0) return;
        if (!composerDateEdited && !composerDateCleared) ResetComposerDate();
        string repeatKind = (RepeatInput.SelectedItem as ComboBoxItem)?.Tag as string ?? "none";
        if (!TryRepeatDays(repeatKind, RepeatDaysInput.Text, out int repeatDays)) return;
        var task = new TodoTask
        {
            Id = Guid.NewGuid(),
            Text = title,
            CreatedAt = DateTimeOffset.Now,
            PlannedDate = PlanDateInput.SelectedDate is DateTime date
                ? DateOnly.FromDateTime(date)
                : repeatKind == "none" ? null : DateOnly.FromDateTime(DateTime.Today),
            RepeatKind = repeatKind,
            RepeatEveryDays = repeatDays
        };
        task.ListName = NewTaskList();
        if (!composerDateCleared && (!composerDateEdited || PlanDateInput.SelectedDate is null) && !ApplyQuickDate(task)) return;
        if (!composerDateCleared && task.PlannedDate is null && dateView is ("today" or "agenda") && repeatKind == "none")
            task.PlannedDate = DateOnly.FromDateTime(DateTime.Today);
        SetTaskDefaults(task, !composerDateCleared);
        tasks.Insert(0, task);
        if (SaveAndRefresh("新建待办"))
        {
            TaskInput.Clear();
            ResetComposerDate();
            RepeatInput.SelectedIndex = 0;
        }
        else
        {
            tasks.Remove(task);
            Refresh();
        }
        TaskInput.Focus();
    }

    private void AddButton_Click(object sender, RoutedEventArgs e) => AddTask();

    private bool composerDateCleared, composerDateEdited, settingComposerDate;
    private void ResetComposerDate()
    {
        settingComposerDate = true;
        try
        {
            PlanDateInput.SelectedDate = appSettings?.State.DefaultDate switch
            {
                "today" => DateTime.Today, "tomorrow" => DateTime.Today.AddDays(1), _ => (DateTime?)null
            };
            composerDateEdited = composerDateCleared = false;
        }
        finally { settingComposerDate = false; }
    }

    private void ClearPlanDate_Click(object sender, RoutedEventArgs e)
    {
        composerDateCleared = true;
        PlanDateInput.SelectedDate = null;
    }
    private string? NewTaskList(bool quick = false)
    {
        if (!quick && listFilter != null && !IsSmart) return SelectedTaskList;
        string? name = EffectiveList(appSettings?.State.DefaultTaskList);
        return TaskListNames().FirstOrDefault(x => string.Equals(x, name, StringComparison.CurrentCultureIgnoreCase));
    }
    private TodoTask SetTaskDefaults(TodoTask task, bool applyDate = true)
    {
        appSettings?.State.ApplyTaskDefaults(task, DateOnly.FromDateTime(DateTime.Today), applyDate);
        return task;
    }

    private void TaskInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AddTask();
            e.Handled = true;
        }
    }

    private void RepeatInput_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RepeatDaysInput is not null)
            RepeatDaysInput.Visibility = (RepeatInput.SelectedItem as ComboBoxItem)?.Tag as string == "custom"
                ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool TryRepeatDays(string kind, string text, out int days)
    {
        days = 1;
        if (kind != "custom") return true;
        if (int.TryParse(text, out days) && days is >= 1 and <= 365) return true;
        MessageBox.Show("自定义重复间隔请输入 1–365 天。", "MoChi Todo");
        RepeatDaysInput.Focus();
        return false;
    }

    private void Filter_Click(object sender, RoutedEventArgs e)
    {
        filter = (string)((Button)sender).Tag;
        if (filter is "focus" or "archive" or "all") DateViewInput.SelectedIndex = 0;
        Refresh();
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F)
        {
            SearchInput.Focus(); SearchInput.SelectAll(); e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.N)
        {
            TaskInput.Focus(); TaskInput.SelectAll(); e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && (e.Key is Key.Z or Key.Y) &&
                 Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase)
        {
            var entry = e.Key == Key.Z ? journal?.Entries.FirstOrDefault(x => x.Reversible && !x.Undone)
                : journal?.Entries.LastOrDefault(x => x.Reversible && x.Undone);
            if (entry is not null) UndoActivity(entry);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && SearchInput.Text.Length > 0 &&
                 (SearchInput.IsKeyboardFocusWithin || expandedTasks.Count == 0))
        {
            SearchInput.Clear(); e.Handled = true;
        }
        else if (e.Key == Key.Escape && expandedTasks.Count > 0)
        {
            expandedTasks.Clear(); Refresh(); e.Handled = true;
        }
    }

    private void SearchInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchHint is null || TasksPanel is null) return;
        SearchHint.Visibility = SearchInput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        taskSearchTimer.Stop();
        if (string.IsNullOrWhiteSpace(SearchInput.Text)) RefreshTaskResults();
        else taskSearchTimer.Start();
    }

    private void DateViewInput_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        dateView = (DateViewInput.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";
        if (filter == "focus" && dateView != "all") filter = "all";
        if (TasksPanel is not null) Refresh();
    }

    private void Refresh(Guid? revealTaskId = null)
    {
        if (changingReviewFilters) return;
        taskSearchTimer.Stop();
        RefreshMini();
        RefreshTaskLists();
        ((CalendarDayAgenda)FindResource("PickerDayAgenda")).Update(CalendarTasks().ToLookup(t => t.PlannedDate!.Value));
        RefreshSyncSummary();
        var today = DateOnly.FromDateTime(DateTime.Today);
        int pending = tasks.Count(t => !t.Done && t.ArchivedAt is null && t.TrashedAt is null);
        int done = tasks.Count(t => t.Done && t.ArchivedAt is null && t.TrashedAt is null);
        int focused = tasks.Count(t => !t.Done && t.ArchivedAt is null && t.TrashedAt is null &&
            t.FocusDate == today);
        PendingCount.Text = pending.ToString();
        DoneCount.Text = done.ToString();
        FocusCount.Text = focused.ToString();
        FocusButton.ToolTip = $"查看今日聚焦（{focused} 项）";
        System.Windows.Automation.AutomationProperties.SetName(FocusButton, $"聚焦 {FocusCount.Text}");
        SetFilterButton(AllButton, filter == "all");
        SetFilterButton(FocusButton, filter == "focus");
        SetFilterButton(PendingButton, filter == "pending");
        SetFilterButton(DoneButton, filter == "done");
        SetFilterButton(ArchiveButton, filter == "archive");

        RefreshTaskResults(revealTaskId);
    }

    private void RefreshTaskResults(Guid? revealTaskId = null)
    {
        if (changingReviewFilters || exitRequested) return;
        var today = DateOnly.FromDateTime(DateTime.Today);
        TasksPanel.Children.Clear();
        string query = SearchInput?.Text.Trim() ?? "";
        var visible = tasks.Where(t => (filter == "trash" ? t.TrashedAt is not null : t.TrashedAt is null &&
            (filter == "archive" ? t.ArchivedAt is not null :
            t.ArchivedAt is null && (filter == "all" ||
            (filter == "pending" && !t.Done) || (filter == "done" && t.Done) ||
            (filter == "focus" && !t.Done && t.FocusDate == today)))) &&
            (filter == "trash" || TaskFeatures.MatchesDate(t.PlannedDate, dateView, today)) &&
            (filter == "trash" || MatchesSelectedList(t)) &&
            (dateView is not ("agenda" or "overdue") || filter is "trash" or "done" or "archive" || !t.Done) &&
            (query.Length == 0 || t.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                t.Note.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                (EffectiveList(t.ListName)?.Contains(query, StringComparison.CurrentCultureIgnoreCase) ?? false) ||
                (t.Attachments?.Any(file => file.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)) ?? false) ||
                t.Reference.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                t.Subtasks.Any(sub => sub.Text.Contains(query,
                    StringComparison.CurrentCultureIgnoreCase)))).ToList();
        RenderPlannerRows(visible, today, revealTaskId);
        EmptyState.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = query.Length > 0 ? "没有找到匹配的小事" : filter == "trash" ? "回收站是空的" : dateView != "all"
            ? "这个日期视图还没有待办" : filter switch
        {
            "pending" => "待办清空啦，休息一下吧 ✨",
            "done" => "完成一件小事，就会出现在这里",
            "focus" => "点任务旁的星星，挑选今天要专注的事",
            "archive" => "归档里还没有任务",
            _ => "这里还空空的，写下第一件小事吧"
        };
    }

    private static void SetFilterButton(Button button, bool selected)
    {
        button.Background = selected ? Pink : Brush("#F6F0FB");
        button.Foreground = selected ? ThemeManager.OnAccent() : Ink;
    }

    private string TaskSchedule(TodoTask task, bool details)
    {
        var parts = new List<string>();
        if (task.PlannedDate is { } planned)
            parts.Add($"计划 {planned.ToString(!details && planned.Year == DateTime.Today.Year ? "M月d日" : "yyyy年M月d日")}");
        if (task.PlannedDate != null && task.Plan?.Slot is {} slot) parts.Add(slot.ToString("HH:mm"));
        if (!task.Done && task.Plan?.Deadline is { } due) parts.Add(StudioClock.Remaining(due, DateTimeOffset.Now));
        if (!task.Done && task.Plan?.Stage is 1 or 2) parts.Add(task.Plan.Stage == 1 ? "进行中" : "等待中");
        if (appSettings?.State.Studio.Sessions.Where(x => x.Id == task.Id).Sum(x => x.Seconds) is > 0 and var seconds)
            parts.Add("专注 " + StudioClock.Duration(seconds));
        if (!task.Done && task.ReminderAt!=null)
        {
            if(TaskFeatures.Alarm(task) is {} reminder)
                parts.Add((reminder == task.ReminderAt ? "提醒 " : "稍后提醒 ") +
                    reminder.ToLocalTime().ToString(details ? "yyyy年M月d日 HH:mm:ss" : "M月d日 HH:mm"));
            else parts.Add("本次提醒已关闭");
        }
        if (task.RepeatKind != "none")
            parts.Add(TaskFeatures.DescribeRepeat(task));
        return string.Join("  ·  ", parts);
    }

    private string TaskTimes(TodoTask task, bool details = false)
    {
        string mode = details ? "full" : appSettings?.State.CardTime ?? "full";
        string Stamp(DateTimeOffset time) => time.ToLocalTime().ToString(mode == "full" ? "yyyy-MM-dd HH:mm:ss" : "MM-dd HH:mm");
        var parts = new List<string>();
        if (details && TaskSchedule(task, true) is { Length: > 0 } schedule) parts.Add(schedule);
        if (EffectiveList(task.ListName) is { } listName) parts.Add(listName);
        if (task.Attachments is { Count: > 0 } files) parts.Add($"附件 {files.Count}");
        if (task.Priority > 0) parts.Add(TaskOrganization.PriorityLabel(task.Priority));
        if (task.Done)
            parts.Add(task.CompletedAt is { } completed
                ? $"完成 {Stamp(completed)}"
                : "完成时间未记录");
        if (task.ArchivedAt is { } archived)
            parts.Add($"归档 {Stamp(archived)}");
        if (mode != "hide" && task.CreatedAt is { } created)
            parts.Add($"创建 {created.ToLocalTime().ToString(details ? "yyyy-MM-dd HH:mm:ss" : "MM-dd HH:mm")}");
        return string.Join("  ·  ", parts);
    }

    private Border CreateTaskRow(TodoTask task)
    {
        Brush normalBorder = Brush("#F3E7F0");
        var card = new Border
        {
            Tag = task,
            Background = Brush("#FFFFFF"),
            BorderBrush = normalBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(17),
            Padding = new Thickness(8, 10, 11, 10),
            Margin = new Thickness(0, 0, 0, 9),
            AllowDrop = true,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true
        };
        Brush hoverBorder = Brush("#E4C4D9");
        card.MouseEnter += (_, _) => card.BorderBrush = hoverBorder;
        card.MouseLeave += (_, _) => card.BorderBrush = normalBorder;
        bool showFocusStar = !task.Done && task.ArchivedAt is null;
        var grid = new Grid();
        TextOptions.SetTextFormattingMode(grid, TextFormattingMode.Display);
        RenderOptions.SetClearTypeHint(grid, ClearTypeHint.Enabled);
        card.Child = grid;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = 44 });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(69) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dots = new Canvas { Width = 14, Height = 21 };
        for (int row = 0; row < 3; row++)
            for (int column = 0; column < 2; column++)
            {
                var dot = new System.Windows.Shapes.Ellipse
                {
                    Width = 3, Height = 3, Fill = Brush("#B8A7BA")
                };
                Canvas.SetLeft(dot, 2 + column * 6);
                Canvas.SetTop(dot, 3 + row * 6);
                dots.Children.Add(dot);
            }
        var dragHandle = new Border
        {
            Child = dots, Visibility = dateView == "agenda" || appSettings?.State.TaskSort is "date" or "priority" or "title" or "newest" ? Visibility.Collapsed : Visibility.Visible,
            Width = 26, Height = 34,
            Background = Brushes.Transparent,
            Cursor = Cursors.SizeAll,
            ToolTip = "按住拖动排序",
            VerticalAlignment = VerticalAlignment.Center
        };
        Point dragStart = default;
        Point grabOffset = default;
        bool dragArmed = false;
        dragHandle.PreviewMouseLeftButtonDown += (_, e) =>
        {
            dragStart = e.GetPosition(dragHandle);
            grabOffset = e.GetPosition(card);
            dragArmed = true;
        };
        dragHandle.PreviewMouseLeftButtonUp += (_, _) => dragArmed = false;
        dragHandle.PreviewMouseMove += (_, e) =>
        {
            if (!dragArmed || e.LeftButton != MouseButtonState.Pressed)
            {
                dragArmed = false;
                return;
            }
            Point current = e.GetPosition(dragHandle);
            if (Math.Abs(current.X - dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(current.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            dragArmed = false;
            try
            {
                var dpi = VisualTreeHelper.GetDpi(card);
                var snapshot = new RenderTargetBitmap(
                    Math.Max(1, (int)Math.Ceiling(card.ActualWidth * dpi.DpiScaleX)),
                    Math.Max(1, (int)Math.Ceiling(card.ActualHeight * dpi.DpiScaleY)),
                    96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
                snapshot.Render(card);
                dragAdornerLayer = AdornerLayer.GetAdornerLayer(TaskScrollViewer);
                if (dragAdornerLayer is not null)
                {
                    dragAdorner = new TaskDragAdorner(TaskScrollViewer, snapshot,
                        new Size(card.ActualWidth, card.ActualHeight), grabOffset);
                    dragAdornerLayer.Add(dragAdorner);
                    dragAdorner.SetPosition(Mouse.GetPosition(TaskScrollViewer));
                    card.Opacity = 0.3;
                }
                DragDrop.DoDragDrop(dragHandle, new DataObject(typeof(TodoTask), task), DragDropEffects.Move);
            }
            finally
            {
                card.Opacity = 1;
                HideDropIndicator();
                if (dragAdorner is not null)
                    dragAdornerLayer?.Remove(dragAdorner);
                dragAdorner = null;
                dragAdornerLayer = null;
            }
        };
        dragHandle.GiveFeedback += (_, e) =>
        {
            e.UseDefaultCursors = false;
            Mouse.SetCursor(Cursors.SizeAll);
            e.Handled = true;
        };
        Grid.SetColumn(dragHandle, 0);
        grid.Children.Add(dragHandle);

        var toggles = new Grid();
        toggles.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(33) });
        toggles.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(toggles, 1);
        grid.Children.Add(toggles);
        if (showFocusStar)
        {
            bool isFocused = task.FocusDate == DateOnly.FromDateTime(DateTime.Today);
            string action = isFocused ? "移出今日聚焦" : "加入今日聚焦";
            var focusStar = TaskCircleButton(isFocused, action);
            focusStar.Content = isFocused;
            focusStar.ContentTemplate = (DataTemplate)Resources["TaskFocusGlyph"];
            focusStar.Foreground = isFocused ? ThemeManager.OnAccent() : Brush("#725D80");
            System.Windows.Automation.AutomationProperties.SetName(focusStar, action);
            focusStar.Click += (_, _) =>
            {
                var today = DateOnly.FromDateTime(DateTime.Today);
                bool remove = task.FocusDate == today;
                ChangeTask(() => task.FocusDate = remove ? null : today,
                    remove ? "已移出今日聚焦，可撤销" : "已加入今日聚焦，可撤销");
            };
            toggles.Children.Add(focusStar);
        }
        var check = TaskCircleButton(task.Done, task.Done ? "标记为待办" : "标记为完成");
        check.Content = task.Done ? "✓" : "";
        if (selectingTasks)
        {
            check.Content = selectedTasks.Contains(task.Id) ? "✓" : "";
            check.ToolTip = "选中待办";
            check.Click += (_, _) => ToggleSelected(task.Id, check);
        }
        else check.Click += (_, _) => ToggleCompleted(task);
        Grid.SetColumn(check, 1);
        toggles.Children.Add(check);

        var textColumn = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 8, 0),
            ToolTip = "双击可编辑"
        };
        var label = new TextBlock
        {
            Text = task.Text,
            Foreground = Ink,
            TextDecorations = task.Done ? TextDecorations.Strikethrough : null,
            TextWrapping = TextWrapping.Wrap,
            FontSize = UiTypography.FromPoints(14),
            FontWeight = FontWeights.Medium
        };
        label.ToolTip = TaskTimes(task, true);
        textColumn.Children.Add(label);
        string schedule = TaskSchedule(task, false);
        if (schedule.Length > 0)
            textColumn.Children.Add(new TextBlock
            {
                Text = schedule, Foreground = Ink, FontWeight = FontWeights.Medium,
                FontSize = UiTypography.FromPoints(11), TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            });
        string times = TaskTimes(task);
        if (times.Length > 0)
            textColumn.Children.Add(new TextBlock
            {
                Text = times,
                Foreground = Muted,
                FontSize = UiTypography.FromPoints(11),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, schedule.Length > 0 ? 2 : 4, 0, 0)
            });
        var subtaskToggle = TaskDetailButton(task.Subtasks.Count == 0 ? "＋ 子任务" :
            $"清单 {task.Subtasks.Count(sub => sub.Done)}/{task.Subtasks.Count} " +
            (expandedTasks.Contains(task.Id) ? "⌄" : "›"), "展开或收起子任务");
        subtaskToggle.Click += (_, _) =>
        {
            if (!expandedTasks.Add(task.Id)) expandedTasks.Remove(task.Id);
            Refresh();
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var leadingActions = new Grid();
        leadingActions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "TaskCardNote" });
        leadingActions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "TaskCardLink" });
        leadingActions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "TaskCardSubtasks" });
        actions.Children.Add(leadingActions);
        var shortcuts = new List<Button>();
        var overflow = new List<(string Label, Action Run)>();
        void AddShortcut(int column, string label, string hint, string menuLabel, Action run)
        {
            var button = TaskDetailButton(label, hint);
            button.Click += (_, _) => run();
            Grid.SetColumn(button, column);
            leadingActions.Children.Add(button);
            shortcuts.Add(button);
            overflow.Add((menuLabel, run));
        }
        if (!string.IsNullOrWhiteSpace(task.Note))
            AddShortcut(0, "备注", task.Note, "查看或编辑备注…", () => EditTask(task));
        if (!string.IsNullOrWhiteSpace(task.Reference))
            AddShortcut(1, "↗", $"打开链接或文件：{task.Reference}", "打开链接或文件", () => OpenReference(task.Reference));
        Grid.SetColumn(subtaskToggle, 2);
        leadingActions.Children.Add(subtaskToggle);
        bool inlineShortcuts = true;
        var planning = TaskDetailButton("更多", "安排、附件与更多操作");
        planning.ContentTemplate = (DataTemplate)Resources["TaskMoreDots"];
        planning.Width = 36;
        planning.Padding = new Thickness(0);
        planning.Click += (_, _) => OpenPlanningMenu(planning, task, inlineShortcuts ? null : overflow);
        actions.Children.Add(planning);
        card.MouseRightButtonUp += (_, e) => { if (!e.Handled) { OpenPlanningMenu(planning,task,null); e.Handled = true; } };
        if (!showFocusStar)
        {
            bool archived = task.ArchivedAt is not null;
            var stateAction = TaskDetailButton(archived ? "恢复" : "归档", archived ? "从归档恢复" : "收进归档");
            stateAction.Click += (_, _) => ChangeTask(() => task.ArchivedAt = archived ? null : DateTimeOffset.Now,
                archived ? "已恢复归档，可撤销" : "已归档待办，可撤销");
            stateAction.Width = 44;
            stateAction.Padding = new Thickness(0);
            actions.Children.Add(stateAction);
        }
        textColumn.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) EditTask(task); };
        Grid.SetColumn(textColumn, 2);
        grid.Children.Add(textColumn);

        var edit = IconButton("✎", "编辑");
        edit.Click += (_, _) => EditTask(task);
        actions.Children.Add(edit);

        var delete = IconButton("×", "删除");
        delete.Click += (_, _) =>
        {
            ChangeTask(() => task.TrashedAt = DateTimeOffset.Now, "已移到回收站，可撤销");
        };
        actions.Children.Add(delete);
        Grid.SetColumn(actions, 3);
        grid.Children.Add(actions);

        var subtaskPadding = subtaskToggle.Padding;
        // Pick the same layout for every card in the list, regardless of its optional actions or counts.
        grid.SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged) return;
            inlineShortcuts = e.NewSize.Width >= 660;
            foreach (var shortcut in shortcuts)
                shortcut.Visibility = inlineShortcuts ? Visibility.Visible : Visibility.Collapsed;
            bool compactSubtasks = e.NewSize.Width < 530;
            subtaskToggle.ContentTemplate = compactSubtasks ? (DataTemplate)Resources["TaskChecklistGlyph"] : null;
            subtaskToggle.Padding = compactSubtasks ? new Thickness(7, 0, 7, 0) : subtaskPadding;
        };

        var dropIndicator = new Border
        {
            Height = 3,
            CornerRadius = new CornerRadius(2),
            Background = Pink,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(5, -9, 5, 0),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        Grid.SetColumnSpan(dropIndicator, grid.ColumnDefinitions.Count);
        Grid.SetRowSpan(dropIndicator, grid.RowDefinitions.Count);
        grid.Children.Add(dropIndicator);

        if (expandedTasks.Contains(task.Id))
        {
            var subtasks = CreateSubtaskPanel(task);
            Grid.SetRow(subtasks, 1);
            Grid.SetColumnSpan(subtasks, grid.ColumnDefinitions.Count);
            grid.Children.Add(subtasks);
        }

        var saveTemplate = new MenuItem { Header = "保存为任务模板" };
        saveTemplate.Click += (_, _) => SaveTaskAsTemplate(task);
        card.ContextMenu = new ContextMenu();
        card.ContextMenu.Items.Add(saveTemplate);
        card.DragOver += (_, e) =>
        {
            var dragged = e.Data.GetDataPresent(typeof(TodoTask))
                ? e.Data.GetData(typeof(TodoTask)) as TodoTask : null;
            if (dragged is null || ReferenceEquals(dragged, task) || !tasks.Contains(dragged))
            {
                if (ReferenceEquals(activeDropIndicator, dropIndicator)) HideDropIndicator();
                e.Effects = DragDropEffects.None;
                e.Handled = true;
                return;
            }
            bool placeAfter = e.GetPosition(card).Y >= card.ActualHeight / 2;
            if (!ReferenceEquals(activeDropIndicator, dropIndicator))
            {
                HideDropIndicator();
                activeDropIndicator = dropIndicator;
                dropIndicator.Opacity = 0;
                dropIndicator.Visibility = Visibility.Visible;
                dropIndicator.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1,
                    TimeSpan.FromMilliseconds(120)));
            }
            dropIndicator.VerticalAlignment = placeAfter
                ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            dropIndicator.Margin = placeAfter
                ? new Thickness(5, 0, 5, -9) : new Thickness(5, -9, 5, 0);
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        };
        card.DragLeave += (_, _) =>
        {
            if (ReferenceEquals(activeDropIndicator, dropIndicator)) HideDropIndicator();
        };
        card.Drop += (_, e) =>
        {
            HideDropIndicator();
            var dragged = e.Data.GetDataPresent(typeof(TodoTask))
                ? e.Data.GetData(typeof(TodoTask)) as TodoTask : null;
            if (dragged is not null && !ReferenceEquals(dragged, task))
                MoveTask(dragged, task, e.GetPosition(card).Y >= card.ActualHeight / 2);
            e.Handled = true;
        };
        return card;
    }

    private Border CreateSubtaskPanel(TodoTask task)
    {
        var panel = new StackPanel();
        foreach (var sub in task.Subtasks)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            var check = new CheckBox
            {
                IsChecked = sub.Done, VerticalAlignment = VerticalAlignment.Center,
                Foreground = sub.Done ? Muted : Ink,
                Content = new TextBlock { Text = sub.Text, TextWrapping = TextWrapping.Wrap,
                    TextDecorations = sub.Done ? TextDecorations.Strikethrough : null }
            };
            check.Click += (_, _) => ChangeTask(() => sub.Done = check.IsChecked == true,
                "已更新子任务，可撤销");
            row.Children.Add(check);
            var edit = new Button
            {
                Content = "✎", ToolTip = "编辑子任务", Width = 26, Height = 26,
                Style = (Style)Resources["PillButton"], Padding = new Thickness(0),
                Background = Brush("#F6F0FB"), Foreground = Brush("#9E8DA5")
            };
            edit.Click += (_, _) =>
            {
                string? changed = NameDialog.Ask(this, "编辑子任务", sub.Text,
                    "子任务内容", 120);
                if (string.IsNullOrWhiteSpace(changed) || changed == sub.Text) return;
                ChangeTask(() => sub.Text = changed[..Math.Min(changed.Length, 120)],
                    "已编辑子任务，可撤销");
            };
            Grid.SetColumn(edit, 1);
            row.Children.Add(edit);
            var delete = new Button
            {
                Content = "×", ToolTip = "删除子任务", Width = 26, Height = 26,
                Style = (Style)Resources["PillButton"], Padding = new Thickness(0),
                Background = Brush("#FFF0F4"), Foreground = Brush("#C7839E")
            };
            delete.Click += (_, _) => ChangeTask(() => task.Subtasks.Remove(sub),
                "已删除子任务，可撤销");
            Grid.SetColumn(delete, 2);
            row.Children.Add(delete);
            panel.Children.Add(row);
        }
        var addRow = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });
        var input = new TextBox
        {
            MaxLength = 120, Height = 28, Padding = new Thickness(8, 0, 8, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            BorderBrush = Brush("#EAD7E9"), BorderThickness = new Thickness(1),
            ToolTip = "输入子任务，按 Enter 添加"
        };
        void AddSubtask()
        {
            string text = input.Text.Trim();
            if (text.Length == 0) { input.Focus(); return; }
            ChangeTask(() => task.Subtasks.Add(new TodoSubtask { Text = text }),
                "已添加子任务，可撤销");
        }
        input.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            AddSubtask();
            e.Handled = true;
        };
        addRow.Children.Add(input);
        var add = new Button
        {
            Content = "添加", Style = (Style)Resources["PillButton"],
            Background = Brush("#E7A8C8"), Foreground = ThemeManager.OnAccent(),
            FontSize = UiTypography.FromPoints(10.25), Padding = new Thickness(0), Margin = new Thickness(5, 0, 0, 0)
        };
        add.Click += (_, _) => AddSubtask();
        Grid.SetColumn(add, 1);
        addRow.Children.Add(add);
        panel.Children.Add(addRow);
        return new Border
        {
            Child = panel, Background = Brush("#FFFAFD"), BorderBrush = Brush("#F3E7F0"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(11),
            Padding = new Thickness(10), Margin = new Thickness(36, 8, 1, 0)
        };
    }

    private void TaskScrollViewer_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(TodoTask))) return;
        dragAdorner?.SetPosition(e.GetPosition(TaskScrollViewer));
        double y = e.GetPosition(TaskScrollViewer).Y;
        if (y < 28)
            TaskScrollViewer.ScrollToVerticalOffset(TaskScrollViewer.VerticalOffset - 12);
        else if (y > TaskScrollViewer.ActualHeight - 28)
            TaskScrollViewer.ScrollToVerticalOffset(TaskScrollViewer.VerticalOffset + 12);
    }

    private void MoveTask(TodoTask dragged, TodoTask target, bool placeAfter)
    {
        if (appSettings?.State.TaskSort is "date" or "priority" or "title" or "newest" || dateView == "agenda") return;
        if (!tasks.Contains(dragged) || !tasks.Contains(target)) return;
        var oldPositions = TasksPanel.Children.OfType<Border>()
            .Where(row => row.Tag is TodoTask)
            .ToDictionary(row => (TodoTask)row.Tag,
                row => row.TranslatePoint(new Point(), TasksPanel).Y);
        var previousOrder = tasks.ToList();
        tasks.Remove(dragged);
        int destination = tasks.IndexOf(target) + (placeAfter ? 1 : 0);
        tasks.Insert(destination, dragged);
        if (tasks.SequenceEqual(previousOrder)) return;
        if (SaveAndRefresh())
            AnimateReorderedRows(oldPositions);
        else
        {
            tasks.Clear();
            tasks.AddRange(previousOrder);
            Refresh();
        }
    }

    private void HideDropIndicator()
    {
        if (activeDropIndicator is null) return;
        activeDropIndicator.BeginAnimation(OpacityProperty, null);
        activeDropIndicator.Visibility = Visibility.Collapsed;
        activeDropIndicator = null;
    }

    private void AnimateReorderedRows(Dictionary<TodoTask, double> oldPositions)
    {
        TasksPanel.UpdateLayout();
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        foreach (var row in TasksPanel.Children.OfType<Border>())
        {
            if (row.Tag is not TodoTask task || !oldPositions.TryGetValue(task, out double oldY))
                continue;
            double newY = row.TranslatePoint(new Point(), TasksPanel).Y;
            double offset = oldY - newY;
            if (Math.Abs(offset) < 0.5) continue;
            var transform = new TranslateTransform(0, offset);
            row.RenderTransform = transform;
            transform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(offset, 0,
                TimeSpan.FromMilliseconds(230)) { EasingFunction = easing });
        }
    }

    private Button TaskCircleButton(bool active, string tooltip) => new()
    {
        Width = 27, Height = 27,
        Background = active ? Pink : Brush("#FFF7FB"),
        Foreground = ThemeManager.OnAccent(),
        BorderBrush = active ? Pink : Brush("#E5B8D0"),
        BorderThickness = new Thickness(1.5),
        VerticalAlignment = VerticalAlignment.Center,
        ToolTip = tooltip,
        Style = (Style)Resources["CheckButton"]
    };

    private Button TaskDetailButton(string label, string tooltip) => new()
    {
        Content = label,
        ToolTip = tooltip,
        Style = (Style)Resources["PillButton"],
        Background = Brush("#F8F1FA"),
        Foreground = Brush("#725D80"),
        FontSize = UiTypography.FromPoints(11.75),
        Height = 30,
        Padding = new Thickness(11, 0, 11, 0),
        Margin = new Thickness(9, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center
    };

    private Button IconButton(string glyph, string tooltip) => new()
    {
        Content = glyph,
        ToolTip = tooltip,
        Style = (Style)Resources["IconButton"],
        Background = Brush("#F8F1FA"),
        Height = 30,
        Margin = new Thickness(9, 0, 0, 0),
        Foreground = Brush("#725D80"),
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center
    };

    private void EditTask(TodoTask task, Window? owner = null)
    {
        var dialog = new EditDialog(task.Text, task.PlannedDate,
            task.RepeatKind, task.RepeatEveryDays, task.Note, task.Reference) { Owner = owner ?? this };
        if (dialog.ShowDialog() != true) return;
        var edited = TaskWorkspace.Clone(task);
        edited.Text = dialog.ResultText;
        edited.ReminderAt = TaskFeatures.MoveReminder(task.ReminderAt, task.PlannedDate, dialog.ResultPlannedDate);
        edited.PlannedDate = dialog.ResultPlannedDate;
        edited.RepeatKind = dialog.ResultRepeatKind;
        if(task.RepeatKind!=edited.RepeatKind)edited.Recurrence=null;
        edited.RepeatEveryDays = dialog.ResultRepeatEveryDays;
        edited.Note = dialog.ResultNote;
        edited.Reference = dialog.ResultReference;
        int scope = 1;
        if (task.RepeatKind != "none" || task.SeriesCarry is not null || task.SeriesId is not null || task.GeneratedNextId is not null)
        {
            var choice = new ComboBox { ItemsSource = new[] { "仅这一次", "从这次起", "整个系列" }, SelectedIndex = 0 };
            if (!ConfirmPlannerOptions("编辑重复任务", "将改动应用到", choice, owner)) return;
            scope = choice.SelectedIndex;
        }
        ChangeTask(() => TaskWorkspace.EditSeries(tasks, task, edited, scope), "编辑待办");
    }

    private void OpenReference(string reference)
    {
        try
        {
            bool web = Uri.TryCreate(reference, UriKind.Absolute, out var uri) &&
                uri.Scheme is "http" or "https";
            if (!web && !File.Exists(reference) && !Directory.Exists(reference))
            {
                MessageBox.Show("链接或本地文件不存在，请在编辑窗口检查地址。", "MoChi Todo");
                return;
            }
            Process.Start(new ProcessStartInfo { FileName = reference, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"打开失败：{ex.Message}", "MoChi Todo");
        }
    }

    private void SaveTaskAsTemplate(TodoTask task)
    {
        if (taskTemplates is null) return;
        string? name = NameDialog.Ask(this, "保存为任务模板", task.Text,
            "模板名称", 60);
        if (string.IsNullOrWhiteSpace(name)) return;
        try
        {
            taskTemplates.Change(items => items.Add(new TaskTemplate
            {
                Name = name, Title = task.Text,
                Subtasks = task.Subtasks.Select(item => item.Text).ToList()
            }));
            MessageBox.Show("已保存为任务模板。", "MoChi Todo");
        }
        catch (Exception ex) { MessageBox.Show($"模板保存失败：{ex.Message}", "MoChi Todo"); }
    }

    private void OpenTemplates_Click(object sender, RoutedEventArgs e)
    {
        if (taskTemplates is null) return;
        var dialog = new TaskTemplateDialog(taskTemplates) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.SelectedTemplate is not { } template) return;
        var task = new TodoTask
        {
            Id = Guid.NewGuid(), Text = template.Title, CreatedAt = DateTimeOffset.Now,
            Subtasks = template.Subtasks.Select(item => new TodoSubtask { Text = item }).ToList()
        };
        task.ListName = NewTaskList();
        SetTaskDefaults(task);
        tasks.Insert(0, task);
        if (!SaveAndRefresh()) { tasks.Remove(task); Refresh(); }
    }

    private void InitializeAppMenu()
    {
        AddMenuAction(LibraryMenu, "图片相册", () => OpenMediaLibrary(MediaLibraryPage.ImageHistory));
        AddMenuAction(LibraryMenu, "一言列表", () => OpenMediaLibrary(MediaLibraryPage.QuoteHistory));
        LibraryMenu.Items.Add(new Separator());
        AddMenuAction(LibraryMenu, "图片收藏", () => OpenMediaLibrary(MediaLibraryPage.FavoriteImages));
        AddMenuAction(LibraryMenu, "一言收藏", () => OpenMediaLibrary(MediaLibraryPage.FavoriteQuotes));
        foreach (var page in LibraryMenu.Items.OfType<MenuItem>()) page.IsEnabled = mediaPreferencesAvailable;
        LibraryMenu.Items.Add(new Separator());
        var playlists = new MenuItem { Header = "播放列表…", IsEnabled = imagePlaylists is not null && mediaHistory is not null };
        playlists.Click += OpenImagePlaylist_Click;
        LibraryMenu.Items.Add(playlists);

        AddMenuAction(TaskMenu, "批量添加…", () => BulkInput());
        AddMenuAction(TaskMenu, "操作记录与撤销…", () => OpenHistory(null));
        TaskMenu.Items.Add(new Separator());
        AddMenuAction(TaskMenu, "回收站", () => { filter = "trash"; Refresh(); });
        AddMenuAction(TaskMenu, "归档 30 天前完成的任务", ArchiveOldCompleted);

        AddMenuAction(ListMenu, "新建清单…", AddTaskList);
        AddMenuAction(ListMenu, "管理清单…", ManageLists);
        AddMenuAction(ListMenu, "智能清单…", ManageSmart);
        var librarySetup = new MenuItem { Header = "启用云资料库…", Visibility = Visibility.Collapsed };
        librarySetup.Click += (_, _) => OpenLibrarySetup();
        ListMenu.Items.Add(librarySetup);
        ListMenu.SubmenuOpened += (_, _) => librarySetup.Visibility =
            libraryStatus.StartsWith("云资料库待初始化", StringComparison.Ordinal) ? Visibility.Visible : Visibility.Collapsed;

        AddMenuAction(ViewMenu, "今天与逾期", OpenToday);
        AddMenuAction(ViewMenu, "任务日历…", OpenCalendar);
        AddMenuAction(ViewMenu, "本周回顾…", WeeklyReview);
        ViewMenu.Items.Add(new Separator());
        AddSortMenu(ViewMenu);
        var compact = new MenuItem { Header = "紧凑模式", IsCheckable = true };
        ViewMenu.Items.Add(compact);
        ViewMenu.SubmenuOpened += (_, _) => compact.IsChecked = appSettings?.State.CompactMode == true;
        compact.Click += (_, _) =>
        {
            try
            {
                appSettings?.Change(settings => settings.CompactMode = compact.IsChecked);
                ApplyAppearance();
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "设置保存失败"); }
        };
    }

    private async void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        if (appSettings is null) return;
        bool rememberBefore = appSettings.State.RememberWindowBounds;
        string? playlistBefore = imagePlaylists?.State.ActiveKey;
        bool imageAutoBefore = imagePlaylists?.State.AutoAdvance ?? true;
        int imageIntervalBefore = imagePlaylists?.ActiveIntervalMinutes ?? 30;
        bool quoteAutoBefore = appSettings.State.QuoteAutoUpdate;
        int quoteIntervalBefore = appSettings.State.QuoteIntervalMinutes;
        var dialog = new SettingsDialog(appSettings, imagePlaylists, mediaHistory,
            () => mediaPreferences, ApplyAppearance, Path.GetDirectoryName(dataPath)!, cloudSync, this)
        { Owner = this };
        dialog.ShowDialog();
        if (exitRequested || importing) return;
        _ = CheckDailyBackup();
        _ = CheckCloudScheduleAsync();
        phoneSync?.Changes.Advance();
        if (!composerDateEdited && !composerDateCleared) ResetComposerDate();
        if (!rememberBefore && appSettings.State.RememberWindowBounds) SaveWindowBounds();
        if (imagePlaylists is not null && playlistBefore is not null)
            await ReconcilePlaylistChangesAsync(playlistBefore, imageAutoBefore, imageIntervalBefore);
        if (quoteAutoBefore != appSettings.State.QuoteAutoUpdate ||
            quoteIntervalBefore != appSettings.State.QuoteIntervalMinutes)
        {
            if (appSettings.State.QuoteAutoUpdate)
            {
                nextQuoteRefreshAt = DateTimeOffset.MinValue;
                await CheckMediaUpdatesAsync();
            }
            else nextQuoteRefreshAt = DateTimeOffset.MaxValue;
        }
    }

    private void ArchiveOldCompleted()
    {
        var cutoff = DateTimeOffset.Now.AddDays(-30);
        var old = tasks.Where(task => task.Done && task.ArchivedAt is null && task.TrashedAt is null &&
            task.CompletedAt is { } completed && completed < cutoff).ToList();
        if (old.Count == 0)
        {
            MessageBox.Show("没有超过 30 天的已完成任务。", "MoChi Todo");
            return;
        }
        if (MessageBox.Show($"把 {old.Count} 件已完成任务收进归档？之后仍可恢复。",
            "整理完成任务", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        ChangeTask(() =>
        {
            foreach (var task in old) task.ArchivedAt = DateTimeOffset.Now;
        }, $"已归档 {old.Count} 件任务，可撤销");
    }

    internal void ExportData(Window owner)
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出 MoChi Todo 数据", Filter = "MoChi Todo 数据包|*.zip",
            DefaultExt = ".zip", AddExtension = true,
            FileName = $"MoChi Todo-{DateTime.Today:yyyy-MM-dd}.zip"
        };
        if (dialog.ShowDialog(owner) != true) return;
        try
        {
            DataTransfer.Export(Path.GetDirectoryName(dataPath)!, dialog.FileName);
            MessageBox.Show(owner, $"已导出数据：\n{dialog.FileName}", "MoChi Todo");
        }
        catch (Exception ex) { MessageBox.Show(owner, $"导出失败：{ex.Message}", "MoChi Todo"); }
    }

    private bool previewingImport;
    internal async Task ImportDataAsync(Window owner, string? source = null)
    {
        if (previewingImport || importing || exitRequested) return;
        previewingImport = true;
        try
        {
            await bannerCacheWrite;
            if (backupJob is {} pendingBackup)
            {
                try { await pendingBackup; }
                catch (Exception ex) { BackupError = ex.Message; }
            }
            if (owner.IsVisible && !exitRequested) PreviewAndImport(owner, source);
        }
        finally { previewingImport = false; }
    }

    private void PreviewAndImport(Window owner, string? source)
    {
        var dialog = new OpenFileDialog
        {
            Title = "导入 MoChi Todo 数据", Filter = "MoChi Todo 数据包|*.zip"
        };
        if (source == null && dialog.ShowDialog(owner) != true) return;
        source ??= dialog.FileName;
        DataTransfer.Preview package;
        try { package = DataTransfer.Inspect(source); }
        catch (Exception ex) { MessageBox.Show(owner, ex.Message, "无法预览数据包"); return; }
        var existingIds = tasks.Select(task => task.Id).ToHashSet();
        var additions = package.Tasks.Where(task => !existingIds.Contains(task.Id)).ToList();
        string exported = package.ExportedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "未知";
        var choice = MessageBox.Show(owner,
            $"导出时间　{exported}\n待办　{package.Tasks.Count} 条，其中 {additions.Count} 条为新记录\n" +
            $"收藏　{package.Favorites} 项　　历史图片　{package.MediaEntries} 张\n外观及应用设置　{(package.HasSettings ? "包含" : "未包含")}\n\n" +
            "是：合并新待办，保留本机相同 ID 的记录。\n否：进入完整替换确认。\n取消：返回。",
            "预览 MoChi Todo 数据包", MessageBoxButton.YesNoCancel, MessageBoxImage.Information);
        if (choice == MessageBoxResult.Cancel) return;
        if (choice == MessageBoxResult.Yes)
        {
            if (additions.Count == 0) { MessageBox.Show(owner, "没有新的待办可合并。", "导入完成"); return; }
            if (!AllowMoreFiles(additions.Sum(t => t.Attachments?.Sum(f => f.Data.Length) ?? 0), owner)) return;
            foreach (var task in additions)
            {
                task.Subtasks ??= [];
                task.Note ??= "";
                task.Reference ??= "";
                task.ListName = TaskOrganization.ListName(task.ListName);
                task.Priority = Math.Clamp(task.Priority, 0, 3);
            }
            ChangeTask(() => tasks.AddRange(additions), $"已合并 {additions.Count} 条待办");
            return;
        }
        if (MessageBox.Show(owner, "导入将替换这台电脑当前的 MoChi Todo 待办、收藏、播放列表和历史图片。\n确认后程序会重新启动，已配置的账号云同步将暂停，可在设置中恢复。",
            "确认导入", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        importing = true;
        animeRequestVersion++;
        quoteRequestVersion++;
        bool imported = false;
        try
        {
            string? warning = DataTransfer.Import(Path.GetDirectoryName(dataPath)!, source);
            imported = true;
            if (warning is not null) MessageBox.Show(owner, warning, "导入完成");
            string path = Environment.ProcessPath ??
                Process.GetCurrentProcess().MainModule?.FileName ??
                throw new InvalidOperationException("找不到程序路径");
            ((App)Application.Current).RestartAfterExit(path);
            ExitFromTray();
        }
        catch (Exception ex)
        {
            if (imported)
            {
                MessageBox.Show(owner, $"数据已导入，但自动重启失败。请手动重新打开 MoChi Todo.exe。\n\n{ex.Message}",
                    "MoChi Todo");
                exitRequested = true;
                Close();
            }
            else
            {
                importing = false;
                MessageBox.Show(owner, $"导入失败：{ex.Message}", "MoChi Todo");
            }
        }
    }

    internal bool ImageFeedbackAvailable => mediaPreferencesAvailable;
    internal bool CanUndoImageDislike => mediaPreferencesAvailable && lastDislike?.Anime is not null;
    internal const string NoOtherImages = "列表里没有其他可显示的图片";
    internal const string ImageRefreshFailed = "图片获取失败";
    internal event Action? MediaPreferencesChanged;

    private bool TryChangeMediaPreferences(Action<MediaPreferences> change) =>
        TryChangeMediaPreferences(change, null);

    private bool TryChangeMediaPreferences(Action<MediaPreferences> change, Action? onSaved)
    {
        if (!mediaPreferencesAvailable) return false;
        var next = MediaPreferencesFile.Copy(mediaPreferences);
        change(next);
        string? draft = null;
        try
        {
            draft = MediaPreferencesFile.Stage(mediaPreferencesPath, next);
            File.Move(draft, mediaPreferencesPath, overwrite: true);
        }
        catch (Exception ex)
        {
            ShowMediaSaveError(ex);
            return false;
        }
        finally { if (draft is not null) MediaPreferencesFile.Discard(draft); }
        ApplySavedMediaPreferences(next, onSaved, deferLibrary: false);
        return true;
    }

    private static bool SameAnime(int firstId, string firstTitle, int secondId, string secondTitle) =>
        firstId != 0 && secondId != 0
            ? firstId == secondId
            : string.Equals(firstTitle, secondTitle, StringComparison.OrdinalIgnoreCase);

    internal bool IsBlockedAnime(int mediaId, string title) =>
        mediaPreferences.BlockedAnime.Any(item =>
            SameAnime(item.MediaId, item.Title, mediaId, title));

    private bool IsBlockedImageHash(string hash) => mediaPreferences.BlockedAnime.Any(item =>
        item.MatchesImageHash(hash));

    private bool IsBlockedImage(AnimeCache image) => IsBlockedImage(image.MediaId, image.Title, image.ImageData);

    internal bool IsBlockedImage(int mediaId, string title, byte[]? bytes) =>
        IsBlockedAnime(mediaId, title) ||
        bytes is { Length: > 0 } && mediaPreferences.BlockedAnime.Any(item => item.ImageHash is not null) &&
        IsBlockedImageHash(MediaHistoryStore.ImageHash(bytes));

    private void AddLegacyBlockedImageHashes()
    {
        if (!mediaPreferencesAvailable || mediaHistory is null) return;
        var hashes = new Dictionary<BlockedAnime, string>();
        foreach (var block in mediaPreferences.BlockedAnime.Where(item => item.ImageHash is null))
            if (mediaHistory.FindBlockedImageHash(block) is { } hash)
                hashes.Add(block, hash);
        if (hashes.Count == 0) return;
        TryChangeMediaPreferences(prefs =>
        {
            for (int i = 0; i < prefs.BlockedAnime.Count; i++)
            {
                var block = prefs.BlockedAnime[i];
                if (hashes.TryGetValue(block, out var hash))
                    prefs.BlockedAnime[i] = new BlockedAnime { MediaId = block.MediaId, Title = block.Title, ImageHash = hash };
            }
        });
    }

    internal bool IsFavoriteAnime(int mediaId, string title) =>
        mediaPreferences.FavoriteAnime.Any(item =>
            SameAnime(item.MediaId, item.Title, mediaId, title));

    internal void UpdateMediaButtons()
    {
        AnimeBanner.Focusable = currentAnime is not null;
        var playlistItems = imagePlaylists is not null && mediaHistory is not null
            ? imagePlaylists.Items(mediaHistory, mediaPreferences) : [];
        bool online = imagePlaylists?.State.ActiveKey is null or ImagePlaylistStore.Online;
        int imagePosition = playlistItems.FindIndex(item => item.Id == currentImageHistoryId);
        UpdateBannerSource(imagePosition >= 0 ? playlistItems[imagePosition] : null);
        PrefetchBannerNeighbors(playlistItems, imagePosition);
        PlaylistButton.IsEnabled = imagePlaylists is not null && mediaHistory is not null;
        string playlistName = imagePlaylists?.ActiveName ?? "在线更新";
        PlaylistButton.Content = $"{playlistName} · " +
            $"{(imagePosition < 0 ? 0 : imagePosition + 1)}/{playlistItems.Count} ▾";
        PreviousAnimeButton.IsEnabled = playlistItems.Count > 1 &&
            (!online || imagePosition > 0);
        NextAnimeButton.IsEnabled = playlistItems.Count > 1 &&
            (!online || imagePosition >= 0 && imagePosition < playlistItems.Count - 1);
        LastAnimeButton.IsEnabled = playlistItems.Count > 0 && imagePosition != playlistItems.Count - 1;
        RefreshAnimeButton.IsEnabled = mediaPreferencesAvailable && !animeRefreshRunning &&
            (online || IsWbossPlaylist || playlistItems.Count > 1);
        if (!animeRefreshRunning && ReferenceEquals(RefreshAnimeButton.Content, refreshAnimeGlyph))
            RefreshAnimeButton.ToolTip = online ? "获取新动漫图片" : "随机换一张";
        RefreshQuoteButton.IsEnabled = mediaPreferencesAvailable && !quoteRefreshRunning;
        UpdateFeedbackButtons();
    }

    private void UpdateFeedbackButtons()
    {
        bool pendingBlock = currentAnime is { } shown && PendingImageBlock(shown.MediaId, shown.Title);
        bool canReact = mediaPreferencesAvailable && currentAnime is not null && !ImageFeedbackSaving;
        bool blocked = currentAnime is { } current && IsBlockedImage(current);
        LikeAnimeButton.IsEnabled = currentAnime is not null && CanToggleImageFavorite;
        DislikeAnimeButton.IsEnabled = canReact && !blocked;
        DislikeAnimeButton.ToolTip = pendingBlock ? "正在保存屏蔽…" :
            blocked ? "已屏蔽，正在换图" : "以后不再自动显示这张图片";
        DislikeAnimeHeartPath.Fill = pendingBlock || blocked ? Pink : Brushes.Transparent;
        DislikeAnimeHeartPath.Stroke = pendingBlock || blocked ? Pink : Brush("#8E719F");
        DislikeAnimeCrackPath.Stroke = pendingBlock || blocked ? ThemeManager.OnAccent() : Brush("#D46C9E");
        LikeQuoteButton.IsEnabled = mediaPreferencesAvailable && currentSaying is not null;
        DislikeQuoteButton.IsEnabled = LikeQuoteButton.IsEnabled;
        bool animeLiked = currentAnime is not null && ShownImageFavorite(currentAnime.MediaId, currentAnime.Title);
        bool quoteLiked = currentSaying is not null &&
            mediaPreferences.FavoriteQuotes.Any(item => item.Text == currentSaying.Text);
        LikeAnimeHeartPath.Fill = animeLiked ? Pink : Brushes.Transparent;
        LikeAnimeHeartPath.Stroke = animeLiked ? Pink : Brush("#8E719F");
        LikeQuoteHeartPath.Fill = quoteLiked ? Pink : Brushes.Transparent;
        LikeQuoteHeartPath.Stroke = quoteLiked ? Pink : Brush("#8E719F");
        LikeAnimeButton.ToolTip = animeLiked ? "取消收藏当前图片" : "收藏当前图片";
        LikeQuoteButton.ToolTip = quoteLiked ? "取消收藏当前一言" : "收藏当前一言";
        if (lastDislike is { } recent &&
            !(recent.Anime is { } anime && IsBlockedAnime(anime.MediaId, anime.Title)) &&
            !(recent.Quote is { } quote && mediaPreferences.BlockedQuotes.Contains(quote.Text)))
            lastDislike = null;
        UndoAnimeButton.IsEnabled = CanUndoImageDislike && !ImageFeedbackSaving;
        UndoQuoteButton.Visibility = lastDislike?.Quote is null
            ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void LikeAnime_Click(object sender, RoutedEventArgs e)
    {
        if (currentAnime is not { } anime) return;
        await ToggleImageFavoriteAsync(anime.MediaId, anime.Title, anime.ImageData, anime.SourcePage);
    }

    private void LikeQuote_Click(object sender, RoutedEventArgs e)
    {
        if (currentSaying is not { } quote) return;
        bool alreadyFavorite = mediaPreferences.FavoriteQuotes.Any(item => item.Text == quote.Text);
        TryChangeMediaPreferences(prefs =>
        {
            if (alreadyFavorite)
                prefs.FavoriteQuotes.RemoveAll(item => item.Text == quote.Text);
            else
                prefs.FavoriteQuotes.Insert(0, new QuoteFavorite
                {
                    Text = quote.Text, Source = quote.Source, Author = quote.Author,
                    SavedAt = DateTimeOffset.Now
                });
        });
    }

    private async void DislikeAnime_Click(object sender, RoutedEventArgs e)
    {
        if (currentAnime is { } anime && await TryBlockImageAsync(anime.MediaId, anime.Title, anime.ImageData))
            await RefreshBannerAfterDislikeAsync(anime.MediaId, anime.Title);
    }

    internal Task<bool> TryBlockImageAsync(int mediaId, string title, byte[] bytes)
    {
        string? hash = bytes.Length > 0 ? MediaHistoryStore.ImageHash(bytes) : null;
        if (IsBlockedAnime(mediaId, title) || hash is not null && IsBlockedImageHash(hash)) return Task.FromResult(false);
        var banner = currentAnime is { } anime && SameAnime(anime.MediaId, anime.Title, mediaId, title) ? anime : null;
        var recent = new LastDislike(banner ?? new AnimeCache { MediaId = mediaId, Title = title }, null)
        {
            RestoreBanner = banner is not null,
            BannerImageId = banner is null ? null : currentImageHistoryId
        };
        return SaveImageBlockAsync(new PendingBlock(mediaId, title), prefs =>
            {
                if (!prefs.BlockedAnime.Any(item => SameAnime(item.MediaId, item.Title, mediaId, title) ||
                    hash is not null && item.MatchesImageHash(hash)))
                    prefs.BlockedAnime.Insert(0, new BlockedAnime { MediaId = mediaId, Title = title, ImageHash = hash });
            },
            () => lastDislike = recent);
    }

    internal async Task RefreshBannerAfterDislikeAsync(int mediaId, string title)
    {
        if (currentAnime is { } anime && SameAnime(anime.MediaId, anime.Title, mediaId, title) &&
            !animeRefreshRunning && !animeAutoUpdateRunning)
            await RefreshAnimeAsync(afterDislike: true);
    }

    private async void DislikeQuote_Click(object sender, RoutedEventArgs e)
    {
        if (currentSaying is not { } quote || mediaPreferences.BlockedQuotes.Contains(quote.Text)) return;
        if (!TryChangeMediaPreferences(prefs => prefs.BlockedQuotes.Insert(0, quote.Text),
                () => lastDislike = new LastDislike(null, quote))) return;
        quoteRequestVersion++;
        nextQuoteRefreshAt = DateTimeOffset.MinValue;
        HideQuote();
        UpdateMediaButtons();
        if (!await LoadSayingAsync(true) && nextQuoteRefreshAt <= DateTimeOffset.UtcNow)
            nextQuoteRefreshAt = DateTimeOffset.UtcNow.Add(MediaRetryInterval);
    }

    private async void UndoDislike_Click(object sender, RoutedEventArgs e) => await UndoLastDislikeAsync();

    internal Task UndoImageDislikeAsync() =>
        CanUndoImageDislike && !ImageFeedbackSaving ? UndoLastDislikeAsync() : Task.CompletedTask;

    private async Task UndoLastDislikeAsync()
    {
        if (lastDislike is not { } recent) return;
        bool changed = TryChangeMediaPreferences(prefs =>
        {
            if (recent.Anime is { } anime)
                prefs.BlockedAnime.RemoveAll(item =>
                    SameAnime(item.MediaId, item.Title, anime.MediaId, anime.Title));
            if (recent.Quote is { } quote)
                prefs.BlockedQuotes.RemoveAll(item => item == quote.Text);
        });
        if (!changed) return;
        if (recent.RestoreBanner && recent.Anime is { } image)
        {
            if (!animeRefreshRunning && !animeAutoUpdateRunning || currentAnime is null)
            {
                if (!animeRefreshRunning && !animeAutoUpdateRunning) animeRequestVersion++;
                var old = mediaHistory?.Images.FirstOrDefault(item => item.Id == recent.BannerImageId);
                if (old is null)
                {
                    try
                    {
                        int request = ++localBannerRequest;
                        int edge = BannerDecodeEdge();
                        var bitmap = await Task.Run(() => DecodeBanner(image.ImageData, edge));
                        if (request == localBannerRequest && !exitRequested && !importing)
                        {
                            DisplayAnime(image, bitmap);
                            RecordHistory(history => history.RecordAnime(image));
                        }
                    }
                    catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException) { }
                }
                else await DisplayHistoryImageAsync(old, true);
            }
        }
        if (recent.Quote is { } saying)
        {
            quoteRequestVersion++;
            DisplayQuote(saying);
            RecordHistory(history => history.RecordSaying(saying));
        }
        if (ReferenceEquals(lastDislike, recent)) lastDislike = null;
        UpdateMediaButtons();
    }

    private void OpenMediaLibrary_Click(object sender, RoutedEventArgs e) => OpenMediaLibrary(MediaLibraryPage.ImageHistory);

    private async void OpenMediaLibrary(MediaLibraryPage page)
    {
        if (!mediaPreferencesAvailable) return;
        var dialog = new MediaLibraryDialog(() => mediaPreferences,
            TryChangeMediaPreferences, mediaHistory, page, this) { Owner = this };
        dialog.ShowDialog();
        if (imagePlaylists is { } playlist &&
            playlist.State.ActiveKey != ImagePlaylistStore.Online)
            await ShowCurrentPlaylistImageAsync();
        UpdateMediaButtons();
    }

    private async void OpenImagePlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (imagePlaylists is null || mediaHistory is null) return;
        string before = imagePlaylists.State.ActiveKey;
        bool autoBefore = imagePlaylists.State.AutoAdvance;
        int intervalBefore = imagePlaylists.ActiveIntervalMinutes;
        var dialog = new ImagePlaylistDialog(imagePlaylists, mediaHistory,
            () => mediaPreferences, this, appSettings?.State.CustomImageSources) { Owner = this };
        dialog.ShowDialog();
        await ReconcilePlaylistChangesAsync(before, autoBefore, intervalBefore);
    }

    private async Task ReconcilePlaylistChangesAsync(string before, bool autoBefore,
        int intervalBefore)
    {
        if (imagePlaylists is null) return;
        CaptureLibrary();
        if (before != imagePlaylists.State.ActiveKey)
        {
            localBannerRequest++;
            requestedBannerId = null;
            animeRequestVersion++;
            RefreshAnimeButton.Content = refreshAnimeGlyph;
            if (IsWbossPlaylist)
                await LoadWbossPlaylistAsync(restoreCurrent: true);
            else if (imagePlaylists.State.ActiveKey == ImagePlaylistStore.Online)
            {
                nextAnimeRefreshAt = DateTimeOffset.MinValue;
                await LoadAnimeAsync(restoreCache: true);
                if (!imagePlaylists.State.AutoAdvance)
                    nextAnimeRefreshAt = DateTimeOffset.MaxValue;
            }
            else await ShowCurrentPlaylistImageAsync();
        }
        else if (imagePlaylists.State.ActiveKey != ImagePlaylistStore.Online)
            await ShowCurrentPlaylistImageAsync();
        if (autoBefore != imagePlaylists.State.AutoAdvance ||
            intervalBefore != imagePlaylists.ActiveIntervalMinutes)
            nextAnimeRefreshAt = imagePlaylists.State.AutoAdvance
                ? DateTimeOffset.UtcNow.Add(ImageUpdateInterval) : DateTimeOffset.MaxValue;
        UpdateMediaButtons();
    }

    private async void PreviousAnime_Click(object sender, RoutedEventArgs e) => await MoveImageAsync(-1);
    private async void NextAnime_Click(object sender, RoutedEventArgs e) => await MoveImageAsync(1);
    private async void LastAnime_Click(object sender, RoutedEventArgs e)
    {
        var items = ActiveImages();
        if (items.Count != 0 && items[^1].Id != currentImageHistoryId)
            await DisplayHistoryImageAsync(items[^1], true);
    }

    private List<HistoryImage> ActiveImages() => imagePlaylists is not null && mediaHistory is not null
        ? imagePlaylists.Items(mediaHistory, mediaPreferences) : [];

    private async Task<bool> MoveImageAsync(int direction)
    {
        var items = ActiveImages();
        if (items.Count < 2) return false;
        int current = items.FindIndex(item => item.Id == (requestedBannerId ?? currentImageHistoryId));
        bool online = imagePlaylists?.State.ActiveKey == ImagePlaylistStore.Online;
        int next = online ? current + direction
            : (current + direction + items.Count) % items.Count;
        if (next < 0 || next >= items.Count) return false;
        return await DisplayHistoryImageAsync(items[next], true);
    }

    private async Task<bool> ShowRandomImageAsync()
    {
        var items = ActiveImages();
        Guid? next = imagePlaylists?.NextRandomId(items, currentImageHistoryId);
        var selected = items.FirstOrDefault(item => item.Id == next);
        return selected is not null && await DisplayHistoryImageAsync(selected, true);
    }

    private async Task<bool> ShowCurrentPlaylistImageAsync()
    {
        var items = ActiveImages();
        var selected = items.FirstOrDefault(item => item.Id == imagePlaylists?.State.CurrentImageId);
        if (IsWbossPlaylist && selected is null && await ShowRandomImageAsync()) return true;
        selected ??= items.FirstOrDefault();
        int expected = localBannerRequest + (selected is null ? 0 : 1);
        if ((selected is null || !await DisplayHistoryImageAsync(selected,
                imagePlaylists?.State.CurrentImageId != selected.Id)) && expected == localBannerRequest)
            HideAnime();
        var now = DateTimeOffset.UtcNow;
        var next = now.Add(ImageUpdateInterval);
        if (IsWbossPlaylist && imagePlaylists is { } playlist)
            next = currentAnime is null ? now.Add(MediaRetryInterval)
                : playlist.State.LastImageChangedAt.Add(ImageUpdateInterval);
        nextAnimeRefreshAt = imagePlaylists?.State.AutoAdvance == false
            ? DateTimeOffset.MaxValue : next;
        return currentAnime is not null;
    }

    private async Task<bool> LoadWbossPlaylistAsync(bool restoreCurrent = false)
    {
        if (mediaHistory is null || imagePlaylists is null) return false;
        if (!restoreCurrent && await ShowRandomImageAsync()) return true;
        int version = ++animeRequestVersion;
        await mediaHistory.FetchWbossCoversAsync();
        if (version != animeRequestVersion || !IsWbossPlaylist || importing || exitRequested)
            return false;

        if (!restoreCurrent) return await ShowRandomImageAsync();

        var state = imagePlaylists.State;
        var due = state.LastImageChangedAt.Add(ImageUpdateInterval);
        if (state.AutoAdvance && state.CurrentImageId is not null && due <= DateTimeOffset.UtcNow &&
            await ShowRandomImageAsync()) return true;
        await ShowCurrentPlaylistImageAsync();
        return currentAnime is not null;
    }

    private async Task<bool> DisplayHistoryImageAsync(HistoryImage item, bool remember)
    {
        if (mediaHistory is not { } history) return false;
        int version = ++localBannerRequest;
        requestedBannerId = item.Id;
        string? listKey = imagePlaylists?.State.ActiveKey;
        try
        {
            int edge = BannerDecodeEdge();
            var frame = await (edge == bannerPrefetchKey.Edge && nearbyBannerFrames.TryGetValue(item.Id, out var cached)
                ? cached : ReadBannerAsync(history, item, edge));
            if (version != localBannerRequest || listKey != imagePlaylists?.State.ActiveKey || importing || exitRequested)
                return false;
            if (frame is null) throw new IOException("图片文件未找到或无法解码");
            byte[] bytes = frame.Bytes;
            if (IsBlockedImage(item.MediaId, item.Title, bytes)) return false;
            ShowAnime(bytes, frame.Bitmap, item.Id);
            currentAnime = new AnimeCache
            {
                MediaId = item.MediaId, Title = item.Title, ImageData = bytes,
                UpdatedAt = item.LastShownAt, SourcePage = item.SourcePage,
                CustomCaption = string.IsNullOrWhiteSpace(item.ChineseTitle) ? null : item.ChineseTitle,
                CustomFeed = item.CustomFeed, ArtistKey = item.ArtistKey
            };
            currentImageHistoryId = item.Id;
            SetImageCaption(currentAnime, item.Origin == "local");
            if (item.Origin == "online" && currentAnime.CustomCaption is null) _ = LocalizeAnimeTitleAsync(item.MediaId, item.Title);
            if (remember && item.Origin == WbossCoverSource.Key)
            {
                currentAnime.UpdatedAt = DateTimeOffset.UtcNow;
                RecordHistory(history => history.RecordAnime(currentAnime));
            }
            if (remember) RememberImage(item.Id);
            if (imagePlaylists?.State.ActiveKey != ImagePlaylistStore.Online)
                nextAnimeRefreshAt = imagePlaylists?.State.AutoAdvance == false
                    ? DateTimeOffset.MaxValue : DateTimeOffset.UtcNow.Add(ImageUpdateInterval);
            UpdateMediaButtons();
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"图片读取失败：{ex.Message}", "MoChi Todo",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        finally { if (version == localBannerRequest) requestedBannerId = null; }
    }

    private void RememberImage(Guid id)
    {
        if (imagePlaylists is null) return;
        try { imagePlaylists.SetCurrent(id); }
        catch (Exception ex)
        {
            MessageBox.Show($"播放进度保存失败：{ex.Message}", "MoChi Todo",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void UpdateAnimeRefreshIndicator()
    {
        RefreshAnimeButton.ContentTemplate = animeRefreshRunning || animeAutoUpdateRunning
            ? (DataTemplate)FindResource("AnimeRefreshDots") : null;
    }

    private async void RefreshAnime_Click(object sender, RoutedEventArgs e) => await RefreshAnimeAsync();

    private Task<string?>? currentAnimeRefresh;
    private string? currentAnimeRefreshSource;

    private async Task<string?> RefreshAnimeAsync(string? sourceKey = null, bool afterDislike = false)
    {
        while (currentAnimeRefresh is { IsCompleted: false } pending)
        {
            bool sameSource = string.IsNullOrEmpty(sourceKey) || sourceKey == currentAnimeRefreshSource;
            string? error = await pending;
            if (sameSource) return error;
        }
        currentAnimeRefreshSource = sourceKey;
        return await (currentAnimeRefresh = RefreshAnimeCoreAsync(sourceKey, afterDislike));
    }

    private async Task<string?> RefreshAnimeCoreAsync(string? sourceKey, bool afterDislike)
    {
        animeRefreshRunning = true;
        UpdateAnimeRefreshIndicator();
        RefreshAnimeButton.ToolTip = "正在刷新动漫图片";
        UpdateMediaButtons();
        try
        {
            bool online = imagePlaylists?.State.ActiveKey is null or ImagePlaylistStore.Online;
            bool refreshed = IsWbossPlaylist ? await LoadWbossPlaylistAsync()
                : online ? await LoadAnimeAsync(sourceKey: sourceKey)
                : afterDislike ? await ShowCurrentPlaylistImageAsync() : await ShowRandomImageAsync();
            string? error = refreshed ? null : !online ? NoOtherImages
                : !EnabledImageSources().Any() ? "请至少勾选一个在线图源" : "本次未获取到新图片";
            RefreshAnimeButton.Content = refreshed ? refreshAnimeGlyph : "!";
            RefreshAnimeButton.ToolTip = error ?? (online ? "已获取新动漫图片" : "已换一张图片");
            return error;
        }
        catch
        {
            RefreshAnimeButton.Content = "!";
            RefreshAnimeButton.ToolTip = ImageRefreshFailed;
            return ImageRefreshFailed;
        }
        finally
        {
            HideBlockedAnime();
            if (imagePlaylists?.State.AutoAdvance == false)
                nextAnimeRefreshAt = DateTimeOffset.MaxValue;
            if (nextAnimeRefreshAt <= DateTimeOffset.UtcNow)
                nextAnimeRefreshAt = DateTimeOffset.UtcNow.Add(MediaRetryInterval);
            animeRefreshRunning = false;
            UpdateAnimeRefreshIndicator();
            UpdateMediaButtons();
        }
    }

    private void HideBlockedAnime()
    {
        if (currentAnime is { } image && IsBlockedImage(image))
            HideAnime();
    }

    private async void RefreshQuote_Click(object sender, RoutedEventArgs e)
    {
        if (quoteRefreshRunning) return;
        quoteRefreshRunning = true;
        RefreshQuoteButton.Content = "…";
        RefreshQuoteButton.ToolTip = "正在刷新每日一言";
        UpdateMediaButtons();
        try
        {
            bool refreshed = await LoadSayingAsync(true);
            RefreshQuoteButton.Content = refreshed ? "↻" : "!";
            RefreshQuoteButton.ToolTip = refreshed
                ? "每日一言已刷新" : "一言获取失败，保留原句";
        }
        catch
        {
            RefreshQuoteButton.Content = "!";
            RefreshQuoteButton.ToolTip = "一言获取失败，保留原句";
        }
        finally
        {
            if (nextQuoteRefreshAt <= DateTimeOffset.UtcNow)
                nextQuoteRefreshAt = DateTimeOffset.UtcNow.Add(MediaRetryInterval);
            quoteRefreshRunning = false;
            UpdateMediaButtons();
        }
    }

    private async Task<bool> LoadSayingAsync(bool forceRefresh = false, bool cacheOnly = false)
    {
        int requestVersion = ++quoteRequestVersion;
        string today = DateTime.Now.ToString("yyyy-MM-dd");
        SayingCache? cached = null;
        try
        {
            if (File.Exists(quotePath))
                cached = JsonSerializer.Deserialize<SayingCache>(File.ReadAllText(quotePath));
        }
        catch { /* A damaged quote cache can be replaced by a fresh response. */ }

        bool usableCache = false;
        if (cached is not null && !string.IsNullOrWhiteSpace(cached.Text) &&
            !mediaPreferences.BlockedQuotes.Contains(cached.Text))
        {
            usableCache = true;
            DisplayQuote(cached);
            var updatedAt = CacheUpdatedAt(cached.UpdatedAt, cached.Date, today, quotePath);
            if (!forceRefresh && !string.IsNullOrWhiteSpace(cached.Source) &&
                CacheIsFresh(updatedAt, QuoteUpdateInterval))
            {
                nextQuoteRefreshAt = updatedAt!.Value.Add(QuoteUpdateInterval);
                return true;
            }
        }
        if (cacheOnly) return usableCache;
        string? previous = currentSaying?.Text;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                if (attempt > 0) await Task.Delay(300);
                using var response = await http.GetAsync(
                    "https://uapis.cn/api/v1/saying/random?category=%E5%8A%A8%E7%94%BB");
                response.EnsureSuccessStatusCode();
                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                var root = document.RootElement;
                string? text = GetText(root, "content")?.Trim();
                string? source = GetText(root, "source")?.Trim();
                if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(source)) continue;
                if (mediaPreferences.BlockedQuotes.Contains(text) || text == previous) continue;
                if (requestVersion != quoteRequestVersion) return false;
                var selected = new SayingCache
                {
                    Date = today, Text = text, Source = source,
                    UpdatedAt = DateTimeOffset.UtcNow,
                    Author = GetText(root, "author")?.Trim() ?? "",
                    Uuid = GetText(root, "uuid") ?? ""
                };
                Directory.CreateDirectory(Path.GetDirectoryName(quotePath)!);
                string temp = quotePath + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(selected));
                File.Move(temp, quotePath, true);
                DisplayQuote(selected);
                RecordHistory(history => history.RecordSaying(selected));
                nextQuoteRefreshAt = selected.UpdatedAt.Value.Add(QuoteUpdateInterval);
                return true;
            }
            catch { return false; }
        }
        return false;
    }

    private bool ShouldSkipOnlineAnime(int mediaId, string title) =>
        IsBlockedAnime(mediaId, title) ||
        mediaHistory?.HasShownOnlineAnime(mediaId, title) == true ||
        mediaPreferences.FavoriteAnime.Any(item => SameAnime(item.MediaId, item.Title, mediaId, title)) ||
        (currentAnime is { } current && SameAnime(current.MediaId, current.Title, mediaId, title));

    private static IEnumerable<(string Format, int Page, int? After, int? Before)> AnimeBannerPages()
    {
        (int? After, int? Before, int PageCount)[] eras =
        [
            (null, 20000000, 16),
            (20000000, 20100000, 20),
            (20100000, 20200000, 25),
            (20200000, null, 20)
        ];
        (string Format, int PageCount)[] extraFormats = [("MOVIE", 40), ("OVA", 24), ("ONA", 32)];
        var era = eras[Random.Shared.Next(eras.Length)];
        var extra = extraFormats[Random.Shared.Next(extraFormats.Length)];
        (string Format, int Page, int? After, int? Before)[] pages =
        [
            ("TV", Random.Shared.Next(1, 121), null, null),
            ("TV", Random.Shared.Next(1, era.PageCount + 1), era.After, era.Before),
            (extra.Format, Random.Shared.Next(1, extra.PageCount + 1), null, null)
        ];
        return pages.OrderBy(_ => Random.Shared.Next());
    }

    private IEnumerable<string> EnabledImageSources() =>
        CustomImageFeed.Options(appSettings?.State).Concat(ArtistSourceOptions())
            .Where(source => source.Enabled).Select(source => source.Key);

    private async Task<bool> LoadAnimeAsync(bool restoreCache = false, string? sourceKey = null)
    {
        int requestVersion = ++animeRequestVersion;
        bool IsCurrentRequest() => requestVersion == animeRequestVersion && !importing && !exitRequested &&
            (imagePlaylists?.State.ActiveKey is null or ImagePlaylistStore.Online);

        string today = DateTime.Now.ToString("yyyy-MM-dd");
        if (restoreCache)
        {
            try
            {
                var cached = await Task.Run(() => ReadMediaCache<AnimeCache>(animePath));
                if (cached?.ImageData is { Length: > 0 } && !IsBlockedImage(cached))
                {
                    int local = localBannerRequest;
                    int edge = BannerDecodeEdge();
                    var bitmap = await Task.Run(() => DecodeBanner(cached.ImageData, edge));
                    if (!IsCurrentRequest()) return false;
                    if (local != localBannerRequest || IsBlockedImage(cached)) return currentAnime is not null;
                    DisplayAnime(cached, bitmap);
                    var updatedAt = CacheUpdatedAt(cached.UpdatedAt, cached.Date, today, animePath);
                    if (CacheIsFresh(updatedAt, ImageUpdateInterval))
                    {
                        nextAnimeRefreshAt = updatedAt!.Value.Add(ImageUpdateInterval);
                        return true;
                    }
                }
            }
            catch { /* Keep the current image if the cache is damaged. */ }
        }

        if (mediaHistory is { } historyStore)
            await historyStore.LoadLegacyOnlineImageHashesAsync();

        if (!IsCurrentRequest()) return false;
        if (Studio.Pool>0 && await ConsumePool(sourceKey,IsCurrentRequest)) { FillPool(); return true; }
        if (!IsCurrentRequest()) return false;
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        var token = budget.Token;
        bool accepted = false;
        Task<bool>? selectionCommit = null;
        var sources = new Queue<string>(SourceOrder(sourceKey));
        bool first = true;
        List<Task> pending = [];
        try
        {
            while (!accepted && IsCurrentRequest())
            {
                while (pending.Count < 3 && sources.TryDequeue(out var key))
                {
                    var job = TrySourceAsync(key);
                    pending.Add(job);
                    if (first && sources.Count > 0 && Studio.Weights.Count>0)
                        await Task.WhenAny(job,Task.Delay(650,token));
                    first = false;
                    if(accepted) break;
                }
                if (accepted || pending.Count == 0) break;
                pending.Remove(await Task.WhenAny(pending).WaitAsync(token));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { budget.Cancel(); }
        return selectionCommit is { } committing ? await committing : accepted;

        async Task TrySourceAsync(string key)
        {
            bool Enabled() => !accepted && !token.IsCancellationRequested && IsCurrentRequest() && EnabledImageSources().Contains(key);
            async Task<bool> AcceptAsync(AnimeCache candidate, HistoryImage? artist = null)
            {
                if (!Enabled() || candidate.ImageData.Length == 0) return false;
                int edge = BannerDecodeEdge();
                BitmapSource bitmap;
                try { bitmap = await Task.Run(() => DecodeBanner(candidate.ImageData, edge), token); }
                catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or OperationCanceledException)
                { return false; }
                if (!Enabled()) return false;
                // Reserve the commit before yielding so parallel providers cannot publish another candidate.
                accepted = true;
                bool shown = false;
                try
                {
                    selectionCommit = TryShowOnlineAnimeAsync(candidate, bitmap, artist);
                    return shown = await selectionCommit;
                }
                finally
                {
                    accepted = shown;
                    selectionCommit = null;
                }
            }
            if (!Enabled()) return;
            bool success=false;
            long start=System.Diagnostics.Stopwatch.GetTimestamp();
            await FetchCandidate(key,Enabled,async (candidate,item)=>success=await AcceptAsync(candidate,item),token);
            if (success || Enabled() || (!accepted && token.IsCancellationRequested && IsCurrentRequest()))
                ProviderResult(key,success,start);
        }
    }

    private delegate Task<bool> AcceptPicture(AnimeCache candidate, HistoryImage? artist = null);
    private async Task FetchCandidate(string key,Func<bool> Enabled,AcceptPicture AcceptAsync,CancellationToken token)
    {
            try
            {
                if (imagePlaylists?.IsArtist(key) == true && mediaHistory is { } history)
                {
                    if (key == WbossCoverSource.Key && !history.ArtistImages(key).Any())
                        await history.FetchWbossCoversAsync();
                    var seen = history.Images.Where(item => item.ShownInOnline).Select(item => item.Id).ToHashSet();
                    var items = history.ArtistImages(key).Where(item => !seen.Contains(item.Id) &&
                        item.Id != currentImageHistoryId && !IsBlockedAnime(item.MediaId, item.Title))
                        .OrderBy(_ => Random.Shared.Next()).Take(3);
                    foreach (var item in items)
                    {
                        if (!Enabled()) return;
                        var bytes = await Task.Run(() => history.ReadImage(item), token);
                        if (await AcceptAsync(new AnimeCache
                        {
                            MediaId = item.MediaId, Title = item.Title, ImageData = bytes,
                            SourcePage = item.SourcePage, ArtistKey = key
                        }, item)) return;
                    }
                }
                else if (key == "AniList")
                {
                    await LoadAniListAnimeAsync(Enabled, candidate => AcceptAsync(candidate), token);
                }
                else if (key == PixivImageSource.Key)
                {
                    await foreach (var candidate in PixivImageSource.ReadImages(
                        title => Enabled() && !ShouldSkipOnlineAnime(0, title), token))
                    {
                        if (!Enabled()) break;
                        if (await AcceptAsync(candidate)) return;
                    }
                }
                else if (Enum.TryParse<WebScreenshotSite>(key, out var site) && Enum.IsDefined(site))
                {
                    var candidate = await WebScreenshotSource.FindAsync(site,
                        title => Enabled() && !ShouldSkipOnlineAnime(0, title), token);
                    if (candidate != null) await AcceptAsync(candidate);
                }
                else if (appSettings?.State.CustomImageSources.FirstOrDefault(s => s.Id.ToString("N") == key && s.Enabled) is {} custom)
                {
                    await foreach (var candidate in CustomImageFeed.ReadImages(custom, token))
                    {
                        if (!Enabled() || !appSettings.State.CustomImageSources.Contains(custom)) break;
                        if (await AcceptAsync(candidate)) return;
                    }
                }
            }
            catch (Exception) { /* Continue rotation when one online source is unavailable. */ }
    }

    private async Task LoadAniListAnimeAsync(Func<bool> isCurrentRequest, Func<AnimeCache, Task<bool>> accept, CancellationToken token)
    {
        var attemptedMediaIds = new HashSet<int>();
        foreach (var sample in AnimeBannerPages())
        {
            if (!isCurrentRequest()) return;
            try
            {
                string after = sample.After is int afterDate
                    ? FormattableString.Invariant($", startDate_greater: {afterDate}") : "";
                string before = sample.Before is int beforeDate
                    ? FormattableString.Invariant($", startDate_lesser: {beforeDate}") : "";
                string query = $$"""
                    query AnimeBanners($page: Int!, $format: MediaFormat!) {
                        Page(page: $page, perPage: 25) {
                            media(type: ANIME, format: $format, isAdult: false,
                                sort: POPULARITY_DESC{{after}}{{before}}) {
                                id
                                title { romaji english native }
                                bannerImage
                            }
                        }
                    }
                    """;
                var body = JsonSerializer.Serialize(new
                {
                    query,
                    variables = new { page = sample.Page, format = sample.Format }
                });
                using var response = await imageHttp.PostAsync("https://graphql.anilist.co",
                    new StringContent(body, Encoding.UTF8, "application/json"), token);
                if (!isCurrentRequest()) return;
                response.EnsureSuccessStatusCode();
                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
                var choices = document.RootElement.GetProperty("data").GetProperty("Page").GetProperty("media")
                    .EnumerateArray()
                    .Where(m => m.TryGetProperty("bannerImage", out var image) &&
                        image.ValueKind == JsonValueKind.String &&
                        !attemptedMediaIds.Contains(m.GetProperty("id").GetInt32()) &&
                        !ShouldSkipOnlineAnime(m.GetProperty("id").GetInt32(), GetAnimeTitle(m)))
                    .OrderBy(_ => Random.Shared.Next())
                    .Take(4)
                    .ToList();
                foreach (var anime in choices)
                {
                    if (!isCurrentRequest()) return;
                    int mediaId = anime.GetProperty("id").GetInt32();
                    if (!attemptedMediaIds.Add(mediaId)) continue;
                    string url = anime.GetProperty("bannerImage").GetString()!;
                    if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                        uri.Scheme != Uri.UriSchemeHttps || uri.Host != "s4.anilist.co") continue;
                    byte[] bytes;
                    try { bytes = await imageHttp.GetByteArrayAsync(uri, token); }
                    catch { continue; }
                    if (!isCurrentRequest()) return;
                    if (await accept(new AnimeCache
                    {
                        MediaId = mediaId,
                        Title = GetAnimeTitle(anime),
                        ImageData = bytes
                    })) return;
                }
            }
            catch { return; }
        }
    }

    private async Task<bool> TryShowOnlineAnimeAsync(AnimeCache selected, BitmapSource bitmap, HistoryImage? artist = null)
    {
        byte[] bytes = selected.ImageData;
        if (bytes.Length == 0 || (artist is null
                ? ShouldSkipOnlineAnime(selected.MediaId, selected.Title)
                : IsBlockedAnime(selected.MediaId, selected.Title)) ||
            (currentAnime is { } current && bytes.AsSpan().SequenceEqual(current.ImageData)))
            return false;
        string hash = MediaHistoryStore.ImageHash(bytes);
        if (IsBlockedImageHash(hash) || mediaHistory?.HasShownOnlineImageHash(hash) == true)
            return false;

        selected.Date = DateTime.Now.ToString("yyyy-MM-dd");
        selected.UpdatedAt = DateTimeOffset.UtcNow;
        DisplayAnime(selected, bitmap);
        QueueBannerCache(selected);
        await Dispatcher.Yield(DispatcherPriority.Background);
        if (importing || exitRequested) return true;
        if (artist is null) RecordHistory(history => history.RecordAnime(selected));
        else RecordHistory(history => history.RecordArtistOnline(artist, hash));
        if (ReferenceEquals(currentAnime, selected))
        {
            currentImageHistoryId = artist?.Id ?? mediaHistory?.FindAnime(selected.MediaId, selected.Title)?.Id;
            ApplyCrop();
            if (currentImageHistoryId is { } imageId && imagePlaylists?.State.ActiveKey == ImagePlaylistStore.Online)
                RememberImage(imageId);
            UpdateMediaButtons();
            nextAnimeRefreshAt = selected.UpdatedAt.Value.Add(ImageUpdateInterval);
        }
        return true;
    }

    private static string GetAnimeTitle(JsonElement anime)
    {
        var title = anime.GetProperty("title");
        return GetText(title, "english") ?? GetText(title, "romaji") ??
            GetText(title, "native") ?? "动漫作品";
    }

    private static string? GetText(JsonElement item, string property) =>
        item.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private void ShowAnime(byte[] bytes, BitmapSource image, Guid? imageId)
    {
        bool fade = currentAnime is not null && AnimeImage.Fill is ImageBrush;
        if (bannerGif != null && AnimeImage.Fill is ImageBrush previous)
            previous.BeginAnimation(ImageBrush.ImageSourceProperty, null);
        bannerGif = null;
        AnimeTransitionOverlay.BeginAnimation(OpacityProperty, null);
        AnimeTransitionOverlay.Fill = fade ? AnimeImage.Fill : null;
        AnimeTransitionOverlay.Opacity = fade ? 1 : 0;
        if (AnimeBanner.ContextMenu is { IsOpen: true } menu) menu.IsOpen = false;
        unsavedFrame = new ImageCrop();
        var brush = new ImageBrush(image);
        ApplyCropToBrush(brush, imageId);
        AnimeImage.Fill = brush;
        CatCanvas.Visibility = Visibility.Collapsed;
        int version = ++imageAnimationVersion;
        if (GifPlayback.IsGif(bytes)) _ = PlayBannerGifAsync(bytes, brush);
        if (fade)
        {
            var animation = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
            };
            animation.Completed += (_, _) =>
            {
                if (version != imageAnimationVersion) return;
                AnimeTransitionOverlay.Fill = null;
                AnimeTransitionOverlay.Opacity = 0;
            };
            AnimeTransitionOverlay.BeginAnimation(OpacityProperty, animation);
        }
    }

    private async Task PlayBannerGifAsync(byte[] bytes, ImageBrush brush)
    {
        var animation = await Task.Run(() => GifPlayback.Create(bytes));
        if (!ReferenceEquals(AnimeImage.Fill, brush) || animation == null) return;
        bannerGif = animation;
        if (AnimeImage.IsVisible) brush.BeginAnimation(ImageBrush.ImageSourceProperty, animation);
    }

    private void DisplayAnime(AnimeCache anime, BitmapSource bitmap)
    {
        localBannerRequest++;
        requestedBannerId = null;
        Guid? imageId = mediaHistory?.FindAnime(anime.MediaId, anime.Title)?.Id;
        ShowAnime(anime.ImageData, bitmap, imageId);
        UpdateCatalog();
        currentAnime = anime;
        currentImageHistoryId = imageId;
        SetImageCaption(anime);
        UpdateMediaButtons();
        if (anime.ArtistKey is null && string.IsNullOrEmpty(anime.CustomCaption))
            _ = LocalizeAnimeTitleAsync(anime.MediaId, anime.Title);
    }

    private void SetImageCaption(AnimeCache anime, bool local = false)
    {
        AnimeCreditText.Inlines.Clear();
        AnimeCreditText.Visibility = Visibility.Collapsed;
        void LinkCredit(TextBlock line, string text, Uri page)
        {
            var link = new Hyperlink(new Run(text)) { NavigateUri = page };
            link.SetResourceReference(TextElement.ForegroundProperty, "Theme_A55E87");
            link.Click += (_, _) => OpenReference(page.AbsoluteUri);
            line.Inlines.Add(link);
            line.Visibility = Visibility.Visible;
        }

        if (anime.MediaId < 0 && WbossCoverSource.Find(anime.SourcePage) is { } cover)
        {
            AnimeSourceText.Text = $"《{cover.Title}》";
            LinkCredit(AnimeCreditText, "万老板的货摊", new Uri(cover.SourcePage));
        }
        else if (imagePlaylists?.Artists.FirstOrDefault(artist => artist.Key == anime.ArtistKey) is { } creditedArtist)
        {
            AnimeSourceText.Text = anime.Title;
            if (CustomImageFeed.WebAddress(anime.SourcePage) is { } artistPage)
                LinkCredit(AnimeCreditText, creditedArtist.Name, artistPage);
            else
            {
                AnimeCreditText.Text = creditedArtist.Name;
                AnimeCreditText.Visibility = Visibility.Visible;
            }
        }
        else if (Uri.TryCreate(anime.SourcePage, UriKind.Absolute, out var page) && PixivImageSource.IsWorkPage(page))
        {
            var (title, artist) = PixivImageSource.SplitCredit(
                anime.CustomCaption ?? AnimeDisplayTitle(anime.MediaId, anime.Title), includeSeparator: false);
            AnimeSourceText.Text = title;
            LinkCredit(title.Length > 0 ? AnimeCreditText : AnimeSourceText, artist, page);
        }
        else if (local)
        {
            AnimeSourceText.Text = anime.Title;
            AnimeCreditText.Text = "本地图片";
            AnimeCreditText.Visibility = Visibility.Visible;
        }
        else AnimeSourceText.Text = $"《{anime.CustomCaption ?? AnimeDisplayTitle(anime.MediaId, anime.Title)}》";
        AnimeCaption.Visibility = Visibility.Visible;
    }

    private string AnimeDisplayTitle(int mediaId, string original)
    {
        if (chineseAnimeTitles.TryGetValue(AnimeTitleKey(mediaId, original), out string? title)) return title;
        string? saved = mediaHistory?.FindAnime(mediaId, original)?.ChineseTitle;
        return string.IsNullOrWhiteSpace(saved) ? original : saved;
    }

    private async Task LocalizeAnimeTitleAsync(int mediaId, string original)
    {
        string key = AnimeTitleKey(mediaId, original);
        if (mediaId < 0 || AnimeDisplayTitle(mediaId, original) != original ||
            !resolvingAnimeTitles.Add(key)) return;
        try
        {
            string? title = await AnimeTitleLookup.FindChineseTitleAsync(mediaId, original);
            if (string.IsNullOrWhiteSpace(title)) return;
            chineseAnimeTitles[key] = title;
            try { mediaHistory?.SetChineseTitle(mediaId, original, title); }
            catch { /* Keep the translated title in memory for this session. */ }
            if (currentAnime is { } current && SameAnime(current.MediaId, current.Title, mediaId, original))
                AnimeSourceText.Text = $"《{title}》";
        }
        catch { /* The original title remains available when lookup fails. */ }
        finally { resolvingAnimeTitles.Remove(key); }
    }

    private static string AnimeTitleKey(int mediaId, string title) =>
        mediaId > 0 ? $"id:{mediaId}" : $"title:{title}";

    private void HideAnime()
    {
        localBannerRequest++;
        requestedBannerId = null;
        imageAnimationVersion++;
        AnimeTransitionOverlay.BeginAnimation(OpacityProperty, null);
        AnimeTransitionOverlay.Fill = null;
        AnimeTransitionOverlay.Opacity = 0;
        currentAnime = null;
        currentImageHistoryId = null;
        AnimeImage.Fill = animePlaceholderBrush;
        CatCanvas.Visibility = Visibility.Visible;
        AnimeCaption.Visibility = Visibility.Collapsed;
        UpdateMediaButtons();
    }

    private void DisplayQuote(SayingCache saying)
    {
        currentSaying = saying;
        QuoteText.Inlines.Clear();
        QuoteText.Inlines.Add(new Run(saying.Text));
        QuoteText.Inlines.Add(new Run("  —— " + (string.IsNullOrWhiteSpace(saying.Source)
            ? "出处未记录" : saying.Source))
        {
            FontSize = UiTypography.FromPoints(10.25),
            Foreground = Muted
        });
        QuoteCard.Visibility = Visibility.Visible;
        UpdateMediaButtons();
    }

    private void HideQuote()
    {
        currentSaying = null;
        QuoteText.Inlines.Clear();
        UpdateMediaButtons();
    }
}

public sealed class TodoTask
{
    internal TodoTask WithoutFiles() { var copy = (TodoTask)MemberwiseClone(); copy.Attachments = null; return copy; }
    public Guid Id { get; set; }
    public string Text { get; set; } = "";
    public bool Done { get; set; }
    public DateTimeOffset? CreatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateOnly? PlannedDate { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkPlan? Plan { get; set; }
    public string RepeatKind { get; set; } = "none";
    public int RepeatEveryDays { get; set; } = 1;
    public Guid? GeneratedNextId { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RepeatOptions? Recurrence { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ReminderDecision? ReminderDecision { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<DateTimeOffset>? Postponements { get; set; }
    public List<TodoSubtask> Subtasks { get; set; } = [];
    public DateOnly? FocusDate { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
    public string Note { get; set; } = "";
    public string Reference { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<TaskAttachment>? Attachments { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? SeriesId { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MonthAnchorDay { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public System.Text.Json.Nodes.JsonObject? SeriesCarry { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ListName { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Priority { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? ReminderAt { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? TrashedAt { get; set; }
}

public sealed class TodoSubtask
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Text { get; set; } = "";
    public bool Done { get; set; }
}

public sealed class SayingCache
{
    public string Date { get; set; } = "";
    public DateTimeOffset? UpdatedAt { get; set; }
    public string Text { get; set; } = "";
    public string Source { get; set; } = "";
    public string Author { get; set; } = "";
    public string Uuid { get; set; } = "";
}

public sealed class AnimeCache
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ArtistKey { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImageFeedCredit? CustomFeed { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CustomCaption { get; set; }
    public string Date { get; set; } = "";
    public DateTimeOffset? UpdatedAt { get; set; }
    public int MediaId { get; set; }
    public string Title { get; set; } = "";
    public string SourcePage { get; set; } = "";
    public byte[] ImageData { get; set; } = [];
}

public sealed class MediaPreferences
{
    public List<AnimeFavorite> FavoriteAnime { get; set; } = [];
    public List<QuoteFavorite> FavoriteQuotes { get; set; } = [];
    public List<BlockedAnime> BlockedAnime { get; set; } = [];
    public List<string> BlockedQuotes { get; set; } = [];
}

public sealed class AnimeFavorite
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Asset { get; set; }
    public int MediaId { get; set; }
    public string Title { get; set; } = "";
    public string SourcePage { get; set; } = "";
    public byte[] ImageData { get; set; } = [];
    public DateTimeOffset SavedAt { get; set; }
}

public sealed class QuoteFavorite
{
    public string Text { get; set; } = "";
    public string Source { get; set; } = "";
    public string Author { get; set; } = "";
    public DateTimeOffset SavedAt { get; set; }
}

public sealed class BlockedAnime
{
    public int MediaId { get; set; }
    public string Title { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ImageHash { get; set; }
    internal bool MatchesImageHash(string hash) =>
        string.Equals(ImageHash, hash, StringComparison.OrdinalIgnoreCase);
}

public sealed record LastDislike(AnimeCache? Anime, SayingCache? Quote)
{
    internal bool RestoreBanner { get; init; }
    internal Guid? BannerImageId { get; init; }
}
