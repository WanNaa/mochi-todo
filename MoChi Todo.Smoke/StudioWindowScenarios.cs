using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Text.Json;
using MoChiTodo;

// Opt in explicitly. This exercises the real WPF event handlers in the smoke build's own data directory.
internal static class StudioWindowScenarios
{
    public static void Run()
    {
        string root=StoragePaths.Root;
        if (Directory.Exists(root) || Assembly.GetEntryAssembly()?.GetName().Name!="MoChi Todo.Smoke")
            throw new InvalidOperationException("A fresh smoke output directory is required");
        Directory.CreateDirectory(root);
        MainWindow? win=null;
        try
        {
            var s=new AppSettingsStore(root);
            s.Change(x=>{ x.QuickAddHotkey=false;x.CloseToTray=false;x.QuoteAutoUpdate=false;x.QuietHours=true;x.QuietStart=x.QuietEnd=0; });
            var list=new ImagePlaylistStore(root);list.Change(l=>l.AutoAdvance=false);
            var enc=new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(24,16,96,96,PixelFormats.Bgra32,null,new byte[24*16*4],96)));
            using var png=new MemoryStream();enc.Save(png);byte[] pixels=png.ToArray();
            var history=new MediaHistoryStore(root);
            var pic=history.ImportLocalImage("Studio Sample",pixels);
            var task=new TodoTask{Id=Guid.NewGuid(),Text="Studio sample task",PlannedDate=DateOnly.FromDateTime(DateTime.Now),Plan=new WorkPlan(1,new TimeOnly(9,30),DateTimeOffset.Now.AddDays(10),"Local",[7,3,1])};
            void Save<T>(string file,T item)=>File.WriteAllText(Path.Combine(root,file),JsonSerializer.Serialize(item));
            Save("anime.json",new AnimeCache{MediaId=9,Title="demo",ImageData=pixels,UpdatedAt=DateTimeOffset.Now,Date=DateTime.Now.ToString("yyyy-MM-dd")});
            Save("media-preferences.json",new MediaPreferences{FavoriteAnime=[new AnimeFavorite{MediaId=pic.MediaId,Title=pic.Title,ImageData=pixels,SavedAt=DateTimeOffset.Now}]});
            Save("tasks.json",new[]{task});
            win=new MainWindow{ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=-18000,Top=-18000,Opacity=0};
            var main=win;
            object? Invoke(string name,params object?[] args)=>typeof(MainWindow).GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(main,args);
            win.Show();
            if(Environment.GetEnvironmentVariable("MOCHI_PET_SMOKE")=="1")PetScenarios.Run(main);
            void Modal(string name,string title,bool submit,params object?[] args)
            {
                bool found=false;
                var tick=new DispatcherTimer(DispatcherPriority.ApplicationIdle){Interval=TimeSpan.FromMilliseconds(100)};
                tick.Tick+=(_,_)=>{
                    tick.Stop();
                    var dialog=Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w.Title==title);
                    if(dialog==null)throw new Exception("Missing dialog "+name);
                    dialog.UpdateLayout();
                    found=dialog.ActualWidth>=300 && dialog.ActualHeight>100 && dialog.Content!=null;
                    if(submit)dialog.DialogResult=true;else dialog.Close();
                };
                tick.Start();
                Invoke(name,args);
                if(!found)throw new Exception("No layout "+name);
                Console.WriteLine("WPF opened: "+title);
            }
            Modal("Board","任务看板",false,false);
            Modal("Board","每日时间轴",false,true);
            Modal("EditPlan","截止时间与安排",false,task,main);
            Modal("Reports","统计、周报与成就",false);
            Modal("Gallery","照片墙",false,main);
            Modal("Postcard","每日明信片",false);
            Modal("GlobalSearch","全局搜索",false,main);
            Modal("SourceOptions","图源偏好与离线图片",false,main);
            Modal("EditViewerKeys","桌面、主题与快捷键",false,main);
            Modal("StartFocus","专注计时",true,task);
            var focus=Application.Current.Windows.OfType<Window>().Single(w=>w.Title=="专注");
            var watch=(System.Diagnostics.Stopwatch)typeof(MainWindow).GetField("clock",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(main)!;
            if(!watch.IsRunning)throw new Exception("Focus timer did not start");
            System.Threading.Thread.Sleep(1050);
            Invoke("StopFocus",true);
            if(new AppSettingsStore(root).State.Studio.Sessions.Single().Seconds<1)throw new Exception("Time missing");
            Console.WriteLine("WPF timer and completed session persisted");
            var another=new PngBitmapEncoder();
            another.Frames.Add(BitmapFrame.Create(BitmapSource.Create(15,12,96,96,PixelFormats.Bgra32,null,new byte[15*12*4],60)));
            using var content=new MemoryStream();another.Save(content);
            var candidate=new AnimeCache{MediaId=192,Title="pool",ImageData=content.ToArray()};
            var cache=Path.Combine(root,"offline-pool");
            Directory.CreateDirectory(cache);
            string path=Path.Combine(cache,MediaHistoryStore.ImageHash(candidate.ImageData)+".json");
            bool TryPool()
            {
                File.WriteAllText(path,JsonSerializer.Serialize(new{Source="AniList",Image=candidate}));
                var job=(System.Threading.Tasks.Task<bool>)Invoke("ConsumePool","AniList",(Func<bool>)(()=>true))!;
                var frame=new DispatcherFrame();var deadline=DateTime.Now.AddSeconds(4);
                var poll=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(25)};
                poll.Tick+=(_,_)=>{if(job.IsCompleted || DateTime.Now>deadline)frame.Continue=false;};
                poll.Start(); Dispatcher.PushFrame(frame); poll.Stop(); return job.IsCompleted && job.Result;
            }
            main.Studio.Pool=1;main.Studio.Unmetered=true;
            if(!TryPool() || File.Exists(path) || TryPool())throw new Exception("Pool failed to consume or deduplicate");
            main.Studio.Pool=0;
            Console.WriteLine("Offline image consumed once, replay rejected");
        }
        finally{win?.ExitFromTray(); Directory.Delete(root,true);}
    }
}
