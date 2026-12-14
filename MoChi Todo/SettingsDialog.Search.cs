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

public sealed partial class SettingsDialog
{
    private static readonly (string Property,string Label)[][] Defaults=[
        [("CloseToTray","关闭窗口时收进托盘"),("AlwaysOnTop","窗口置顶"),("RememberWindowBounds","记住窗口位置与大小"),("CompactMode","紧凑模式"),("DefaultTaskView","默认任务视图"),("QuickAddHotkey","全局快速添加"),("HotkeyModifiers","录制快捷键"),("HotkeyCode","录制快捷键")],
        [("DefaultTaskList","默认清单"),("DefaultDate","默认计划日期"),("DefaultReminder","为有计划日期的新待办设置提醒"),("DefaultReminderMinute","默认提醒时间"),("QuietHours","启用勿扰时段"),("QuietStart","勿扰开始"),("QuietEnd","勿扰结束"),("ReminderSound","提醒声音"),("ShowReminderText","通知显示任务正文"),("CardTime","时间显示")],
        [("QuoteAutoUpdate","自动更新一言"),("QuoteIntervalMinutes","更新间隔"),("DisabledSources","在线图源"),("EnabledArtistSources","在线图源")],
        [("Brightness","明暗模式"),("ThemeKey","一键主题"),("WindowOpacityPercent","窗口透明度"),("InterfaceScalePercent","界面与字体大小"),("BannerHeight","横幅高度")],
        [("DailyBackup","有改动时自动备份"),("BackupVersions","保留版本"),("ImageCleanupDays","定期清理"),("CloudSyncMinute","同步时间")]
    ];
    private static readonly string[][] More=[
        ["桌宠画廊与设置","开机时启动","快捷键"],
        ["工作日与专注","任务与提醒"],
        ["切换间隔","当前播放列表","添加图源","管理播放列表","收藏与画师","自动切换图片","图源偏好"],
        ["布局与配色","主题","动画"],
        ["诊断与存储","同步","备份","图片存储占用","导出数据包","导入数据包","打开图片文件夹","手机同步","本机同步范围"]
    ];
    private void AddNavigationTools(Grid root)
    {
        var box=new TextBox{Width=156,MinHeight=30,ToolTip="搜索设置",VerticalContentAlignment=VerticalAlignment.Center};
        var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top};
        var go=Button("搜索","#F6F0FB","#725D80");row.Children.Add(box);row.Children.Add(go);root.Children.Add(row);
        void Search()
        {
            string word=box.Text.Trim();if(word.Length==0){box.Focus();return;}
            var menu=new ContextMenu{PlacementTarget=box,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
            for(int k=0;k<sections.Length;k++)
            {
                int page=k;
                foreach(var label in Defaults[k].Select(x=>x.Label).Concat(More[k]).Distinct().Where(s=>s.Contains(word,StringComparison.OrdinalIgnoreCase)))
                {
                    var item=new MenuItem{Header=$"{sections[k].Content}    {label}"};
                    item.Click+=(_,_)=>{
                        ShowSection(page);
                        Dispatcher.InvokeAsync(()=>{
                            var text=label=="动画"?"布局与配色":label;
                            var match=Walk(content).OfType<FrameworkElement>().FirstOrDefault(x=>x switch{
                                TextBlock t=>t.Text.Contains(text), ContentControl c=>c.Content is string s && s.Contains(text),_=>false});
                            if(match!=null){match.BringIntoView();if(match.Focusable)match.Focus();}
                        },DispatcherPriority.Loaded);
                    };menu.Items.Add(item);
                }
            }
            if(menu.Items.Count==0)menu.Items.Add(new MenuItem{Header="没有匹配的设置",IsEnabled=false});
            menu.IsOpen=true;
        }
        go.Click+=(_,_)=>Search();box.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Enter){Search();e.Handled=true;}};
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.Control){box.Focus();box.SelectAll();e.Handled=true;}};
        var reset=Button("恢复默认值  ▾","#F6F0FB","#725D80");
        Grid.SetRow(reset,2);reset.HorizontalAlignment=HorizontalAlignment.Left;reset.Margin=new Thickness(0,13,0,0);root.Children.Add(reset);
        reset.Click+=(_,_)=>{
            var menu=new ContextMenu{PlacementTarget=reset};
            var labels=Defaults[selectedSection].Select(x=>x.Label);
            if(selectedSection==2)labels=labels.Concat(["自动切换图片","切换间隔"]);
            foreach(var name in labels.Distinct().Prepend("本页全部偏好"))
            {
                var item=new MenuItem{Header=name};item.Click+=(_,_)=>Reset(name);menu.Items.Add(item);
            }
            menu.IsOpen=true;
        };
    }
    private static IEnumerable<DependencyObject> Walk(DependencyObject parent)
    {
        foreach(var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {yield return child;foreach(var nested in Walk(child))yield return nested;}
    }
    private void Reset(string label)
    {
        bool all=label=="本页全部偏好";
        var selected=Defaults[selectedSection].Where(x=>all||x.Label==label).ToArray();
        var names=string.Join("、",selected.Select(x=>x.Label).Distinct());
        if(selectedSection==2 && all)names+="、自动切换图片、切换间隔";
        if(MessageBox.Show(this,$"恢复{(names.Length==0?label:names)}的默认值？","恢复设置",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
        finishBannerEdit?.Invoke();finishBannerEdit=null;
        var fresh=new AppSettings();
        ChangeSettings(s=>{
            foreach(var (property,_) in selected)
            {
                var info=typeof(AppSettings).GetProperty(property)!;
                info.SetValue(s,info.GetValue(fresh));
                if(property=="ImageCleanupDays")s.ScheduleImageCleanup(fresh.ImageCleanupDays,DateTimeOffset.Now);
                if(property=="CloudSyncMinute")s.SetCloudSyncTime(fresh.CloudSyncMinute,DateTime.Now);
            }
        },true);
        if(selectedSection==2 && playlists!=null)
        {
            if(all||label=="自动切换图片")ChangePlaylist(s=>s.AutoAdvance=true);
            if(all||label=="切换间隔")ChangePlaylist(s=>{s.IntervalMinutes=30;s.WbossIntervalMinutes=WbossCoverSource.DefaultIntervalMinutes;});
        }
        if(selected.Any(x=>x.Item1=="CloudSyncMinute"))main?.CloudScheduleChanged();
        ShowSection(selectedSection);
    }
    private void ExtraActions(int section)
    {
        if(main==null)return;
        var link=Button(new[]{"桌宠画廊与设置","工作日与专注","收藏与画师","布局与配色","诊断与存储"}[section],"#F6F0FB","#725D80");
        link.HorizontalAlignment=HorizontalAlignment.Left;link.Margin=new Thickness(0,12,0,0);
        link.Click+=(_,_)=>{
            switch(section){
                case 0:main.PetGallery(this);break;
                case 1:main.WorkOptions(this);break;
                case 2:main.PhotoTools(this);break;
                case 3:main.Design(this);break;
                case 4:main.Diagnostics(this);break;
            }
        };
        content.Children.Add(link);
    }
}
