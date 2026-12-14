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

namespace MoChiTodo;

public partial class MainWindow
{
    internal bool ViewerForm(string title,Panel panel,Window owner)=>Form(title,panel,owner);
    internal string PictureArtist(HistoryImage item)
    {
        var name=ArtistName(item);
        if(name.Length>0)return name.Trim();
        if(item.Origin==WbossCoverSource.Key || WbossCoverSource.Find(item.SourcePage)!=null)return "万老板";
        return ArtistSourceName(item.ArtistKey)??"";
    }
    internal string PictureDetails(HistoryImage i)
    {
        var f=mediaPreferences.FavoriteAnime.FirstOrDefault(x=>SameAnime(i.MediaId,i.Title,x.MediaId,x.Title));
        var name=ImageSourceName(i.MediaId,i.Title,i.SourcePage,i.CustomFeed,i.ArtistKey??i.Origin);
        var path=mediaHistory?.HasImageFile(i)==true?Path.Combine(StoragePaths.Root,mediaHistory.CatalogPath(i)):
            f?.Asset is {} asset && PictureCatalog.ValidAsset(asset)?Path.Combine(StoragePaths.Root,PictureCatalog.Assets,asset):"未保存";
        string id=i.Title.StartsWith("Pixiv #")?i.Title:i.MediaId==0 ? i.Id.ToString("N"):i.MediaId.ToString();
        string created="—";
        try { if(File.Exists(path))created=File.GetCreationTime(path).ToString("yyyy-MM-dd HH:mm"); }
        catch(IOException) { }
        catch(UnauthorizedAccessException) { }
        return $"图源    {name}\n作品 ID    {id}\n画师    {PictureArtist(i)}\n本地文件创建    {created}\n最近显示    {(i.LastShownAt==default?"—":i.LastShownAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm"))}\n收藏    {f?.SavedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm")??"—"}\n{i.SourcePage}\n{path}";
    }
    private void Classify(HistoryImage? item)
    {
        if(item==null || item.ArtistKey!=null || item.Origin==WbossCoverSource.Key || imagePlaylists==null || mediaHistory==null)return;
        var name=PictureArtist(item);
        if(string.IsNullOrWhiteSpace(name))return;
        try
        {
            var folder=imagePlaylists.Artists.FirstOrDefault(x=>string.Equals(x.Name,name,StringComparison.OrdinalIgnoreCase));
            if(folder!=null && folder.Key!=WbossCoverSource.Key)mediaHistory.MoveToArtist(item,folder.Key);
        }
        catch(Exception ex){HealthLog.Note("自动归类",ex);}
    }
    private double Affinity(string source)
    {
        if(!Studio.SmartSources || mediaHistory==null)return 1;
        var sample=mediaHistory.Images.Where(i=>(i.ArtistKey??OnlineImageGroup.Identify(i.MediaId,i.Title,i.SourcePage,i.CustomFeed,appSettings!.State.CustomImageSources).Key)==source).Take(250).ToArray();
        double positive=sample.Count(i=>IsFavoriteAnime(i.MediaId,i.Title));
        double negative=sample.Count(i=>IsBlockedAnime(i.MediaId,i.Title));
        return .35+1.3*(positive+4)/(positive+negative+8);
    }
    internal sealed record Signature(ulong Edges,int Mean,int Ratio)
    {
        internal bool Similar(Signature other)=>Math.Abs(Mean-other.Mean)<8 && Math.Abs(Ratio-other.Ratio)<3 &&
            System.Numerics.BitOperations.PopCount(Edges^other.Edges)<=4 && System.Numerics.BitOperations.PopCount(Edges) is >5 and <59;
    }
    internal static Signature Fingerprint(BitmapSource source)
    {
        var tiny=new TransformedBitmap(source,new ScaleTransform(9d/source.PixelWidth,8d/source.PixelHeight));
        var gray=new FormatConvertedBitmap(tiny,PixelFormats.Gray8,null,0);
        var pixels=new byte[72];gray.CopyPixels(new Int32Rect(0,0,9,8),pixels,9,0);
        ulong hash=0;
        for(int y=0;y<8;y++)for(int x=0;x<8;x++)
            hash=(hash<<1)|(pixels[y*9+x]>pixels[y*9+x+1]?1ul:0);
        return new(hash,pixels.Sum(x=>(int)x)/72,(int)Math.Round(100d*source.PixelWidth/source.PixelHeight));
    }
    private Dictionary<string,Signature>? signatures;
    private Dictionary<string,Signature> Prints=>signatures??=LocalState.Get<Dictionary<string,Signature>>("similar")??[];
    private bool SimilarSeen(BitmapSource image)
    {
        try
        {
            var mark=Fingerprint(image);
            if(Prints.Values.Any(mark.Similar))return true;
            Prints[Guid.NewGuid().ToString("N")]=mark;
            LocalState.Put("similar",Prints);
        }
        catch(Exception ex){HealthLog.Note("相似图检测",ex);}
        return false;
    }
    private async Task ScanSimilar(Window owner,ViewerImage[] list,TextBlock label)
    {
        var map=Prints;
        var pairs=new List<ViewerImage>();
        var previous=new List<(Signature Mark,ViewerImage Entry)>();
        int i=0,bad=0;
        foreach(var v in list)
        {
            if(!owner.IsVisible || exitRequested)return;
            string id=PhotoKey(v);
            if(++i%20==0){label.Text=$"正在比对  {i}/{list.Length}";await Task.Yield();}
            try
            {
                if(!map.TryGetValue(id,out var sig))
                    map[id]=sig=await Task.Run(()=>Fingerprint(AttachmentPictures.Read(new MemoryStream(v.Read()),400)));
                var other=previous.FirstOrDefault(x=>sig.Similar(x.Mark)).Entry;
                if(other!=null){pairs.Add(other);pairs.Add(v);}
                previous.Add((sig,v));
            }catch(Exception){bad++;}
        }
        LocalState.Put("similar",map);
        label.Text=$"发现 {pairs.Count/2} 对疑似相似图片，跳过 {bad} 张。保留所有文件。";
        if(pairs.Count>0 && owner.IsVisible)Browse(owner,pairs.ToArray(),0);
    }
    private async Task ExportFavorites(Window owner,ViewerImage[] list,TextBlock label)
    {
        var dialog=new Microsoft.Win32.OpenFolderDialog{Title="选择导出目录"};
        if(dialog.ShowDialog(owner)!=true)return;
        var dst=Path.Combine(dialog.FolderName,"MoChi 收藏 "+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        int ok=0;
        try
        {
            Directory.CreateDirectory(dst);
            for(int i=0;i<list.Length && owner.IsVisible;i++)
            {
                var v=list[i];label.Text=$"正在导出  {i+1}/{list.Length}";
                try
                {
                    string safe=MediaHistoryStore.SafeFileName(v.Item.DisplayTitle);
                    string path=Path.Combine(dst,$"{i+1:0000} {safe[..Math.Min(safe.Length,70)]}");
                    await Task.Run(()=>{
                        var bytes=v.Read(); if(bytes.Length==0)throw new IOException();
                        var target=path+MediaHistoryStore.DetectExtension(bytes);
                        using var stream=new FileStream(target,FileMode.CreateNew,FileAccess.Write);
                        stream.Write(bytes);
                    });
                    ok++;
                }catch(Exception ex){HealthLog.Note("导出图片",ex);}
            }
            label.Text=$"已导出 {ok}/{list.Length} 张到 {dst}";
        }catch(Exception ex){label.Text=ex.Message;}
    }
    internal void PhotoTools(Window owner)
    {
        var data=GalleryData();
        var favorites=ViewerFeedbackPages(data,true).ToArray();
        DateTimeOffset Time(ViewerImage v)=>mediaPreferences.FavoriteAnime.FirstOrDefault(f=>SameAnime(f.MediaId,f.Title,v.Item.MediaId,v.Item.Title))?.SavedAt??default;
        var today=Studio.ReviewDate==TodayDate?Studio.TodaySeen.ToHashSet():[];
        int likes=data.Count(v=>today.Contains(PhotoKey(v))&&IsFavoriteAnime(v.Item.MediaId,v.Item.Title));
        int left=data.Count(v=>!HasViewedImage(v.Item)&&!IsFavoriteAnime(v.Item.MediaId,v.Item.Title)&&!IsBlockedAnime(v.Item.MediaId,v.Item.Title));
        var body=new StackPanel{Margin=new Thickness(18)};
        var win=ToolWindow("收藏与画师",Scroll(body),570);win.Owner=owner;
        body.Children.Add(Line($"今日浏览 {today.Count}    喜欢 {likes}（{(double)likes/Math.Max(1,today.Count):P0}）    未审阅 {left}",17));
        var hint=Line("");
        var filter=Options("全部收藏","按画师","按文件夹","按收藏月份");var value=Options("全部");value.Margin=new Thickness(0,6,0,4);
        string Group(ViewerImage v)=>filter.SelectedIndex switch{1=>PictureArtist(v.Item),2=>ArtistSourceName(v.Item.ArtistKey)??(v.Item.Origin==WbossCoverSource.Key?"万老板":"未归类"),3=>Time(v).LocalDateTime.ToString("yyyy-MM"),_=>"全部"};
        filter.SelectionChanged+=(_,_)=>{value.ItemsSource=favorites.Select(Group).Distinct().Order().ToArray();value.SelectedIndex=0;};
        ViewerImage[] Selected()=>favorites.Where(v=>Group(v)==(string?)value.SelectedItem).ToArray();
        Field(body,"收藏范围",filter);body.Children.Add(value);
        void Open(ViewerImage[] rows){if(rows.Length==0)hint.Text="当前范围没有图片";else Browse(win,rows,0);}
        var export=ToolButton("批量导出",()=>{});
        export.Click+=async (_,_)=>{var list=Selected();if(list.Length==0){hint.Text="没有可导出的收藏";return;}export.IsEnabled=false;try{await ExportFavorites(win,list,hint);}finally{export.IsEnabled=true;}};
        body.Children.Add(Bar(ToolButton("浏览",()=>Open(Selected())),export,ToolButton("每日精选",()=>Open(favorites.OrderBy(v=>PictureCatalog.Hash(System.Text.Encoding.UTF8.GetBytes(TodayDate.ToString("O")+PhotoKey(v)))).Take(8).ToArray()))));
        body.Children.Add(hint);
        var followed=Options(Studio.Followed.ToArray());
        followed.IsEnabled=Studio.Followed.Count>0;
        Field(body,followed.IsEnabled?"关注的画师":"暂无关注的画师",followed);
        body.Children.Add(Bar(ToolButton("查看本地作品",()=>{if(followed.SelectedItem is string a)Open(data.Where(v=>PictureArtist(v.Item)==a).ToArray());}),
            ToolButton("新建同名文件夹",()=>{
                if(followed.SelectedItem is not string a || mediaHistory==null || imagePlaylists==null)return;
                try{imagePlaylists.AddArtist(a,mediaHistory);hint.Text="已新建 "+a;}catch(Exception ex){hint.Text=ex.Message;}
            }), ToolButton("取消关注",()=>{if(followed.SelectedItem is string a){SaveStudio(s=>s.Followed.Remove(a));followed.ItemsSource=Studio.Followed.ToArray();followed.IsEnabled=Studio.Followed.Count>0;followed.SelectedIndex=0;}})));
        var smart=Tick("按喜好调整图源权重",Studio.SmartSources);
        var folders=Tick("自动归入同名画师文件夹",Studio.AutoFolders);
        var dup=Tick("在线换图跳过相似作品",Studio.NearDuplicates);
        smart.Click+=(_,_)=>SaveStudio(s=>s.SmartSources=smart.IsChecked==true);
        folders.Click+=(_,_)=>SaveStudio(s=>s.AutoFolders=folders.IsChecked==true);
        dup.Click+=(_,_)=>SaveStudio(s=>s.NearDuplicates=dup.IsChecked==true);
        body.Children.Add(Bar(smart,folders,dup));
        var scan=ToolButton("比对相似图片",()=>{});
        scan.Click+=async (_,_)=>{scan.IsEnabled=false;try{await ScanSimilar(win,data,hint);}finally{scan.IsEnabled=true;}};
        body.Children.Add(Bar(scan,ToolButton("归类现有作品",()=>{
            var matches=data.Select(v=>v.Item).Where(i=>i.ArtistKey==null&&i.Origin!=WbossCoverSource.Key&&ViewerArtistFolders.Any(a=>a.Key!=WbossCoverSource.Key&&a.Name.Equals(PictureArtist(i),StringComparison.OrdinalIgnoreCase))).ToArray();
            if(matches.Length==0){hint.Text="暂无匹配的画师文件夹";return;}
            if(MessageBox.Show(win,$"移动 {matches.Length} 张到同名画师文件夹？","归类",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
            foreach(var i in matches)Classify(i);
            hint.Text=$"已归类 {matches.Count(i=>i.ArtistKey!=null)} 张";UpdateCatalog();
        })));
        win.ShowDialog();
    }
}
