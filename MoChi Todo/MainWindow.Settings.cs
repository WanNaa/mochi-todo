using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace MoChiTodo;

public partial class MainWindow
{
    private Task? backupJob;
    private bool mediaStartupComplete;
    private bool imageCleanupRunning;
    internal string? BackupError { get; private set; }
    internal string? ImageCleanupError { get; private set; }
    internal string ResolvedDefaultList => NewTaskList(quick: true) ?? "";
    internal Guid? DisplayedImageId => currentImageHistoryId;
    internal bool CanCleanImages => mediaPreferencesAvailable && historyRecordingAvailable &&
        mediaHistory != null && imagePlaylists != null;

    private void InitializeStorageMaintenance()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(10) };
        void CheckMaintenance()
        {
            _ = CheckDailyBackup();
            _ = CheckImageCleanupAsync();
        }
        timer.Tick += (_, _) => CheckMaintenance();
        Loaded += (_, _) => { timer.Start(); CheckMaintenance(); };
        Closed += (_, _) => timer.Stop();
    }

    private bool CanRunImageCleanup => CanCleanImages && !ImageFeedbackSaving && !importing && !previewingImport && !exitRequested;

    private bool ImageCleanupReady => CanRunImageCleanup && mediaStartupComplete &&
        !OwnedWindows.OfType<Window>().Any(w => w.IsVisible);

    private async Task CheckImageCleanupAsync()
    {
        if (appSettings is not { State.ImageCleanupDays: > 0 } settings || !CanRunImageCleanup || imageCleanupRunning)
            return;
        imageCleanupRunning = true;
        var now = DateTimeOffset.UtcNow;
        try
        {
            if (settings.State.NextImageCleanupAt is not { } due)
            {
                settings.Change(s => s.ScheduleImageCleanup(s.ImageCleanupDays, now));
                return;
            }
            // The current image and playlist position can still be restoring at startup.
            if (!settings.State.IsImageCleanupDue(now) || !ImageCleanupReady) return;
            var history = mediaHistory!;
            await history.LoadLegacyOnlineImageHashesAsync();
            if (!ImageCleanupReady || mediaHistory != history || settings.State.NextImageCleanupAt != due) return;
            var eligible = PictureUsageSnapshot.Capture(StoragePaths.Root, history, imagePlaylists!.State,
                mediaPreferences, DisplayedImageId).EligibleIds;
            var result = history.CleanOnlineHistory(eligible);
            if (result.Removed > 0) UpdateMediaButtons();
            ImageCleanupError = result.Failed == 0 ? null : $"还有 {result.Failed} 张历史图片待清理";
            if (result.Failed == 0)
                settings.Change(s => s.ScheduleImageCleanup(s.ImageCleanupDays, DateTimeOffset.UtcNow));
        }
        catch (Exception ex) { ImageCleanupError = ex.Message; }
        finally { imageCleanupRunning = false; }
    }

    internal async Task CheckDailyBackup()
    {
        if (appSettings?.State is not { DailyBackup: true } state || importing || previewingImport || exitRequested) return;
        if (backupJob != null) { try { await backupJob; } catch (Exception ex) { BackupError = ex.Message; } return; }
        int keep = state.BackupVersions;
        backupJob = Task.Run(() => DailyBackups.Update(StoragePaths.Root, keep, DateOnly.FromDateTime(DateTime.Today)));
        try { await backupJob; BackupError = null; }
        catch (Exception ex) { BackupError = ex.Message; }
        finally { backupJob = null; }
    }
}
