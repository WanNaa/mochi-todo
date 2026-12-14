using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

using System.Text.Json;
using Microsoft.Win32;
namespace MoChiTodo;

internal static class LocalState
{
    private static string PathFor(string kind)=>Path.Combine(StoragePaths.Root,kind+".session");
    public static void Put<T>(string kind,T value)
    {
        string path=PathFor(kind);
        try
        {
            Directory.CreateDirectory(StoragePaths.Root);
            File.WriteAllText(path+".tmp",JsonSerializer.Serialize(value));
            File.Move(path+".tmp",path,true);
        } catch(Exception ex){HealthLog.Note("临时进度",ex);}
    }
    public static T? Get<T>(string kind) where T:class
    {
        try{var path=PathFor(kind);return File.Exists(path)?JsonSerializer.Deserialize<T>(File.ReadAllText(path)):null;}
        catch(Exception ex){HealthLog.Note("恢复进度",ex);return null;}
    }
    public static void Clear(string kind){try{File.Delete(PathFor(kind));}catch(Exception ex){HealthLog.Note("清除进度",ex);}}
}

internal static class HealthLog
{
    internal static readonly System.Diagnostics.Stopwatch Startup=System.Diagnostics.Stopwatch.StartNew();
    internal static long StartupMs;
    private static string FileName=>Path.Combine(StoragePaths.Root,"diagnostics.log");
    internal static string[] Read(){try{return File.Exists(FileName)?File.ReadAllLines(FileName).TakeLast(200).ToArray():[];}catch{return [];}}
    private static readonly object gate=new();
    internal static void Note(string operation,Exception? error=null)
    {
        try
        {
            lock(gate)
            {
                if(!Directory.Exists(StoragePaths.Root))return;
                if(new FileInfo(FileName) is {Exists:true,Length:>131072})File.WriteAllLines(FileName,Read());
                File.AppendAllText(FileName,$"{DateTime.Now:yyyy-MM-dd HH:mm:ss}   {operation}   {error?.GetType().Name}\n");
            }
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
}

public partial class MainWindow
{
    private bool presenting,suspended;
    private DateTime? inactive;
    private Guid focusId;
    private int offsetSeconds;
    private sealed record Running(Guid Run,Guid TaskId,int Elapsed,int Minutes,int Rest);
    private void CheckpointFocus()
    {
        if(focusTarget is {} id && !resting)
            LocalState.Put("focus",new Running(focusId,id,offsetSeconds+(int)clock.Elapsed.TotalSeconds,focusMinutes,restMinutes));
    }
    private void RecoverFocus()
    {
        var r=LocalState.Get<Running>("focus");
        if(r==null || r.Minutes is <1 or >360 || r.Elapsed <0 || r.Elapsed>r.Minutes*60 || Studio.Sessions.Any(x=>x.Run==r.Run)) return;
        var target=tasks.FirstOrDefault(t=>t.Id==r.TaskId);
        if(MessageBox.Show($"上次专注中断，已计时 {StudioClock.Duration(r.Elapsed)}。恢复为暂停状态吗？","恢复专注",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)
        {LocalState.Clear("focus");return;}
        focusTarget=r.TaskId;focusTitle=target?.Text??"自由专注";focusList=target?.ListName??"收件箱";
        focusId=r.Run;offsetSeconds=r.Elapsed;focusMinutes=r.Minutes;restMinutes=r.Rest;clock.Reset();ShowFocus();
    }
    private void SuspendFor(bool pause)
    {
        suspended=pause;
        if(pause && Studio.PauseOnLock && clock.IsRunning){clock.Stop();CheckpointFocus();}
        if(!pause){lastStudioMinute=-1;sceneId=null;}
        PetTick();
    }
    private bool locked,sleeping;
    private void SessionChanged(object sender,SessionSwitchEventArgs e)
    {
        if(e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)
            Dispatcher.InvokeAsync(()=>{locked=e.Reason==SessionSwitchReason.SessionLock; SuspendFor(locked||sleeping);});
    }
    private void PowerChanged(object sender,PowerModeChangedEventArgs e)
    {
        if(e.Mode is PowerModes.Suspend or PowerModes.Resume)
            Dispatcher.InvokeAsync(()=>{sleeping=e.Mode==PowerModes.Suspend;SuspendFor(locked||sleeping);});
    }
    private DateTime nextCheckpoint, nextStats;
    private bool statsDirty;
    private void FlushStats()
    {
        if(!statsDirty || importing || appSettings==null)return;
        statsDirty=false;
        nextStats=DateTime.Now.AddSeconds(30);
        SaveStudio(_=>{});
    }
    private void TickExtras()
    {
        if(exitRequested||importing)return;
        PetTick();
        if(statsDirty && DateTime.Now>=nextStats)FlushStats();
        if(clock.IsRunning && DateTime.Now>=nextCheckpoint){CheckpointFocus();nextCheckpoint=DateTime.Now.AddSeconds(10);}
        if(suspended||!IsVisible||WindowState==WindowState.Minimized)
        {
            inactive??=DateTime.Now;
            if(particles!=null)ShowParticles(0);
            if(DateTime.Now-inactive.Value>TimeSpan.FromSeconds(45))thumbs.Clear();
        }
        else if(inactive!=null){inactive=null;sceneId=null;}
    }
    private void Presentation()
    {
        presenting=!presenting;
        if(presenting){mini?.Hide();focusWindow?.Close();ShowParticles(0);}
        else {if(mini!=null)mini.Show();sceneId=null;ApplyScene();}
        ApplyCompactMode(); PetTick();CheckReminders();
    }
    private void InitializeExtras()
    {
        ApplyWorkdays(); ApplyDesign();
        AddMenuAction(TaskMenu,"今日工作量与智能安排…",TodayPlan);
        AddMenuAction(TaskMenu,"顺延今日任务…",DeferToday);
        AddMenuAction(TaskMenu,"工作日与专注…",()=>WorkOptions());
        var present=new MenuItem{Header="演示模式     Ctrl+Shift+P",IsCheckable=true};
        present.Click+=(_,_)=>Presentation(); ViewMenu.Items.Add(present);
        ViewMenu.SubmenuOpened+=(_,_)=>present.IsChecked=presenting;
        PreviewKeyDown+=(_,e)=>{if(!e.IsRepeat && StudioKeys.Read(e)=="Ctrl+Shift+P"){e.Handled=true;Presentation();}};
        AddMenuAction(ViewMenu,"布局与配色…",()=>Design());
        AddMenuAction(LibraryMenu,"收藏与画师…",()=>PhotoTools(this));
        AddMenuAction(ViewMenu,"诊断与存储…",()=>Diagnostics(this));
        Loaded+=(_,_)=>{
            SystemEvents.DisplaySettingsChanged+=DisplayChanged;SystemEvents.SessionSwitch+=SessionChanged;SystemEvents.PowerModeChanged+=PowerChanged;
            Dispatcher.InvokeAsync(()=>{
                if(exitRequested)return;
                HealthLog.StartupMs=HealthLog.Startup.ElapsedMilliseconds;
                HealthLog.Note("启动 "+HealthLog.StartupMs+" ms");RotatePet(true);RecoverFocus();SampleStorage();
                _=InspectAssets(false);
            },DispatcherPriority.ApplicationIdle);
        };
        Closed+=(_,_)=>{SystemEvents.DisplaySettingsChanged-=DisplayChanged;SystemEvents.SessionSwitch-=SessionChanged;SystemEvents.PowerModeChanged-=PowerChanged;FlushStats(); ThemeManager.Custom=null; HealthLog.Note("退出");};
    }
}
