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

using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using Screen = System.Windows.Forms.Screen;
namespace MoChiTodo;

public sealed partial class StudioOptions
{
    public int PetSize {get;set;}=100;
    public int PetAlpha {get;set;}=100;
    public bool PetPin {get;set;}=true;
    public bool PetSnap {get;set;}=true;
    public bool PetThrough {get;set;}
    public bool PetHide {get;set;}=true;
    public bool PetReacts {get;set;}=true;
    public bool PetQuick {get;set;}=true;
    public bool PetTips {get;set;}=true;
    public int Walk {get;set;}
    public int Rotate {get;set;}
    public DateTime NextPet {get;set;}
    public List<string> RotationIds {get;set;}=[];
    public List<string> PetRoster {get;set;}=[];
}

public partial class MainWindow
{
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr handle, out NativeBounds bounds);
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")] private static extern int GetStyle(IntPtr handle,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongW")] private static extern int SetStyle(IntPtr handle,int index,int flags);
    [StructLayout(LayoutKind.Sequential)] private struct NativeBounds {public int Left,Top,Right,Bottom;}
    private static bool Fullscreen()
    {
        var h=GetForegroundWindow();
        if(h==IntPtr.Zero || h==GetShellWindow() || HwndSource.FromHwnd(h)!=null || !GetWindowRect(h,out var r))return false;
        var b=Screen.FromHandle(h).Bounds;
        return r.Left==b.Left && r.Top==b.Top && r.Right==b.Right && r.Bottom==b.Bottom;
    }
    private static Rect MonitorArea(Window w)
    {
        var h=new WindowInteropHelper(w).Handle;
        if(h==IntPtr.Zero || PresentationSource.FromVisual(w)==null) return SystemParameters.WorkArea;
        var r=Screen.FromHandle(h).WorkingArea;
        var origin=w.PointFromScreen(new Point(r.X,r.Y));
        var end=w.PointFromScreen(new Point(r.Right,r.Bottom));
        return new Rect(w.Left+origin.X,w.Top+origin.Y,end.X-origin.X,end.Y-origin.Y);
    }
    private static void ClampToScreen(Window w)
    {
        var r=MonitorArea(w);
        w.Left=Math.Clamp(w.Left,r.Left,Math.Max(r.Left,r.Right-w.Width));
        w.Top=Math.Clamp(w.Top,r.Top,Math.Max(r.Top,r.Bottom-w.Height));
    }
    private void DisplayChanged(object? sender,EventArgs e)
    {
        Dispatcher.InvokeAsync(()=>{
            if(exitRequested)return;
            foreach(var w in companions.Keys.Cast<Window?>().Append(pet).Append(mini).ToArray())
            {
                if(w==null || !w.IsVisible)continue;
                w.BeginAnimation(Window.LeftProperty,null);
                ClampToScreen(w);
            }
        },DispatcherPriority.ApplicationIdle);
    }
    private DateTime bubbleUntil, nextWalk;
    private string bubbleText="";
    private readonly Dictionary<Window,PetPlayer?> companions=[];
    private bool petHidden;
    private void PetBubble(string value)
    {
        if(!Studio.PetTips || presenting || pet==null || appSettings?.State.IsQuiet(DateTime.Now)==true)return;
        bubbleUntil=DateTime.Now.AddSeconds(5); bubbleText=value; DrawPet();
    }
    private void WirePet(Window w)
    {
        w.AllowDrop=true;
        w.DragOver+=(_,e)=>{e.Effects=e.Data.GetDataPresent(typeof(TodoTask))?DragDropEffects.Move:DragDropEffects.None;e.Handled=true;};
        w.Drop+=(_,e)=>{
            if(e.Data.GetData(typeof(TodoTask)) is TodoTask t && tasks.Contains(t) && Available(t))
            { e.Handled=true; Dispatcher.InvokeAsync(()=>StartFocus(t)); }
        };
        w.MouseLeftButtonUp+=(_,e)=>{
            if(!Studio.PetReacts || Studio.Motion==0)return;
            var animator=w==pet?petPlayer:companions.GetValueOrDefault(w);
            animator?.Gesture(e.ClickCount>1 || Random.Shared.Next(3)==0?PetMotion.Jump:PetMotion.Wave);
        };
    }
    private void ApplyPetStyle(Window w)
    {
        w.Width=116*Studio.PetSize/100d; w.Height=128*Studio.PetSize/100d;
        w.Topmost=Studio.PetPin; w.Opacity=Studio.PetAlpha/100d;
        var h=new WindowInteropHelper(w).Handle;
        if(h==IntPtr.Zero)return;
        int styles=GetStyle(h,-20);
        SetStyle(h,-20,Studio.PetThrough? styles|32:styles&~32);
        ClampToScreen(w);
    }
    private void CloseCompanions()
    {
        foreach(var w in companions.Keys.ToList())w.Close();
        companions.Clear();
    }
    private int rosterVersion;
    private async void PopulateCompanions()
    {
        int ticket=++rosterVersion;
        CloseCompanions();
        if(pet==null || Studio.PetRoster.Count==0)return;
        foreach(var pkg in PetPackage.Discover().Where(x=>x.HasArtwork && x.Id!=shownPet?.Id && Studio.PetRoster.Contains(x.Id)))
        {
            try
            {
                var artwork=await Task.Run(pkg.LoadArtwork);
                if(pet==null || ticket!=rosterVersion || exitRequested)return;
                var key="同伴-"+pkg.Id;
                var w=Floating(key,116,128); w.Title=pkg.Name;
                if(!Studio.Places.ContainsKey(key)){w.Top=pet.Top;w.Left=pet.Left-(companions.Count+1)*pet.Width;}
                var img=new Image{Stretch=Stretch.Uniform};
                w.Content=img; var player=artwork.Attach(img); companions[w]=player;
                var menu=new ContextMenu(); w.ContextMenu=menu;
                AddMenuAction(menu,"专注…",()=>StartFocus(null));
                AddMenuAction(menu,"桌宠画廊与设置…",()=>PetGallery());
                AddMenuAction(menu,"收起 "+pkg.Name,()=>{SaveStudio(s=>s.PetRoster.Remove(pkg.Id));w.Close();});
                w.Closed+=(_,_)=>{player?.Dispose();companions.Remove(w);};
                WirePet(w); w.Show(); ApplyPetStyle(w);
                if(petHidden || presenting || suspended){petHidden=true;player?.Pause(true);w.Hide();}
            }
            catch(Exception ex){HealthLog.Note("桌宠加载",ex);}
        }
    }
    private void RotatePet(bool startup)
    {
        if(pet==null || Studio.Rotate==0 || (Studio.Rotate==1 && !startup) || (Studio.Rotate!=1 && Studio.NextPet>DateTime.Now))return;
        var choices=PetPackage.Discover().Where(x=>x.HasArtwork && x.Id!=shownPet?.Id && x.Id!=Studio.PetId &&
            (Studio.RotationIds.Count==0 || Studio.RotationIds.Contains(x.Id))).ToArray();
        var pkg=choices.Length>0?choices[Random.Shared.Next(choices.Length)]:null;
        SaveStudio(s=>{s.NextPet=s.Rotate==2 ? DateTime.Today.AddDays(1) : DateTime.Now.AddHours(s.Rotate==3?2:4);if(pkg!=null)s.PetId=pkg.Id;});
        if(pkg!=null)ApplyPet(pkg);
    }
    private void PetTick()
    {
        if(pet==null)return;
        var hide=presenting || suspended || (Studio.PetHide && Fullscreen());
        bool reshow=petHidden && !hide;
        petHidden=hide;
        foreach(var w in companions.Keys.Prepend(pet).ToArray())
        {
            var player=w==pet?petPlayer:companions.GetValueOrDefault(w);
            if(hide && w.IsVisible)w.Hide();
            else if(reshow && !w.IsVisible && new WindowInteropHelper(w).Handle!=IntPtr.Zero){w.ShowActivated=false;w.Show();}
            if (w!=pet && !hide)player?.SetLoop(focusTarget==null ? PetMotion.Idle : resting || !clock.IsRunning ? PetMotion.Waiting : PetMotion.Review);
            player?.Pause(hide || Studio.Motion==0);
        }
        if(hide)return;
        RotatePet(false);
        if(Studio.Walk==0 || Studio.Motion==0 || DateTime.Now<nextWalk || Mouse.LeftButton!=MouseButtonState.Released)return;
        nextWalk=DateTime.Now.AddSeconds(Studio.Walk==1?90:25);
        foreach(var w in companions.Keys.Prepend(pet))
        {
            if(w==pet ? shownPet?.IsPortrait==true : companions.GetValueOrDefault(w)==null)continue;
            if(!w.IsVisible || w.IsMouseOver || w.ContextMenu?.IsOpen==true)continue;
            var area=MonitorArea(w);
            if (w.Tag is string key && !Studio.Places.ContainsKey(key) && w.Top+ w.Height>area.Bottom-40)
                w.Top=Math.Max(area.Top,area.Bottom-w.Height-6);
            double dest=Math.Clamp(w.Left+(Random.Shared.Next(2)==0?-1:1)*Random.Shared.Next(60,200),area.Left,Math.Max(area.Left,area.Right-w.Width));
            var p=w==pet?petPlayer:companions.GetValueOrDefault(w);
            p?.Gesture(dest<w.Left?PetMotion.Left:PetMotion.Right);
            var slide=new DoubleAnimation(w.Left,dest,TimeSpan.FromSeconds(Studio.Motion==1?1.9:1.2)){FillBehavior=FillBehavior.Stop};
            w.Left=dest;
            try{w.BeginAnimation(Window.LeftProperty,slide);}catch(InvalidOperationException){w.Left=dest;}
        }
    }
    internal void PetGallery(Window? owner=null)
    {
        var body=new StackPanel {Margin=new Thickness(15)};
        var dock=new DockPanel();
        var all=PetPackage.Discover();
        var win=ToolWindow("桌宠画廊",dock,Math.Min(all.Length>=7?1092:982,(int)(SystemParameters.WorkArea.Width*.94)));
        win.Height=Math.Min(640,SystemParameters.WorkArea.Height*.90);
        win.Owner=owner??this;
        var selected=PetPackage.Selected(all,Studio);
        var on=Tick("显示桌宠",Studio.Pet);
        var cards=new System.Windows.Controls.Primitives.UniformGrid {Columns=Math.Min(7,all.Length)};
        cards.SizeChanged+=(_,_)=>{
            int room=Math.Max(1,(int)(cards.ActualWidth/132));
            int columns=Math.Min(Math.Min(room,7),all.Length);
            // Balance rows if the available width would otherwise leave a lone card.
            int rows=(all.Length+columns-1)/columns;
            cards.Columns=(all.Length+rows-1)/rows;
        };
        body.Children.Add(cards);
        var extras=new Dictionary<string,CheckBox>();var rotation=new Dictionary<string,CheckBox>();
        foreach(var pkg in all)
        {
            var col=new StackPanel{Margin=new Thickness(5)};
            var radio=new RadioButton{Content=pkg.Name,GroupName="role",IsChecked=pkg.Id==selected.Id,HorizontalAlignment=HorizontalAlignment.Center};
            radio.Checked+=(_,_)=>{selected=pkg;on.IsChecked=true;};
            var img=new Image{Height=98};
            if(pkg.IsPortrait)img.ToolTip="静态立绘";
            col.Children.Add(img);
            col.Children.Add(new Viewbox { Child=radio, StretchDirection=StretchDirection.DownOnly, HorizontalAlignment=HorizontalAlignment.Center, Margin=new Thickness(0,7,0,3) });
            col.MouseLeftButtonDown+=(_,e)=>{if(e.OriginalSource is Image or TextBlock){radio.IsChecked=true;on.IsChecked=true;}};
            if(pkg.HasArtwork)
            {
                col.Children.Add(rotation[pkg.Id]=Tick("参与轮换",Studio.RotationIds.Count==0 || Studio.RotationIds.Contains(pkg.Id)));
                col.Children.Add(extras[pkg.Id]=Tick("常驻同伴",Studio.PetRoster.Contains(pkg.Id)));
                win.Loaded+=async (_,_)=>{
                    try
                    {
                        var art=await Task.Run(pkg.LoadArtwork);
                        if(!win.IsVisible)return;
                        RenderOptions.SetBitmapScalingMode(img,BitmapScalingMode.HighQuality);
                        img.Source=art.Image;
                        if(art.Frames is not { } frames)return;
                        PetPlayer? preview=null;
                        img.MouseEnter+=(_,_)=>{preview?.Dispose();preview=new PetPlayer(frames,img);preview.Gesture(PetMotion.Wave);};
                        img.MouseLeave+=(_,_)=>{preview?.Dispose();img.Source=frames[PetMotion.Idle,0];};
                        win.Closed+=(_,_)=>preview?.Dispose();
                    } catch(Exception ex){HealthLog.Note("桌宠预览",ex);}
                };
            }
            else {col.Children.Remove(img);col.Children.Insert(0,new TextBlock{Text="( •ᴗ• )",FontSize=22,Height=98,TextAlignment=TextAlignment.Center,Padding=new Thickness(0,35,0,0)});}
            cards.Children.Add(new Border{Child=col,Background=new SolidColorBrush(Color.FromArgb(20,128,112,178)),Margin=new Thickness(2),CornerRadius=new CornerRadius(12)});
        }
        var size=Options("50","75","100","125","150","200");size.IsEditable=true;size.Text=Studio.PetSize.ToString();
        var alpha=new Slider{Minimum=25,Maximum=100,Value=Studio.PetAlpha,TickFrequency=5,IsSnapToTickEnabled=true,AutoToolTipPlacement=System.Windows.Controls.Primitives.AutoToolTipPlacement.TopLeft};
        Field(body,"大小 %（50–250）",size); Field(body,"不透明度 %",alpha);
        var pin=Tick("桌宠置顶",Studio.PetPin);var through=Tick("鼠标穿透",Studio.PetThrough);
        var snap=Tick("自动贴边",Studio.PetSnap);
        var hide=Tick("全屏隐藏",Studio.PetHide);var quick=Tick("双击快速添加",Studio.PetQuick);
        var react=Tick("互动反馈",Studio.PetReacts);var tips=Tick("提醒气泡",Studio.PetTips);
        var toggles=Bar(on,pin,through,hide,snap,quick,react,tips);
        toggles.ItemWidth=150;
        toggles.SizeChanged+=(_,_)=>{
            int columns=toggles.ActualWidth>=560?4:toggles.ActualWidth>=280?2:1;
            toggles.ItemWidth=Math.Max(1,Math.Floor(toggles.ActualWidth/columns));
        };
        body.Children.Add(toggles);
        var walk=Options("原地","偶尔散步","经常散步");walk.SelectedIndex=Studio.Walk;
        var rotate=Options("固定角色","每次启动","每天","每 2 小时","每 4 小时");rotate.SelectedIndex=Studio.Rotate;
        Field(body,"自主活动",walk);Field(body,"随机轮换",rotate);
        var footer=Bar(ToolButton("应用",()=>{
            if(!int.TryParse(size.Text,out var n)|| n is <50 or >250){MessageBox.Show(win,"大小范围为 50–250%。");return;}
            if(rotate.SelectedIndex>0 && !rotation.Values.Any(x=>x.IsChecked==true)){MessageBox.Show(win,"请选择参与轮换的角色。");return;}
            SaveStudio(s=>{
                s.Pet=on.IsChecked==true;s.PetId=selected.Id;s.PetSize=n;s.PetAlpha=(int)alpha.Value;s.PetPin=pin.IsChecked==true;s.PetThrough=through.IsChecked==true;
                s.PetSnap=snap.IsChecked==true;s.PetHide=hide.IsChecked==true;s.PetQuick=quick.IsChecked==true;s.PetReacts=react.IsChecked==true;s.PetTips=tips.IsChecked==true;s.Walk=walk.SelectedIndex;s.Rotate=rotate.SelectedIndex;
                s.NextPet=s.Rotate==2?DateTime.Today.AddDays(1):DateTime.Now.AddHours(s.Rotate==3?2:4);
                s.PetRoster=extras.Where(x=>x.Value.IsChecked==true).Select(x=>x.Key).ToList();
                s.RotationIds=rotation.Where(x=>x.Value.IsChecked==true).Select(x=>x.Key).ToList();
            });
            if(!Studio.Pet)pet?.Close();else if(pet==null)ShowPet();else ApplyPet(selected);
            win.Close();
        }),ToolButton("取消",()=>win.Close()));
        PinFooter(dock,body,footer);
        win.ShowDialog();
    }
}
