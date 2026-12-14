using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace MoChiTodo;

public sealed class AppSettings
{
    public StudioOptions Studio { get; set; } = new();
    internal static readonly IReadOnlyList<int> InterfaceScaleOptions = [70, 80, 90, 100, 110, 120, 130];
    internal const int MinBannerHeight = 80, MaxBannerHeight = 600, DefaultBannerHeight = 235;
    internal const int DefaultImageCleanupDays = 7, MaxImageCleanupDays = 365;
    internal const int DefaultCloudSyncMinute = 12 * 60;
    internal static readonly IReadOnlyList<int> BannerHeightPresets =
        [MinBannerHeight, 120, 160, 195, DefaultBannerHeight, 275, 320, 360, 420, 480, MaxBannerHeight];

    public bool CloseToTray { get; set; } = true;
    public bool AlwaysOnTop { get; set; }
    public bool RememberWindowBounds { get; set; }
    public WindowBounds? WindowBounds { get; set; }
    public string DefaultTaskView { get; set; } = "focus";
    public bool QuoteAutoUpdate { get; set; } = true;
    public int QuoteIntervalMinutes { get; set; } = 30;
    public int WindowOpacityPercent { get; set; } = 100;
    public int InterfaceScalePercent { get; set; } = 100;
    public int BannerHeight { get; set; } = DefaultBannerHeight;
    public string ThemeKey { get; set; } = "sakura";
    public bool CompactMode { get; set; }
    public bool QuickAddHotkey { get; set; } = true;
    public string TaskSort { get; set; } = "manual";
    public List<string> FolderMarks { get; set; } = [];
    public List<string> TaskLists { get; set; } = [];

    public bool DailyBackup { get; set; }
    public int BackupVersions { get; set; } = 7;
    public int ImageCleanupDays { get; set; } = DefaultImageCleanupDays;
    public DateTimeOffset? NextImageCleanupAt { get; set; }
    public bool QuietHours { get; set; }
    public int QuietStart { get; set; } = 22 * 60;
    public int QuietEnd { get; set; } = 8 * 60;
    public bool ReminderSound { get; set; } = true;
    public bool ShowReminderText { get; set; } = true;
    public string DefaultTaskList { get; set; } = "";
    public string DefaultDate { get; set; } = "none";
    public bool DefaultReminder { get; set; }
    public int DefaultReminderMinute { get; set; } = 9 * 60;
    public string CardTime { get; set; } = "full";
    public string Brightness { get; set; } = "light";
    public uint HotkeyModifiers { get; set; } = 3;
    public uint HotkeyCode { get; set; } = 32;
    public List<string> DisabledSources { get; set; } = [];
    public List<string> EnabledArtistSources { get; set; } = [];
    public List<CustomImageSource> CustomImageSources { get; set; } = [];
    public bool SyncTasks { get; set; } = true;
    public bool SyncLibrary { get; set; } = true;
    public int CloudSyncMinute { get; set; } = DefaultCloudSyncMinute;
    public DateOnly? NextCloudSyncDate { get; set; }

    internal DateTime? NextCloudSyncAt => CloudSyncMinute < 0 || NextCloudSyncDate is not { } day
        ? null : day.ToDateTime(TimeOnly.MinValue).AddMinutes(CloudSyncMinute);

    internal bool IsCloudSyncDue(DateTime now) => NextCloudSyncAt <= now;

    internal void SetCloudSyncTime(int minute, DateTime now)
    {
        CloudSyncMinute = minute;
        var today = DateOnly.FromDateTime(now);
        NextCloudSyncDate = minute < 0 ? null : now.Hour * 60 + now.Minute <= minute ? today : today.AddDays(1);
    }

    internal void CompleteScheduledCloudSync(DateTime now) =>
        NextCloudSyncDate = DateOnly.FromDateTime(now).AddDays(1);

    internal void ScheduleImageCleanup(int days, DateTimeOffset now)
    {
        ImageCleanupDays = days;
        NextImageCleanupAt = days == 0 ? null : now.AddDays(days);
    }

    internal bool IsImageCleanupDue(DateTimeOffset now) =>
        ImageCleanupDays > 0 && NextImageCleanupAt <= now;

    public bool IsQuiet(DateTime now)
    {
        int minute = now.Hour * 60 + now.Minute;
        return QuietHours && (QuietStart < QuietEnd ? minute >= QuietStart && minute < QuietEnd :
            minute >= QuietStart || minute < QuietEnd);
    }

    public void ApplyTaskDefaults(TodoTask task, DateOnly today, bool applyDate = true)
    {
        if (applyDate && task.PlannedDate == null)
            task.PlannedDate = DefaultDate switch { "today" => today, "tomorrow" => today.AddDays(1), _ => null };
        if (DefaultReminder && task.ReminderAt == null && task.PlannedDate is {} date)
        {
            var wall = date.ToDateTime(TimeOnly.MinValue).AddMinutes(DefaultReminderMinute);
            while (TimeZoneInfo.Local.IsInvalidTime(wall)) wall = wall.AddMinutes(1);
            task.ReminderAt = new DateTimeOffset(wall, TimeZoneInfo.Local.GetUtcOffset(wall));
        }
    }

