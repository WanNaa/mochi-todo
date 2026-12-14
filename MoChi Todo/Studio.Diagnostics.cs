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
using System.IO.Compression;
using System.Security.Cryptography;
namespace MoChiTodo;

public partial class MainWindow
{
    internal static void ReportChanges(string direction,IEnumerable<TodoTask> before,IEnumerable<TodoTask> after,int conflicts)
    {
        var old=before.ToDictionary(x=>x.Id);var now=after.ToDictionary(x=>x.Id);
        int added=0,changed=0,deleted=0;
        foreach(var id in old.Keys.Union(now.Keys))
        {
            if(!old.TryGetValue(id,out var a))added++;
            else if(!now.TryGetValue(id,out var b)|| (b.TrashedAt!=null && a.TrashedAt==null))deleted++;
            else if(JsonSerializer.Serialize(a)!=JsonSerializer.Serialize(b))changed++;
            else continue;
            HealthLog.Note($"{direction}  {(a==null?"新增":!now.ContainsKey(id)||now[id].TrashedAt!=null?"移除":"修改")}  {id:N}");
        }
        HealthLog.Note($"{direction}   新增 {added}  修改 {changed}  移除 {deleted}  冲突 {conflicts}");
    }
    private static void ReportShelf(string direction, IEnumerable<ShelfRow> rows, Func<string,bool> exists)
    {
        foreach(var row in rows)
        {
            string type=row.Key.Split('/')[0] switch {"image"=>"图片","list"=>"播放列表","smart"=>"智能清单","quote"=>"一言",_=>"资料"};
            string action=row.Value==null?"移除":exists(row.Key)?"修改":"新增";
            HealthLog.Note($"{direction}  {action}{type}  {HashKey(row.Key)[..32]}");
        }
    }
    private bool CompareImport(Window owner,string path,DataTransfer.Preview preview)
    {
        try
        {
            var text=new List<string>{"完整替换的变化"};
            var current=tasks.ToDictionary(x=>x.Id); var incoming=preview.Tasks.ToDictionary(x=>x.Id);
            foreach(var id in current.Keys.Union(incoming.Keys))
            {
                if(!current.TryGetValue(id,out var local))text.Add("新增    "+incoming[id].Text);
                else if(!incoming.TryGetValue(id,out var remote))text.Add("移除    "+local.Text);
                else if(JsonSerializer.Serialize(local)!=JsonSerializer.Serialize(remote))text.Add("更新    "+remote.Text);
            }
            if(text.Count==1)text.Add("待办无变化");
            using var zip=ZipFile.OpenRead(path);
            var old=DataTransfer.IncludedPaths(StoragePaths.Root).Where(x=>x.StartsWith("history-images/")).ToHashSet();
            var next=zip.Entries.Where(x=>x.FullName.StartsWith("history-images/")).Select(x=>x.FullName).ToHashSet();
            var added=next.Except(old).ToArray();var removed=old.Except(next).ToArray();
            text.Add($"图片文件    新增 {added.Length}    移除 {removed.Length}");
            if(zip.GetEntry("app-settings.json") is {Length:<10000000} settings)
            {
                using var stream=settings.Open();
                if(JsonSerializer.Deserialize<AppSettings>(stream) is {} value)
                {
                    var changed=typeof(AppSettings).GetProperties().Where(p=>p.CanWrite && JsonSerializer.Serialize(p.GetValue(value))!=JsonSerializer.Serialize(p.GetValue(appSettings?.State))).Select(p=>p.Name);
                    text.Add("变化的设置    "+string.Join("、",changed.DefaultIfEmpty("无")));
                }
            }
            else text.Add("设置    未提供可比较的设置");
            if(zip.GetEntry("media-history.json") is {Length:<40000000} history)
            {
                using var stream=history.Open();using var entries=JsonDocument.Parse(stream);
                if(entries.RootElement.TryGetProperty("Images",out var images))
                {
                    var ids=new Dictionary<Guid,string>();
                    foreach(var image in images.EnumerateArray())
                        if(image.TryGetProperty("Id",out var id)&&id.TryGetGuid(out var key))ids[key]=image.GetProperty("Title").GetString()??"";
                    var oldIds=(mediaHistory?.Images??[]).ToDictionary(x=>x.Id,x=>x.DisplayTitle);
                    text.AddRange(ids.Keys.Except(oldIds.Keys).Select(k=>"图片新增    "+ids[k]));
                    text.AddRange(oldIds.Keys.Except(ids.Keys).Select(k=>"图片移除    "+oldIds[k]));
                }
            }
            var panel=new StackPanel();panel.Children.Add(new TextBox{IsReadOnly=true,Text=string.Join("\n",text),MaxHeight=370,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,TextWrapping=TextWrapping.Wrap});
            return Form("恢复预览",panel,owner);
        }
        catch(Exception ex){MessageBox.Show(owner,ex.Message,"无法比较数据包");return false;}
    }

