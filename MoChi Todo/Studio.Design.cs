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
    private readonly HashSet<Window> trackedWindows=[];
    internal void RememberDialog(Window w)
    {
        var key=w switch
        {
            SettingsDialog=>"设置", PlaylistImageViewer=>"看图", ImagePlaylistDialog=>"播放列表", MediaLibraryDialog=>"历史",
            _ when w.Title is "任务日历" or "任务看板" or "每日时间轴" or "桌宠画廊" or "收藏与画师" or "诊断与存储" or "照片墙" or "布局与配色"=>w.Title,_=>""
        };
        if(key=="" || !trackedWindows.Add(w))return;
        if(Studio.Windows.TryGetValue(key,out var r) && !r.IsEmpty && r.Width>=300 && r.Height>=220 && r.Width<16000 && r.Height<12000 &&
            double.IsFinite(r.X) && double.IsFinite(r.Y))
        {
            w.Left=r.Left;w.Top=r.Top; var area=MonitorArea(w);
            w.Width=Math.Min(r.Width,area.Width);w.Height=Math.Min(r.Height,area.Height);
            ClampToScreen(w);
        }
        w.Closed+=(_,_)=>{
            trackedWindows.Remove(w);var bounds=w.RestoreBounds;
            if(!exitRequested && !importing && !bounds.IsEmpty && bounds.Width>0 && bounds.Height>0 && w.WindowStyle!=WindowStyle.None &&
               Studio.Windows.GetValueOrDefault(key)!=bounds)SaveStudio(s=>s.Windows[key]=bounds);
        };
    }
    internal static readonly string[] Blocks=["横幅","一言","输入区","筛选栏"];
    private IEnumerable<string> LayoutOrder()=>Studio.Modules.Concat(Blocks).Where(Blocks.Contains).Distinct();
    private void ApplyModules()
    {
        if(AnimeBanner==null || RootGrid.RowDefinitions.Count<6)return;
        var hidden=Studio.HideModules;
        bool compact=appSettings?.State.CompactMode==true || presenting;
        bool banner=!compact&&!hidden.Contains("横幅"), quote=!compact&&!hidden.Contains("一言");
        if(QuoteCard.Parent is Panel p && p==MediaFooter)
        {
            MediaFooter.Children.Remove(QuoteCard);RootGrid.Children.Add(QuoteCard);
            QuoteCard.Margin=new Thickness(0,0,0,12);
            MediaFooter.Margin=new Thickness(0,0,0,8);
            RootGrid.RowDefinitions.Insert(5,new RowDefinition{Height=GridLength.Auto});
            foreach(UIElement child in RootGrid.Children)
            {
                if(Grid.GetRow(child)==5)Grid.SetRow(child,6);
                if(Grid.GetRowSpan(child)==6)Grid.SetRowSpan(child,7);
            }
        }
        QuoteCard.Visibility=quote?Visibility.Visible:Visibility.Collapsed;
        TaskComposer.Visibility=hidden.Contains("输入区")?Visibility.Collapsed:Visibility.Visible;
        TaskFilters.Visibility=hidden.Contains("筛选栏")?Visibility.Collapsed:Visibility.Visible;
        if(RootGrid.RowDefinitions.Count!=7)return;
        var rows=RootGrid.RowDefinitions;
        var order=LayoutOrder().ToArray();
        int i=1;
        foreach(string block in order)
        {
            var el=block switch {"横幅"=>(UIElement)AnimeBanner,"一言"=>QuoteCard,"输入区"=>TaskComposer,_=>TaskFilters};
            if(block=="横幅")
            {
                int old=rows.IndexOf(BannerRow);
                if(old!=i){rows.RemoveAt(old);rows.Insert(i,BannerRow);}
                BannerRow.Height=banner?new GridLength(9,GridUnitType.Star):new GridLength(0);
                Grid.SetRow(MediaFooter,i+1);
            }
            Grid.SetRow(el,i); i+=block=="横幅"?2:1;
        }
    }
    internal static readonly string[] MenuActions=["开始专注…","截止时间与安排…","查看完整时间…","复制为新待办","这条待办的操作记录…","设为今天","改到明天","改到下周","清除计划日期","高级重复…","设置提醒…","移到清单","优先级","图片信息…","左右对比…","幻灯片播放…","图片另存为…","复制图片","适合窗口","实际大小"];
    internal void CustomizeMenu(ContextMenu menu)
    {
        foreach(var item in menu.Items.OfType<MenuItem>().ToList())
        {
            string name=item.Header?.ToString()??"";
            if(!MenuActions.Contains(name))continue;
            item.Visibility=Studio.HideActions.Contains(name)?Visibility.Collapsed:Visibility.Visible;
            if(Studio.TopActions.Contains(name)){menu.Items.Remove(item);menu.Items.Insert(0,item);}
        }
        bool prior=false;Separator? last=null;
        foreach(var it in menu.Items.OfType<UIElement>())
        {
            if(it is Separator s){s.Visibility=prior?Visibility.Visible:Visibility.Collapsed;if(prior)last=s;prior=false;}
            else if(it.Visibility==Visibility.Visible){prior=true;last=null;}
        }
        if(last!=null)last.Visibility=Visibility.Collapsed;
    }
    private Color? sampled;
    private static Color ParseColor(string text)=>(Color)ColorConverter.ConvertFromString(text);
    internal static double Contrast(string a,string b)
    {
        double L(Color c)
        {
            double V(double n)=>n<=.04045?n/12.92:Math.Pow((n+.055)/1.055,2.4);
            return .2126*V(c.R/255d)+.7152*V(c.G/255d)+.0722*V(c.B/255d)+.05;
        }
        var x=L(ParseColor(a));var y=L(ParseColor(b));return Math.Max(x,y)/Math.Min(x,y);
    }
    internal static string Legible(string background)=>Contrast(background,"#FFFFFF")>Contrast(background,"#111111")?"#FFFFFF":"#111111";
    private ThemePalette Recolor(ThemePalette p)
    {
        string Pick(string key,string fallback)=>Studio.Colors.TryGetValue(key,out var val)&&val is {Length:7} && val[0]=='#' && val.Skip(1).All(Uri.IsHexDigit)?val:fallback;
        var soft=Pick("选中背景",p.Soft);
        var accent=Pick("强调色",p.Accent);var bg=Pick("背景",p.Base);var text=Pick("正文",p.Text);
        if(Studio.AutoColor && sampled is {} c)accent=$"#{c.R:X2}{c.G:X2}{c.B:X2}";
        if(Contrast(text,bg)<4.5)text=Legible(bg);
        string surface=Contrast(p.Surface,text)>=4.5?p.Surface:bg;
        return p with { Base=bg,Surface=surface,Text=text,Muted=text,Border=Pick("边框",p.Border),Accent=accent,
            AccentStrong=Contrast(accent,bg)>=4.5?accent:text,OnAccent=Legible(accent),
            Soft=Contrast(text,soft)>=4.5?soft:surface,Quote=Contrast(text,p.Quote)>=4.5?p.Quote:surface };
    }
    private void ToneFrom(BitmapSource source)
    {
        try
        {
            var sample=new FormatConvertedBitmap(new TransformedBitmap(source,new ScaleTransform(24d/source.PixelWidth,24d/source.PixelHeight)),PixelFormats.Bgra32,null,0);
            var pixels=new byte[sample.PixelWidth*sample.PixelHeight*4];sample.CopyPixels(pixels,sample.PixelWidth*4,0);
            var colors=Enumerable.Range(0,pixels.Length/4).Select(i=>Color.FromRgb(pixels[4*i+2],pixels[4*i+1],pixels[4*i]))
                .OrderByDescending(c=>Math.Max(c.R,Math.Max(c.G,c.B))-Math.Min(c.R,Math.Min(c.G,c.B))).Take(128).ToArray();
            sampled=Color.FromRgb((byte)colors.Average(x=>x.R),(byte)colors.Average(x=>x.G),(byte)colors.Average(x=>x.B));
            ThemeManager.Apply(ThemeManager.Active.Key,appSettings?.State.Brightness);
        }catch(Exception ex){HealthLog.Note("图片取色",ex);}
    }
    internal void ApplyDesign()
    {
        if(Application.Current!=null)Application.Current.Resources["MoChiPopupMotion"]=Studio.Motion==2 && SystemParameters.ClientAreaAnimation ? System.Windows.Controls.Primitives.PopupAnimation.Fade:System.Windows.Controls.Primitives.PopupAnimation.None;
        ThemeManager.Custom=Studio.AutoColor||Studio.Colors.Count>0?Recolor:null;
        if(Studio.AutoColor && AnimeImage.Fill is ImageBrush{ImageSource:BitmapSource b}) ToneFrom(b);
        ThemeManager.Apply(ThemeManager.Active.Key,appSettings?.State.Brightness);
        ApplyCompactMode();
    }
    internal void Design(Window? owner=null)
    {
        var body=new StackPanel{Margin=new Thickness(18)};
        var dock=new DockPanel();
        var win=ToolWindow("布局与配色",dock,540);win.Owner=owner??this;
        body.Children.Add(Line("主界面",18));
        var blocks=new StackPanel();body.Children.Add(blocks);
        foreach(var name in LayoutOrder())
        {
            var row=Bar();row.Tag=name;
            var tick=Tick(name,!Studio.HideModules.Contains(name));tick.Width=120;row.Children.Add(tick);
            void Move(int index){blocks.Children.Remove(row);blocks.Children.Insert(Math.Clamp(index,0,blocks.Children.Count),row);}
            row.Children.Add(ToolButton("↑",()=>Move(blocks.Children.IndexOf(row)-1)));row.Children.Add(ToolButton("↓",()=>Move(blocks.Children.IndexOf(row)+1)));
            var drag=Line("⠿  拖动排序");drag.Cursor=Cursors.SizeAll;
            drag.MouseMove+=(_,e)=>{if(e.LeftButton==MouseButtonState.Pressed)DragDrop.DoDragDrop(drag,new DataObject("mochi-block",name),DragDropEffects.Move);};
            row.Children.Add(drag);row.AllowDrop=true;
            row.Drop+=(_,e)=>{
                if(e.Data.GetData("mochi-block") is not string id)return;
                var old=blocks.Children.OfType<WrapPanel>().FirstOrDefault(r=>r.Tag as string==id);
                if(old==null||old==row)return;
                int pos=blocks.Children.IndexOf(row);blocks.Children.Remove(old);blocks.Children.Insert(pos,old);
            };
            blocks.Children.Add(row);
        }
        var effect=Options("关闭","轻微","标准");effect.SelectedIndex=Studio.Motion;Field(body,"动画强度",effect);
        var auto=Tick("从当前横幅提取强调色",Studio.AutoColor);body.Children.Add(auto);
        var boxes=new Dictionary<string,TextBox>();
        foreach(var name in new[]{"背景","正文","边框","强调色","选中背景"})
        {
            var input=new TextBox{Text=Studio.Colors.GetValueOrDefault(name,""),Width=126};
            boxes[name]=input;
            var label=Line(name);label.Width=80;
            var pick=ToolButton("选择颜色",()=>{
                using var dialog=new System.Windows.Forms.ColorDialog{FullOpen=true};
                if(dialog.ShowDialog()==System.Windows.Forms.DialogResult.OK)input.Text=$"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
            });
            body.Children.Add(Bar(label,input,pick,ToolButton("默认",()=>input.Clear())));
        }
        body.Children.Add(Line("右键菜单",18));
        var actions=new Dictionary<string,ComboBox>();
        foreach(string name in MenuActions){
            var pick=Options("显示","置顶","隐藏");pick.Width=105;pick.SelectedIndex=Studio.HideActions.Contains(name)?2:Studio.TopActions.Contains(name)?1:0;
            var label=Line(name);label.Width=210;body.Children.Add(Bar(label,pick));actions[name]=pick;
        }
        var footer=Bar(ToolButton("应用",()=>{
            var colors=boxes.Where(x=>!string.IsNullOrWhiteSpace(x.Value.Text)).ToDictionary(x=>x.Key,x=>x.Value.Text.Trim());
            if(colors.Values.Any(x=>x.Length!=7||x[0]!='#'||!x.Skip(1).All(Uri.IsHexDigit))){MessageBox.Show(win,"颜色格式为 #RRGGBB。");return;}
            SaveStudio(s=>{
                var rows=blocks.Children.OfType<WrapPanel>();
                s.Modules=rows.Select(x=>(string)x.Tag).ToList();
                s.HideModules=rows.Where(x=>((CheckBox)x.Children[0]).IsChecked!=true).Select(x=>(string)x.Tag).ToList();
                s.Motion=effect.SelectedIndex;s.Colors=colors;s.AutoColor=auto.IsChecked==true;
                s.HideActions=actions.Where(x=>x.Value.SelectedIndex==2).Select(x=>x.Key).ToList();
                s.TopActions=actions.Where(x=>x.Value.SelectedIndex==1).Select(x=>x.Key).ToList();
            });ApplyDesign();sceneId=null;ApplyScene();win.Close();
        }),ToolButton("恢复布局和配色",()=>{SaveStudio(s=>{s.Modules.Clear();s.HideModules.Clear();s.Colors.Clear();s.AutoColor=false;s.HideActions.Clear();s.TopActions.Clear();s.Motion=2;});ApplyDesign();win.Close();}));
        PinFooter(dock,body,footer);
        win.ShowDialog();
    }
}