    public void Normalize()
    {
        Studio??=new();
        Studio.Normalize();
        if (DefaultDate is not ("none" or "today" or "tomorrow")) DefaultDate = "none";
        if (CardTime is not ("full" or "short" or "hide")) CardTime = "full";
        if (Brightness is not ("light" or "dark" or "system")) Brightness = "light";
        if (BackupVersions is not (3 or 7 or 14 or 30)) BackupVersions = 7;
        if (ImageCleanupDays is < 0 or > MaxImageCleanupDays)
            (ImageCleanupDays, NextImageCleanupAt) = (DefaultImageCleanupDays, null);
        if (ImageCleanupDays == 0) NextImageCleanupAt = null;
        if (CloudSyncMinute is < -1 or > 1439)
            (CloudSyncMinute, NextCloudSyncDate) = (DefaultCloudSyncMinute, null);
        if (CloudSyncMinute < 0) NextCloudSyncDate = null;
        if (QuietStart is < 0 or > 1439) QuietStart = 1320;
        if (QuietEnd is < 0 or > 1439) QuietEnd = 480;
        if (DefaultReminderMinute is < 0 or > 1439) DefaultReminderMinute = 540;
        if (HotkeyModifiers is 0 or > 15 || HotkeyCode is 0 or > 254) (HotkeyModifiers, HotkeyCode) = (3, 32);
        DefaultTaskList = TaskOrganization.ListName(DefaultTaskList) ?? "";
        DisabledSources ??= [];
        EnabledArtistSources ??= [];
        CustomImageSources = (CustomImageSources ?? []).Where(s => s != null && s.Id != Guid.Empty &&
            !string.IsNullOrWhiteSpace(s.Name) && CustomImageFeed.WebAddress(s.Address) != null)
            .DistinctBy(s => s.Id).ToList();
        if (QuoteIntervalMinutes is not (30 or 60 or 120 or 240 or 480)) QuoteIntervalMinutes = 30;
        if (WindowOpacityPercent is < 50 or > 100 || WindowOpacityPercent % 5 != 0)
            WindowOpacityPercent = 100;
        if (!InterfaceScaleOptions.Contains(InterfaceScalePercent)) InterfaceScalePercent = 100;
        if (DefaultTaskView is not ("all" or "pending" or "focus" or "agenda")) DefaultTaskView = "focus";
        if (BannerHeight is < MinBannerHeight or > MaxBannerHeight) BannerHeight = DefaultBannerHeight;
        if (!ThemeManager.IsKnown(ThemeKey)) ThemeKey = "sakura";
        TaskLists = (TaskLists ?? []).Select(TaskOrganization.ListName).OfType<string>()
            .Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
        if (WindowBounds is { } bounds && !bounds.HasValidSize()) WindowBounds = null;
    }
}

public sealed class WindowBounds
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }

    public bool HasValidSize() =>
        double.IsFinite(Left) && double.IsFinite(Top) &&
        double.IsFinite(Width) && double.IsFinite(Height) &&
        Width is >= 400 and <= 6000 && Height is >= 400 and <= 4000;

    public bool IsVisibleOn(double screenLeft, double screenTop,
        double screenWidth, double screenHeight, double minWidth, double minHeight)
    {
        if (!HasValidSize() || Width < minWidth || Height < minHeight ||
            screenWidth <= 0 || screenHeight <= 0) return false;
        double visibleWidth = Math.Min(Left + Width, screenLeft + screenWidth) -
            Math.Max(Left, screenLeft);
        double visibleHeight = Math.Min(Top + Height, screenTop + screenHeight) -
            Math.Max(Top, screenTop);
        return visibleWidth >= 100 && visibleHeight >= 80 &&
            Top >= screenTop - 15 && Top <= screenTop + screenHeight - 50;
    }
}

public sealed class AppSettingsStore
{
    private readonly string path;
    public AppSettings State { get; private set; }

    public AppSettingsStore(string? storageRoot = null)
    {
        string root = storageRoot ?? StoragePaths.Root;
        path = Path.Combine(root, "app-settings.json");
        State = File.Exists(path)
            ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path))
                ?? throw new InvalidDataException("设置数据为空")
            : new AppSettings();
        State.Normalize();
    }

    public void Change(Action<AppSettings> change)
    {
        string previous = JsonSerializer.Serialize(State);
        change(State);
        State.Normalize();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(State));
                File.Move(temp, path, true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        catch
        {
            State = JsonSerializer.Deserialize<AppSettings>(previous)!;
            throw;
        }
    }
}

public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "MochiTodo";

    internal static void RefreshPathAfterRename()
    {
        string? path = Environment.ProcessPath;
        if (!string.Equals(Path.GetFileName(path), "MoChi Todo.exe", StringComparison.OrdinalIgnoreCase)) return;
        string oldPath = Path.Combine(Path.GetDirectoryName(path!)!, "MochiTodo.exe");
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue(ValueName) is string command &&
                string.Equals(command, $"\"{oldPath}\" --background", StringComparison.OrdinalIgnoreCase))
                key.SetValue(ValueName, $"\"{path}\" --background", RegistryValueKind.String);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            System.Diagnostics.Trace.TraceWarning("无法更新开机启动路径：{0}", ex.Message);
        }
    }

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string value && !string.IsNullOrWhiteSpace(value);
    }

    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
            ?? throw new InvalidOperationException("无法打开 Windows 开机启动设置");
        if (!enabled)
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }
        string path = Environment.ProcessPath ?? throw new InvalidOperationException("找不到程序路径");
        if (!string.Equals(Path.GetFileName(path), "MoChi Todo.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请从安装目录运行 MoChi Todo.exe 后再设置开机启动");
        key.SetValue(ValueName, $"\"{path}\" --background", RegistryValueKind.String);
    }
}
