using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace MoChiTodo;

public partial class App : Application
{
    private const string QuitEventName = @"Local\MochiTodo_Quit";
    private Mutex? singleInstance;
    private EventWaitHandle? showSignal;
    private EventWaitHandle? quitSignal;
    private Task? showListener;
    private readonly CancellationTokenSource stopCleanup = new();
    private bool ownsMutex;
    private volatile bool stopping;
    private string? restartPath;

    internal void RestartAfterExit(string executable) => restartPath = executable;

    internal static void ApplyInterfaceFont(Application app)
    {
        var family = app.FindResource("MoChiUiFont");
        foreach (var key in new[] { SystemFonts.MessageFontFamilyKey, SystemFonts.MenuFontFamilyKey,
            SystemFonts.StatusFontFamilyKey, SystemFonts.IconFontFamilyKey, SystemFonts.CaptionFontFamilyKey,
            SystemFonts.SmallCaptionFontFamilyKey })
            app.Resources[key] = family;
        app.Resources[SystemFonts.MessageFontSizeKey] = SystemFonts.MessageFontSize + UiTypography.FromPoints(2);
        app.Resources[SystemFonts.MenuFontSizeKey] = SystemFonts.MenuFontSize + UiTypography.FromPoints(2);
        app.Resources[SystemFonts.StatusFontSizeKey] = SystemFonts.StatusFontSize + UiTypography.FromPoints(2);
        app.Resources[SystemFonts.IconFontSizeKey] = SystemFonts.IconFontSize + UiTypography.FromPoints(2);
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (sender is not Window w) return;
            if (w.ReadLocalValue(Window.FontFamilyProperty) == DependencyProperty.UnsetValue)
                w.SetResourceReference(Window.FontFamilyProperty, "MoChiUiFont");
            if (w.ReadLocalValue(Window.FontSizeProperty) == DependencyProperty.UnsetValue)
                w.SetResourceReference(Window.FontSizeProperty, SystemFonts.MessageFontSizeKey);
            if (w.ReadLocalValue(Window.BackgroundProperty) == DependencyProperty.UnsetValue)
                w.SetResourceReference(Window.BackgroundProperty, "Theme_FFFFFF");
            if (w.ReadLocalValue(Window.ForegroundProperty) == DependencyProperty.UnsetValue)
                w.SetResourceReference(Window.ForegroundProperty, "Theme_51465F");
        }));
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (Array.Exists(e.Args, arg => arg == "--quit"))
        {
            if (EventWaitHandle.TryOpenExisting(QuitEventName, out var signal))
            {
                using (signal) signal.Set();
                Shutdown();
            }
            else Shutdown(2);
            return;
        }
        ApplyInterfaceFont(this);
        singleInstance = new Mutex(true, @"Local\MochiTodo", out bool createdNew);
        ownsMutex = createdNew;
        if (!createdNew)
        {
            try
            {
                using var signal = EventWaitHandle.OpenExisting(@"Local\MochiTodo_Show");
                signal.Set();
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                MessageBox.Show("MoChi Todo 已在运行。请单击右下角的托盘图标打开。",
                    "MoChi Todo", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            Shutdown();
            return;
        }

        showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\MochiTodo_Show");
        quitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEventName);
        WindowResizeCursor.Register();
        StartupRegistration.RefreshPathAfterRename();
        ThemeManager.Apply("sakura");
        var background = Array.Exists(e.Args, arg => arg == "--background");
        MainWindow = new MainWindow();
        var window = (MainWindow)MainWindow;
        if (background)
        {
            window.ShowInTaskbar = false;
            window.Opacity = 0;
        }
        window.Show();
        if (background) window.StartHidden();
        var cleanup = new Thread(() =>
        {
            do { ConflictCleanup.Run(StoragePaths.Root, stopCleanup.Token); }
            while (!stopCleanup.Token.WaitHandle.WaitOne(TimeSpan.FromHours(6)));
        }) { IsBackground = true, Name = "MoChi Todo conflict cleanup", Priority = ThreadPriority.BelowNormal };
        cleanup.SetApartmentState(ApartmentState.STA);
        cleanup.Start();
        showListener = Task.Run(() =>
        {
            WaitHandle[] signals = [quitSignal, showSignal];
            while (!stopping)
            {
                int request = WaitHandle.WaitAny(signals);
                if (stopping) break;
                Action handle = request == 0 ? window.ExitFromTray : window.RestoreFromTray;
                Dispatcher.BeginInvoke(handle);
            }
        });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        stopping = true;
        stopCleanup.Cancel();
        showSignal?.Set();
        showListener?.Wait(TimeSpan.FromSeconds(1));
        showSignal?.Dispose();
        quitSignal?.Dispose();
        if (ownsMutex) singleInstance?.ReleaseMutex();
        singleInstance?.Dispose();
        base.OnExit(e);
        if (restartPath is { } executable)
            Process.Start(new ProcessStartInfo { FileName = executable, WorkingDirectory = Path.GetDirectoryName(executable)! });
    }
}
