using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using Microsoft.Data.Sqlite;
using MoChiTodo;

internal static class StudioScenarios
{
    internal static void Check()
    {
        void Expect(bool ok,string why){if(!ok)throw new InvalidOperationException(why);}
        var now=new DateTimeOffset(2026,12,11,14,0,0,TimeSpan.Zero);
        var d=DateOnly.FromDateTime(now.Date);
        Expect(StudioClock.Convert("2026-12-11 02:00","Dateline Standard Time")==now &&
            StudioClock.Convert("2026-12-11 22:00","China Standard Time")==now &&
            StudioClock.Convert("2026-12-11 09:00","Eastern Standard Time")==now &&
            StudioClock.Convert("2026-03-08 02:15","Eastern Standard Time")==null, "AoE, Beijing and ET including DST");
        var plan=new WorkPlan(2,new TimeOnly(9,45),now,"Local",[7,3,1,0]);
        Expect(StudioClock.Alert(plan,now.AddDays(-8))==null && StudioClock.Alert(plan,now.AddDays(-4))==7 &&
            StudioClock.Alert(plan,now.AddDays(-2))==3 && StudioClock.Alert(plan,now.AddHours(-4))==1 && StudioClock.Alert(plan,now)==0,"Deadline checkpoints");
        Expect(MainWindow.CompletionStreak(d,[d,d,d.AddDays(-1),d.AddDays(-3)])==2, "Distinct day streak");
        var stat=MainWindow.NextStats(null,false,123,now);
        stat=MainWindow.NextStats(MainWindow.NextStats(stat,false,123,now),false,123,now);
        Expect(stat.Retry>now && MainWindow.NextStats(stat,true,324,now).Failures==0,"Cooldown and recovery");
        Expect(MainWindow.SubjectBox(2,1,new Point(1,.8))==new Rect(.5,0,.5,1) &&
            MainWindow.SubjectBox(1,2,new Point(0,.1))==new Rect(0,0,1,.5),"Crop bounds");
        Expect(StudioKeys.Actions.Select(x=>x.Default).Distinct().Count()==10 && !StudioKeys.Actions.Any(x=>StudioKeys.Reserved(x.Default)), "Default shortcut set");
        string dir=Path.Combine(Path.GetTempPath(),"mochi-studio-"+Guid.NewGuid().ToString("N"));
        string root=Path.Combine(dir,"app"),copy=Path.Combine(dir,"restored");
        Directory.CreateDirectory(root);
        try
        {
            var options=new AppSettingsStore(root);
            options.Change(s=>{
                s.Studio.Keys["mark"]="Ctrl+B";
                s.Studio.Sessions.Add(new FocusEntry(Guid.NewGuid(),"test",now,1520));
                s.Studio.Themes[d]="sakura";s.Studio.Places["mini"]=new Point(25,300);
                s.Studio.Positions["Artist/WLOP"]="media:8";
                s.Studio.Scenes.Add(new Scene(13,"nord","online"));
            });
            File.WriteAllText(Path.Combine(root,"tasks.json"),JsonSerializer.Serialize(new[]{new TodoTask{Id=Guid.NewGuid(),Text="Test",Plan=plan,PlannedDate=d}}));
            string prefs=Path.Combine(root,"media-preferences.json");
            var value=new MediaPreferences {FavoriteAnime=[new AnimeFavorite{MediaId=8,Title="demo",ImageData=[1,2,3,4]}]};
            File.WriteAllText(prefs,JsonSerializer.Serialize(value));
            PictureCatalog.Read(prefs,true);
            var compact=File.ReadAllText(prefs);
            Expect(!compact.Contains("ImageData") && compact.Contains("Asset"),"No base64 payload after verified migration");
            var imagePath=PictureCatalog.ManifestAssets(root).Single();
            var record=new PictureCatalog.Row("media:8",imagePath,"source","demo",true,true,false);
            PictureCatalog.Update(root,[record,record with {Id="delete"}]);
            PictureCatalog.Update(root,[record with {Title="updated"}]);
            using(var db=new SqliteConnection("Data Source="+Path.Combine(root,PictureCatalog.Database)+";Pooling=False"))
            {
                db.Open(); using var cmd=db.CreateCommand();cmd.CommandText="SELECT count(*) FROM pictures WHERE title='updated' AND liked=1";
                Expect((long)cmd.ExecuteScalar()! == 1,"Incremental index flags");
                cmd.CommandText="SELECT count(*) FROM pictures"; Expect((long)cmd.ExecuteScalar()! == 1,"Index removes obsolete rows");
            }
            string zip=Path.Combine(dir,"transfer.zip");
            DataTransfer.Export(root,zip);
            DataTransfer.Import(copy,zip);
            Expect(PictureCatalog.Read(Path.Combine(copy,"media-preferences.json")).FavoriteAnime.Single().ImageData.SequenceEqual(new byte[]{1,2,3,4}),"Asset transfer");
            var restored=new AppSettingsStore(copy).State.Studio;
            Expect(restored.Sessions.Single().Seconds==1520 && restored.Places["mini"].Y==300 && restored.Themes[d]=="sakura" &&
                restored.Keys["mark"]=="Ctrl+B" && restored.Scenes[0].Hour==13 && restored.Positions["Artist/WLOP"]=="media:8","Settings and stats transfer");
            Expect(JsonSerializer.Deserialize<TodoTask[]>(File.ReadAllText(Path.Combine(copy,"tasks.json")))![0].Plan?.Deadline==now,"Deadline roundtrip");
            File.WriteAllBytes(Path.Combine(copy,imagePath),[3,2,1,4]);
            try{PictureCatalog.Read(Path.Combine(copy,"media-preferences.json"));throw new Exception("Corruption undetected");}catch(InvalidDataException){}
            var history=new MediaHistoryStore(root);
            var pic=history.ImportLocalImage("moving",[7,4,2]);
            var id=pic.Id;history.MoveToArtist(pic,"artist-"+Guid.NewGuid().ToString("N"));
            Expect(new MediaHistoryStore(root).Images.Any(i=>i.Id==id && i.ArtistKey!=null) && history.ReadImage(pic).Length==3,"Folder move preserves original ID");
        }
        finally{Directory.Delete(dir,true);}
        Console.WriteLine("Studio: timezone, deadlines, streak, crop, shortcuts, source cooldown, SQLite, migration, corruption, folder move and restore passed");
    }
}
