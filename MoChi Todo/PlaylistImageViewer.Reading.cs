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

internal sealed partial class PlaylistImageViewer
{
    private sealed record Progress(string Key, string[] Viewed, string[]? SeenToday = null, DateOnly Day = default);
    private int direction=1, generation;
    private readonly Dictionary<ViewerImage,BitmapSource> ahead=new();
    private readonly System.Threading.SemaphoreSlim gate=new(2);
    private readonly DispatcherTimer checkpoint=new(){Interval=TimeSpan.FromSeconds(2)};
    private readonly DispatcherTimer slides=new(){Interval=TimeSpan.FromSeconds(5)};
    private bool randomSlides,slideEntered;
    private string? checkpointKey;
    private readonly HashSet<string> today=new();
    private DateOnly reviewDay=DateOnly.FromDateTime(DateTime.Today);
    private void SetupReading(int index)
    {
        Loaded+=(_,_)=>{
            if(main?.ImageSourceSettings!=null && LocalState.Get<Progress>("reading") is { } pending)
            {
                var item=pages.FindIndex(x=>Identity(x)==pending.Key);
                if(MessageBox.Show(this,"上次看图意外中断，继续浏览？","继续上次浏览",MessageBoxButton.YesNo)==MessageBoxResult.Yes)
                {
                    foreach(var key in pending.Viewed??[]) reviewStatesBeforeViewing.TryAdd(key,false);
                    if(pending.Day==reviewDay && pending.SeenToday!=null)today.UnionWith(pending.SeenToday);
                    if(item<0)
                    {
                        var all=main.ViewerLibraryImages().ToList();
                        var pos=all.FindIndex(x=>Identity(x)==pending.Key);
                        if(pos>=0){pages=all;imageSet=ViewerImageSet.All;allSet.IsChecked=true;item=pos;}
                    }
                    if(item>=0)index=item;
                }
                LocalState.Clear("reading");
            }
            ShowImage(index);
        };
        checkpoint.Tick+=(_,_)=>{
            checkpoint.Stop();
            if(checkpointKey!=null && !closed)LocalState.Put("reading",new Progress(checkpointKey,reviewStatesBeforeViewing.Where(x=>!x.Value).Select(x=>x.Key).ToArray(),today.ToArray(),reviewDay));
        };
        slides.Tick+=(_,_)=>{
            if(loading||!IsActive||pages.Count<2)return;
            ShowImage((currentIndex+(randomSlides?Random.Shared.Next(1,pages.Count):1))%pages.Count);
        };
        StateChanged+=(_,_)=>{if(WindowState==WindowState.Minimized)ahead.Clear();};
    }
    private void RememberSession(string key)
    {
        if(main?.ImageSourceSettings==null)return;
        if(reviewDay!=DateOnly.FromDateTime(DateTime.Today)){today.Clear();reviewDay=DateOnly.FromDateTime(DateTime.Today);}
        today.Add(key);
        if(checkpointKey==key)return;
        checkpointKey=key;checkpoint.Start();
    }
    private void EndReading()
    {
        checkpoint.Stop();slides.Stop();ahead.Clear();generation++;
        if(main?.ImageSourceSettings==null)return;
        LocalState.Clear("reading");
        if(today.Count>0)main.SaveStudio(s=>{
            if(s.ReviewDate!=reviewDay)s.TodaySeen.Clear();
            s.ReviewDate=reviewDay;s.TodaySeen=s.TodaySeen.Union(today).ToList();
        });
    }
    private async Task LoadPage(ViewerImage entry)
    {
        var v=++generation;
        bool Stale()=>closed||v!=generation||currentImage!=entry||blockedImageHidden;
        loading=true;
        try
        {
            if(ahead.TryGetValue(entry,out var cached)){image.Source=cached;status.Visibility=Visibility.Collapsed;}
            else if(currentIndex>=0 && v>1)await Task.Delay(38);
            if(Stale())return;
            await gate.WaitAsync();
            try
            {
                if(Stale())return;
                var bytes=await Task.Run(entry.Read);
                if(Stale())return;
                if(cached==null && bytes.Length>600000)
                {
                    var preview=await Task.Run(()=>AttachmentPictures.Read(new MemoryStream(bytes,false),1050));
                    if(Stale())return;
                    image.Source=preview;status.Visibility=Visibility.Collapsed;
                }
                var result=await Task.Run(()=>{
                    var decoded=AttachmentPictures.ReadViewer(new MemoryStream(bytes,false));
                    return (decoded, CreateSharpenedCover(entry.Item,decoded), GifPlayback.Create(bytes));
                });
                if(Stale())return;
                zoomBitmap=result.decoded;sharpenedCover=result.Item2;
                image.Source=zoomBitmap;
                if(result.Item3!=null && main?.Studio.Motion!=0)image.BeginAnimation(Image.SourceProperty,result.Item3);
                UpdateZoomTools();displayedBytes=bytes;UpdateFeedback();
                status.Visibility=Visibility.Collapsed; RecordDisplayedImage();
            }finally{gate.Release();}
            _=Prefetch(v);
        }
        catch(Exception ex)
        {
            if(!Stale()){image.Source=null;status.Visibility=Visibility.Visible;status.Text="文件不可用，可从诊断与存储检查。";HealthLog.Note("图片解码",ex);}
        }
        finally{if(v==generation)loading=false;}
    }
    private async Task Prefetch(int v)
    {
        await Task.Delay(140);
        var mem=GC.GetGCMemoryInfo();
        var count=mem.MemoryLoadBytes > mem.HighMemoryLoadThresholdBytes*.85 ? 1 : 3;
        foreach(var step in new[]{direction,2*direction,-direction}.Take(count))
        {
            if(closed||v!=generation||WindowState==WindowState.Minimized)return;
            int at=currentIndex+step;if(at<0||at>=pages.Count)continue;
            var x=pages[at]; if(ahead.ContainsKey(x))continue;
            try
            {
                var small=await Task.Run(()=>AttachmentPictures.Read(new MemoryStream(x.Read(),false),1024));
                if(closed||v!=generation||WindowState==WindowState.Minimized)return;
                while(ahead.Count>=count+1)ahead.Remove(ahead.Keys.First());
                ahead[x]=small;
            }
            catch(Exception){ /* Missing neighbours do not interrupt reading. */ }
        }
    }
    private void Details_Click(object sender,RoutedEventArgs e)
    {
        if(currentImage is not {} current || displayedBytes is not {} bytes)return;
        var f=BitmapDecoder.Create(new MemoryStream(bytes,false),BitmapCreateOptions.DelayCreation,BitmapCacheOption.None).Frames[0];
        var details=$"{current.Item.DisplayTitle}\n{f.PixelWidth} × {f.PixelHeight}    {bytes.Length/1048576d:0.##} MiB    {MediaHistoryStore.DetectExtension(bytes)}\n";
        MessageBox.Show(this,details+main?.PictureDetails(current.Item),"图片信息");
    }
    private void Follow_Click(object sender,RoutedEventArgs e)
    {
        if(currentImage is {} current && main?.PictureArtist(current.Item) is {Length:>0} artist)
            main.SaveStudio(s=>{if(!s.Followed.Remove(artist))s.Followed.Add(artist);});
    }
    private void Slides_Click(object sender,RoutedEventArgs e)
    {
        if(slides.IsEnabled){StopSlides();return;}
        if(main==null)return;
        var panel=new StackPanel();
        var seconds=new ComboBox{ItemsSource=new[]{"3","5","10","30","60"},IsEditable=true,Text="5"};
        var shuffle=new CheckBox{Content="随机播放",Margin=new Thickness(4)};
        var likedOnly=new CheckBox{Content="仅播放喜欢的图片",Margin=new Thickness(4)};
        var full=new CheckBox{Content="全屏播放",IsChecked=true,Margin=new Thickness(4)};
        panel.Children.Add(new TextBlock{Text="切换间隔（秒）"});panel.Children.Add(seconds);
        panel.Children.Add(shuffle);panel.Children.Add(likedOnly);panel.Children.Add(full);
        if(!main.ViewerForm("幻灯片 · Esc 停止",panel,this))return;
        if(!int.TryParse(seconds.Text,out var n)||n is <1 or >3600){MessageBox.Show(this,"请输入 1–3600 秒。");return;}
        if(likedOnly.IsChecked==true){likedSet.IsChecked=true;SelectImageSet(ViewerImageSet.Liked);}
        if(pages.Count<2){MessageBox.Show(this,"至少需要两张图片。");return;}
        if(full.IsChecked==true && !immersive){ToggleImmersive();slideEntered=true;}
        slides.Interval=TimeSpan.FromSeconds(n);randomSlides=shuffle.IsChecked==true;slides.Start();
    }
    private void StopSlides(){slides.Stop();if(slideEntered && immersive)ToggleImmersive();slideEntered=false;}
    private void ToggleImmersive()
    {
        if(!immersive){savedStyle=WindowStyle;savedState=WindowState;WindowState=WindowState.Normal;WindowStyle=WindowStyle.None;WindowState=WindowState.Maximized;}
        else {WindowState=WindowState.Normal;WindowStyle=savedStyle;WindowState=savedState;}
        immersive=!immersive;
    }
    private void Compare_Click(object sender,RoutedEventArgs e)
    {
        if(zoomBitmap==null)return;
        var pick=new Microsoft.Win32.OpenFileDialog{Filter="图片|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp"};
        if(pick.ShowDialog(this)!=true)return;
        try
        {
            using var stream=File.OpenRead(pick.FileName);var right=AttachmentPictures.ReadViewer(stream);
            var grid=new System.Windows.Controls.Primitives.UniformGrid{Columns=2};
            var transform=new MatrixTransform();
            foreach(var frame in new[]{zoomBitmap,right})
            {
                var surface=new Grid{ClipToBounds=true,Background=Background,Margin=new Thickness(2)};
                surface.Children.Add(new Image{Source=frame,Stretch=Stretch.Uniform,RenderTransform=transform});
                grid.Children.Add(surface);
            }
            Point? last=null;
            grid.MouseWheel+=(_,a)=>{
                var m=transform.Matrix;var p=a.GetPosition(grid);var factor=Math.Clamp(m.M11*(a.Delta>0?1.2:1/1.2),1,12)/m.M11;
                m.ScaleAt(factor,factor,p.X%(grid.ActualWidth/2),p.Y);transform.Matrix=m.M11<=1?Matrix.Identity:m;
            };
            grid.MouseLeftButtonDown+=(_,a)=>{last=a.GetPosition(grid);grid.CaptureMouse();if(a.ClickCount==2)transform.Matrix=Matrix.Identity;};
            grid.MouseMove+=(_,a)=>{if(last is {} prev&&grid.IsMouseCaptured){var p=a.GetPosition(grid);var m=transform.Matrix;m.Translate(p.X-prev.X,p.Y-prev.Y);transform.Matrix=m;last=p;}};
            grid.MouseLeftButtonUp+=(_,_)=>grid.ReleaseMouseCapture();
            new Window{Content=grid,Title="对比   滚轮缩放   拖动平移   双击复位",Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,Width=Math.Min(1200,SystemParameters.WorkArea.Width),Height=Math.Min(780,SystemParameters.WorkArea.Height),Background=Background}.ShowDialog();
        }catch(Exception ex){MessageBox.Show(this,ex.Message,"无法对比");}
    }
}
