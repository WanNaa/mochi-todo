using System;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace MoChiTodo;

public partial class MainWindow
{
    private readonly DispatcherTimer cloudTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(20) };
    private bool exchangeRunning;
    private DateTimeOffset nextCloudRetry;
    private int cloudRetryMinutes = 5;

    private void InitializeCloudSchedule()
    {
        cloudTimer.Tick += async (_, _) => await CheckCloudScheduleAsync();
        Loaded += async (_, _) =>
        {
            cloudTimer.Start();
            await CheckCloudScheduleAsync();
        };
        Closed += (_, _) => cloudTimer.Stop();
    }

    private bool CloudExchangeAvailable => !exitRequested && !importing && !previewingImport &&
        cloudSync is { IsConfigured: true, IsPaused: false, NeedsLogin: false };

    internal void CloudScheduleChanged()
    {
        nextCloudRetry = default;
        cloudRetryMinutes = 5;
        RefreshSyncSummary();
    }

    private async Task CheckCloudScheduleAsync()
    {
        if (appSettings is not { State.CloudSyncMinute: >= 0 } settings || exitRequested || importing || previewingImport)
            return;
        var now = DateTime.Now;
        try
        {
            if (settings.State.NextCloudSyncDate is null)
            {
                settings.Change(state => state.SetCloudSyncTime(state.CloudSyncMinute, now));
                RefreshSyncSummary();
            }
            var schedule = settings.State.NextCloudSyncAt;
            if (!settings.State.IsCloudSyncDue(now) || !CloudExchangeAvailable || cloudSync!.Busy || exchangeRunning ||
                (!settings.State.SyncTasks && !settings.State.SyncLibrary) ||
                ModalBlocksSync || dragAdorner is not null || DateTimeOffset.UtcNow < nextCloudRetry) return;

            bool synced = await SyncCloudAsync();
            if (settings.State.NextCloudSyncAt != schedule || exitRequested || importing) return;
            if (synced)
            {
                settings.Change(state => state.CompleteScheduledCloudSync(DateTime.Now));
                CloudScheduleChanged();
            }
            else
            {
                nextCloudRetry = DateTimeOffset.UtcNow.AddMinutes(cloudRetryMinutes);
                cloudRetryMinutes = Math.Min(60, cloudRetryMinutes * 2);
            }
        }
        catch (Exception ex)
        {
            nextCloudRetry = DateTimeOffset.UtcNow.AddMinutes(cloudRetryMinutes);
            if (cloudSync is { IsConfigured: true } cloud) cloud.Status = "云同步计划保存失败：" + ex.Message;
        }
    }

    private void MarkCloudPending()
    {
        if (exchangeRunning || !CloudExchangeAvailable || cloudSync is not { } cloud) return;
        string pending = appSettings?.State.CloudSyncMinute < 0 ? "等待手动同步" : "等待定时同步";
        if (cloud.Status != pending) cloud.Status = pending;
    }

    private void NotifyCatalogSaved()
    {
        phoneSync?.Changes.Advance();
        MarkCloudPending();
    }
}