    private static string AssetDir=>Path.Combine(StoragePaths.Root,PictureCatalog.Assets);
    private static long FreeBytes()
    {
        try{return new DriveInfo(Path.GetPathRoot(StoragePaths.Root)!).AvailableFreeSpace;}catch{return long.MaxValue;}
    }
    private bool lowSpaceNotified;
    private bool LowSpace()
    {
        bool low=FreeBytes()<1024L*1024*1024;
        if(low && !lowSpaceNotified && !presenting && appSettings?.State.IsQuiet(DateTime.Now)==false)
        {
            lowSpaceNotified=true;NotifyStudio("磁盘空间不足 1 GiB","预取已暂停，可在设置中清理未收藏的历史图片。");
        }
        if(!low)lowSpaceNotified=false;
        return low;
    }
    private sealed record Occupied(DateOnly Date,long History,long Favorites,long Pool);
    private List<Occupied> samples=LocalState.Get<List<Occupied>>("usage")??[];
    private DateOnly? sampledDay;
    private async void SampleStorage()
    {
        if(sampledDay==TodayDate || importing)return;
        sampledDay=TodayDate;
        try
        {
            long Size(string dir)=>Directory.Exists(dir)?new DirectoryInfo(dir).EnumerateFiles("*",new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=true}).Sum(x=>x.Length):0;
            var value=await Task.Run(()=>new Occupied(TodayDate,Size(MediaHistoryStore.GetImageDirectory(StoragePaths.Root)),Size(AssetDir),Size(PoolFolder)));
            if(importing || exitRequested)return;
            samples=samples.Where(x=>x.Date<value.Date && x.Date>=value.Date.AddDays(-31)).Append(value).ToList();
            LocalState.Put("usage",samples);
        }catch(Exception ex){HealthLog.Note("存储统计",ex);}
    }
    private static string FileHash(string path)
    {
        using var f=File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(f));
    }
    private readonly System.Threading.SemaphoreSlim checking=new(1);
    private async Task<string> InspectAssets(bool deep)
    {
        await checking.WaitAsync();
        try
        {
            if(!mediaPreferencesAvailable || mediaHistory==null)return "收藏或历史索引不可用";
            var store=mediaHistory;
            var refs=mediaPreferences.FavoriteAnime.Select(x=>(x.Asset,x.Title,History:store.FindAnime(x.MediaId,x.Title))).ToArray();
            var indexed=deep?store.Images.Where(x=>x.Origin!=WbossCoverSource.Key).Select(x=>(x.DisplayTitle,Path:Path.Combine(StoragePaths.Root,store.CatalogPath(x)))).ToArray():[];
            var result=await Task.Run(()=>{
                int bad=0,fixedCount=0,duplicate=0,missing=0;
                var issues=new List<string>();
                var copies=Path.Combine(MediaHistoryStore.GetImageDirectory(StoragePaths.Root),MediaHistoryStore.FavoriteImageFolder);
                var keep=new HashSet<string>();
                foreach(var f in refs)
                {
                    if(importing||exitRequested)return "检查已停止";
                    if (f.Asset==null && f.History!=null && store.HasImageFile(f.History))continue;
                    if(f.Asset==null || !PictureCatalog.ValidAsset(f.Asset)){bad++;issues.Add("索引无效  "+f.Title);continue;}
                    if(!keep.Add(f.Asset))duplicate++;
                    string file=Path.Combine(AssetDir,f.Asset);
                    try
                    {
                        if(File.Exists(file)&&(!deep||FileHash(file)==f.Asset[..64]))continue;
                        var files=Directory.Exists(copies)?Directory.EnumerateFiles(copies,"fav-*-"+f.Asset[..64]+".*"):Enumerable.Empty<string>();
                        if(f.History!=null)files=files.Prepend(Path.Combine(StoragePaths.Root,store.CatalogPath(f.History)));
                        string? match=files.FirstOrDefault(x=>File.Exists(x)&&FileHash(x)==f.Asset[..64]);
                        if(match!=null && !importing && !exitRequested)
                        {
                            Directory.CreateDirectory(AssetDir);
                            string draft=file+"."+Guid.NewGuid().ToString("N");
                            try
                            {
                                File.Copy(match,draft);
                                if(FileHash(draft)!=f.Asset[..64]||importing)throw new IOException();
                                File.Move(draft,file,true);fixedCount++;continue;
                            }
                            finally{MediaPreferencesFile.Discard(draft);}
                        }
                    }catch(Exception ex){HealthLog.Note("校验素材",ex);}
                    bad++;issues.Add("收藏素材不可用  "+f.Title);
                }
                var hashes=new HashSet<string>();
                foreach(var item in indexed)
                {
                    if(exitRequested||importing)return "检查已停止";
                    try
                    {
                        if(!File.Exists(item.Path)){missing++;issues.Add("历史文件缺失  "+item.DisplayTitle);continue;}
                        if(!hashes.Add(FileHash(item.Path)))duplicate++;
                        using var input=File.OpenRead(item.Path);
                        _=BitmapDecoder.Create(input,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None).Frames[0].PixelWidth;
                    }catch(Exception){bad++;issues.Add("文件读取失败  "+item.DisplayTitle);}
                }
                int spare=Directory.Exists(AssetDir)?Directory.EnumerateFiles(AssetDir,"*.img").Count(x=>!keep.Contains(Path.GetFileName(x))):0;
                return $"收藏 {refs.Length}    复原 {fixedCount}    异常 {bad}    历史缺失 {missing}\n重复内容 {duplicate}    未引用素材 {spare}\n"+string.Join("\n",issues.Take(80));
            });
            if(deep)UpdateCatalog();
            return result;
        }catch(Exception ex){HealthLog.Note("资料库检查",ex);return "部分目录不可访问，未完成检查。";}
        finally{checking.Release();}
    }
    internal void Diagnostics(Window owner)
    {
        var body=new StackPanel{Margin=new Thickness(16)};
        var win=ToolWindow("诊断与存储",Scroll(body),640);win.Owner=owner;
        var version=typeof(MainWindow).Assembly.GetName().Version;
        var syncStatus=cloudSync?.LastSync is {} receipt?$"{receipt.At.LocalDateTime:MM-dd HH:mm}  共 {receipt.RemoteCount} 项":"暂无成功记录";
        var summary=Line($"MoChi Todo  {version}    启动 {HealthLog.StartupMs} ms\n进程私有内存 {System.Diagnostics.Process.GetCurrentProcess().PrivateMemorySize64/1048576d:F1} MiB    缩略图缓存 {thumbs.Count} 张\n磁盘可用 {FreeBytes()/1073741824d:F1} GiB    云同步 {syncStatus}");
        body.Children.Add(summary);
        var result=Line("检查时仅使用哈希一致的本地文件修复收藏。");
        var inspect=ToolButton("检查资料库并修复",()=>{});
        inspect.Click+=async (_,_)=>{inspect.IsEnabled=false;result.Text="检查中…";result.Text=await InspectAssets(true);inspect.IsEnabled=true;};
        body.Children.Add(Bar(inspect,ToolButton("释放缩略图缓存",()=>{thumbs.Clear();result.Text="已清空缩略图缓存";})));body.Children.Add(result);
        body.Children.Add(Line("图片存储趋势",17));
        var trend=Line("");
        void ShowDays(int days)=>trend.Text="日期         历史目录     收藏素材     离线池（MiB）\n"+string.Join("\n",samples.Where(x=>x.Date>=TodayDate.AddDays(1-days)).Select(x=>$"{x.Date:MM-dd}         {x.History/1048576d:F1}          {x.Favorites/1048576d:F1}          {x.Pool/1048576d:F1}"));
        body.Children.Add(Bar(ToolButton("近 7 天",()=>ShowDays(7)),ToolButton("近 30 天",()=>ShowDays(30))));body.Children.Add(trend);ShowDays(7);
        var log=new TextBox{IsReadOnly=true,VerticalContentAlignment=VerticalAlignment.Top,Height=195,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        void Logs(bool sync)
        {
            var lines=HealthLog.Read().Reverse().Where(x=>!sync || x.Contains("同步")||x.Contains("云")||x.Contains("局域网"));
            var names=tasks.DistinctBy(t=>t.Id).ToDictionary(t=>t.Id.ToString("N"),t=>t.Text);
            if(shelf!=null)
                foreach(string kind in new[]{"image","quote","list","smart"})
                    foreach(var entry in shelf.Items(kind))
                    {
                        var obj=entry.Value;
                        string? title=(obj?["Display"]??obj?["Name"]??obj?["Title"]??obj?["Text"])?.ToString();
                        if(!string.IsNullOrWhiteSpace(title))names[HashKey(entry.Key)[..32]]=title;
                    }
            log.Text=string.Join("\n",lines.Select(x=>x.TrimEnd()).Select(x=>{
                string key=x.Split(' ').Last();
                if(!Guid.TryParseExact(key,"N",out _))return x;
                return x[..^32]+(presenting?"已隐藏":names.GetValueOrDefault(key,"#"+key[..8]));
            }));
        }
        Logs(false);
        body.Children.Add(Bar(ToolButton("同步记录",()=>Logs(true)),ToolButton("全部记录",()=>Logs(false)),ToolButton("导出脱敏日志",()=>{
            var pick=new Microsoft.Win32.SaveFileDialog{FileName="MoChi-diagnostics.txt",Filter="文本|*.txt"};
            if(pick.ShowDialog(win)!=true)return;
            try{
                var safe=HealthLog.Read().Select(x=>System.Text.RegularExpressions.Regex.Replace(x,@"[0-9a-fA-F]{32}","***"));
                File.WriteAllLines(pick.FileName,safe.Prepend($"MoChi Todo {version}   {HealthLog.StartupMs} ms"));
            }catch(Exception ex){MessageBox.Show(win,ex.Message);}
        })));
        body.Children.Add(log);win.ShowDialog();
    }
}
