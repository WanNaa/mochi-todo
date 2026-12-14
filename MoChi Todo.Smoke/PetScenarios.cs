using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MoChiTodo;

internal static class PetScenarios
{
    internal static void Run(MainWindow main)
    {
        var binding=BindingFlags.Instance|BindingFlags.NonPublic;
        void Check(bool ok,string name){if(!ok)throw new Exception(name);}
        void Until(Func<bool> ready)
        {
            var frame=new DispatcherFrame();
            var limit=DateTime.UtcNow.AddSeconds(6);
            var clock=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(15)};
            clock.Tick+=(_,_)=>{if(ready()||DateTime.UtcNow>limit)frame.Continue=false;};
            clock.Start();Dispatcher.PushFrame(frame);clock.Stop();
            Check(ready(),"Timed out playing pet");
        }
        var packages=PetPackage.Discover();
        var view=(MenuItem)main.FindName("ViewMenu");
        view.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent,view));
        var menu=view.Items.OfType<MenuItem>().Single(m=>m.Header?.ToString()=="桌宠");
        var choices=menu.Items.OfType<MenuItem>().Where(x=>x.IsCheckable).ToArray();
        Check(choices.Length==packages.Length,"View menu missing pets");
        var playerField=typeof(MainWindow).GetField("petPlayer",binding)!;
        var winField=typeof(MainWindow).GetField("pet",binding)!;
        PetPlayer? Player()=>(PetPlayer?)playerField.GetValue(main);
        // Keep the player in a separate hidden surface, without changing the user's desktop.
        var host=new Window{ShowInTaskbar=false};
        winField.SetValue(main,host);
        try
        {
            for(int i=1;i<packages.Length;i++)
            {
                var p=packages[i];
                var atlas=new PetFrames(p.Sheet!);
                int count=0;
                foreach(var row in Enum.GetValues<PetMotion>())
                    for(int col=0;col<PetFrames.Timing[(int)row].Length;col++)
                    {
                        BitmapSource frame=atlas[row,col];
                        var raw=new byte[192*208*4];
                        frame.CopyPixels(raw,192*4,0);
                        Check(frame.IsFrozen && frame.PixelWidth==192 && frame.PixelHeight==208 &&
                            Enumerable.Range(0,192*208).Any(k=>raw[k*4+3]>100),$"{p.Name} empty frame {row}, {col}");
                        count++;
                    }
                var previous=Player();
                choices[i].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,choices[i]));
                Until(()=>Player()!=previous && Player()!=null);
                var player=Player()!;
                Check(host.Title==p.Name && new AppSettingsStore().State.Studio.PetId==p.Id,"Choice did not persist");
                var image=((Grid)host.Content).Children.OfType<Image>().Single();
                var initial=image.Source;
                Until(()=>!ReferenceEquals(initial,image.Source));
                player.SetLoop(PetMotion.Review);
                player.Gesture(PetMotion.Left);
                Check(player.Motion==PetMotion.Left,"Drag left");
                player.Gesture(PetMotion.Right);
                Check(player.Motion==PetMotion.Right,"Drag right");
                typeof(MainWindow).GetMethod("PetJump",binding)!.Invoke(main,null);
                Check(player.Motion==PetMotion.Jump,"Complete task");
                Until(()=>player.Motion==PetMotion.Idle || player.Motion==PetMotion.Review);
                Console.WriteLine($"Pet {p.Name}: {count} visible frames, animated playback, switch, drag, jump, resume and save passed");
            }
            choices[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,choices[0]));
            Check(Player()==null && host.Content is Canvas && host.Title=="糯米团子","Return to built-in");
            Check(PetPackage.Selected([PetPackage.Mochi],new StudioOptions{PetId="missing"})==PetPackage.Mochi,"Fallback for missing pet");
        }
        finally{Player()?.Dispose();winField.SetValue(main,null);host.Close();main.SaveStudio(s=>s.Pet=false);}
    }
}
