using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
namespace MoChiTodo;

public partial class MainWindow
{
    private string libraryPeer="",libraryStatus="";
    private Dictionary<string,string> cloudLibraryVersions=[];
    private DateTimeOffset libraryRetry;
    private bool applyingLibrary;
    private static string HashKey(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    private static string ImageKey(int id,string title,HistoryImage? item) => "image/"+(item?.Origin=="local"?"local"+item.Id.ToString("N"):
        id<0?"b"+(-id):id>0?"a"+id:"t"+HashKey(title));
    private static byte[] Preview(byte[] data)
    {
        if(data.Length==0)return [];
        using var input=new MemoryStream(data);
        var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.DecodePixelWidth=560;bitmap.StreamSource=input;bitmap.EndInit();
        BitmapSource source=bitmap;
        if(bitmap.PixelHeight>720){double scale=720d/bitmap.PixelHeight;source=new TransformedBitmap(bitmap,new System.Windows.Media.ScaleTransform(scale,scale));}
        foreach(int quality in new[]{74,48,28}){
            var encoder=new JpegBitmapEncoder{QualityLevel=quality};encoder.Frames.Add(BitmapFrame.Create(source));
            using var output=new MemoryStream();encoder.Save(output);if(output.Length<105000)return output.ToArray();
        }
        return [];
    }
    private void CaptureLibrary()
    {
        if(applyingLibrary||shelf==null||mediaHistory==null||imagePlaylists==null||!mediaPreferencesAvailable)return;
        try { shelf.Batch(()=>{
            var present=new HashSet<string>();
            var images=mediaHistory.Images.Concat(mediaHistory.WbossPlaylistItems()).DistinctBy(i=>i.Id).ToDictionary(i=>i.Id);
            bool Write(string key,JsonObject data){present.Add(key);return shelf.Put(key,data);}
            bool changed=false;
            string Image(int id,string title,HistoryImage? item=null,AnimeFavorite? favorite=null)
            {
                item??=images.Values.FirstOrDefault(i=>SameAnime(i.MediaId,i.Title,id,title));
                var key=ImageKey(id,title,item);
                if(present.Contains(key))return key;
                var old=shelf.Get(key);
                string page=favorite?.SourcePage??item?.SourcePage??old?["Page"]?.ToString()??"";
                var cover=id < 0 ? WbossCoverSource.Find(page) : null;
                string preview=old?["Preview"]?.ToString()??"";
                bool liked=mediaPreferences.FavoriteAnime.Any(i=>SameAnime(i.MediaId,i.Title,id,title));
                var block=mediaPreferences.BlockedAnime.FirstOrDefault(i=>SameAnime(i.MediaId,i.Title,id,title));
                bool blocked=block!=null;
                if(preview.Length==0 && (!blocked||liked) && (item!=null||favorite!=null)){
                    try{var bytes=favorite?.ImageData is {Length:>0} b?b:item != null ? mediaHistory.ReadImage(item) : throw new IOException();preview=Convert.ToBase64String(Preview(bytes));}
                    catch(Exception ex) when(ex is IOException or NotSupportedException or InvalidOperationException or ArgumentException){}
                }
                var data=new JsonObject{["Title"]=title,["Display"]=item?.DisplayTitle??old?["Display"]?.ToString()??title,["MediaId"]=id,
                    ["Id"]=item?.Id.ToString("N")??old?["Id"]?.ToString()??HashKey(key)[..32],["Page"]=page,["Url"]=cover==null?old?["Url"]?.ToString()??"":"https://ac.huotan.net/"+cover.ImagePath,
                    ["Favorite"]=liked,["Blocked"]=blocked,["Preview"]=preview};
                if(block?.ImageHash is {} hash)data["ImageHash"]=hash;
                changed|=Write(key,data);
                return key;
            }
            foreach(var f in mediaPreferences.FavoriteAnime)Image(f.MediaId,f.Title,favorite:f);
            foreach(var b in mediaPreferences.BlockedAnime)Image(b.MediaId,b.Title);
            foreach(var list in imagePlaylists.State.CustomLists){
                var ids=new JsonArray();foreach(var id in list.ImageIds)if(images.TryGetValue(id,out var item))ids.Add(Image(item.MediaId,item.Title,item));
                changed|=Write("list/"+list.Id.ToString("N"),new JsonObject{["Name"]=list.Name,["Items"]=ids});
            }
            foreach(var text in mediaPreferences.FavoriteQuotes.Select(q=>q.Text).Concat(mediaPreferences.BlockedQuotes).Distinct()){
                var f=mediaPreferences.FavoriteQuotes.FirstOrDefault(q=>q.Text==text);var key="quote/"+HashKey(text);
                changed|=Write(key,new JsonObject{["Text"]=text,["Source"]=f?.Source??shelf.Get(key)?["Source"]?.ToString()??"",
                    ["Favorite"]=f!=null,["Blocked"]=mediaPreferences.BlockedQuotes.Contains(text)});
            }
            foreach(var kind in new[]{"image","quote","list"})foreach(var r in shelf.Items(kind).ToList()){
                if(present.Contains(r.Key))continue;
                if(kind=="list") changed|=shelf.Put(r.Key,null);
                else if(r.Value!["Favorite"]?.GetValue<bool>()==true || r.Value["Blocked"]?.GetValue<bool>()==true){
                    var v=r.Value.DeepClone().AsObject();v["Favorite"]=false;v["Blocked"]=false;changed|=shelf.Put(r.Key,v);
                }
            }
            if(changed)NotifyCatalogSaved();
        }); }catch(Exception e){libraryStatus="共享资料整理失败 · "+e.Message;}
    }
    private bool ReceiveLibrary(List<ShelfRow> rows, string origin)
    {
        if(shelf==null || rows.Count==0)return false;
        var newer=rows.Where(r=>string.CompareOrdinal(r.Version,shelf.VersionOf(r.Key))>0).ToList();
        if(newer.Count==0)return false;
        if(!newer.All(SharedShelf.Valid))throw new InvalidDataException("共享资料无效");
        applyingLibrary=true;
        try{
            var map=new Dictionary<string,Guid>();
            if(mediaHistory!=null&&imagePlaylists!=null&&mediaPreferencesAvailable){
                var allImages=shelf.Items("image").Concat(newer.Where(r=>r.Key.StartsWith("image/"))).GroupBy(r=>r.Key).Select(g=>g.Last());
                foreach(var r in allImages){
                    if(r.Value is not {} v)continue;
                    string title=v["Title"]?.ToString()??"",page=v["Page"]?.ToString()??"";int id=v["MediaId"]?.GetValue<int>()??0;
                    if(!Guid.TryParse(v["Id"]?.ToString(),out var guid))continue;
                    var local=mediaHistory.Images.FirstOrDefault(i=>i.Id==guid || !r.Key.StartsWith("image/local")&&SameAnime(i.MediaId,i.Title,id,title));
                    local??=mediaHistory.ReceivePreview(guid,id,title,page,Convert.FromBase64String(v["Preview"]?.ToString()??""),r.Key.StartsWith("image/local"),v["Display"]?.ToString());
                    if(local!=null)map[r.Key]=local.Id;
                }
                if(newer.Any(r=>r.Key.StartsWith("image/")||r.Key.StartsWith("quote/")) &&
                    !TryChangeMediaPreferences(p=>{
                        foreach(var r in newer){if(r.Value is not {} v)continue;
                            bool liked=v["Favorite"]?.GetValue<bool>()==true,blocked=v["Blocked"]?.GetValue<bool>()==true;
                            if(r.Key.StartsWith("quote/")){
                                string t=v["Text"]?.ToString()??"";if(t.Length==0)continue;
                                p.BlockedQuotes.RemoveAll(s=>s==t);if(blocked)p.BlockedQuotes.Add(t);
                                p.FavoriteQuotes.RemoveAll(f=>f.Text==t);if(liked)p.FavoriteQuotes.Add(new(){Text=t,Source=v["Source"]?.ToString()??"",SavedAt=DateTimeOffset.Now});
                            }
                            if(r.Key.StartsWith("image/")){
                                var image=map.TryGetValue(r.Key,out var imageId)?mediaHistory.Images.FirstOrDefault(i=>i.Id==imageId):null;
                                int id=image?.MediaId??v["MediaId"]!.GetValue<int>();string title=v["Title"]!.ToString();
                                var previousBlock=p.BlockedAnime.FirstOrDefault(b=>SameAnime(b.MediaId,b.Title,id,title));
                                p.BlockedAnime.RemoveAll(b=>SameAnime(b.MediaId,b.Title,id,title));
                                if(blocked)
                                {
                                    string? hash=v["ImageHash"]?.ToString();
                                    p.BlockedAnime.Add(new(){MediaId=id,Title=title,ImageHash=
                                        hash is { Length: 64 } && hash.All(char.IsAsciiHexDigit) ? hash : previousBlock?.ImageHash});
                                }
                                var old=p.FavoriteAnime.FirstOrDefault(f=>SameAnime(f.MediaId,f.Title,id,title));
                                if(!liked && old!=null)p.FavoriteAnime.Remove(old);
                                if(liked && old==null)p.FavoriteAnime.Add(new(){MediaId=id,Title=title,SourcePage=v["Page"]?.ToString()??"",SavedAt=DateTimeOffset.Now,
                                    ImageData=image!=null?mediaHistory.ReadImage(image):Convert.FromBase64String(v["Preview"]?.ToString()??"")});
                            }
                        }
                    }))throw new IOException("无法保存媒体偏好");
                if(newer.Any(r=>r.Key.StartsWith("list/")||r.Key.StartsWith("image/"))) imagePlaylists.Change(s=>{
                    foreach(var r in shelf.Items("list").Concat(newer.Where(r=>r.Key.StartsWith("list/"))).GroupBy(r=>r.Key).Select(g=>g.Last())){
                        if(!Guid.TryParse(r.Key[5..],out var id))continue;var existing=s.CustomLists.Find(l=>l.Id==id);
                        if(r.Value==null){if(existing!=null)s.CustomLists.Remove(existing);if(s.ActiveKey==id.ToString("N"))s.ActiveKey=ImagePlaylistStore.Online;continue;}
                        existing??=new(){Id=id};if(!s.CustomLists.Contains(existing))s.CustomLists.Add(existing);
                        existing.Name=r.Value["Name"]?.ToString()??"我的列表";
                        existing.ImageIds=(r.Value["Items"] as JsonArray??[]).Select(n=>map.GetValueOrDefault(n!.ToString())).Where(g=>g!=Guid.Empty).ToList();
                    }
                    foreach(var r in newer.Where(r=>map.ContainsKey(r.Key))){
                        var id=map[r.Key];if(r.Value?["Favorite"]?.GetValue<bool>()==true){if(!s.FavoriteImageIds.Contains(id))s.FavoriteImageIds.Add(id);}else s.FavoriteImageIds.Remove(id);
                    }
                });
            }
            var knownBefore=newer.Where(r=>shelf.Get(r.Key)!=null).Select(r=>r.Key).ToHashSet();
            shelf.Merge(newer);
            ReportShelf(origin,newer,knownBefore.Contains);
            if(IsSmart && CurrentSmart==null)listFilter=null;TaskListInput.ItemsSource=null;Refresh();UpdateMediaButtons();
            if(currentSaying is {} q && mediaPreferences.BlockedQuotes.Contains(q.Text))_ = LoadSayingAsync(true);
            if(currentAnime is {} a && IsBlockedImage(a)) RefreshAnime_Click(this,new RoutedEventArgs());
            return true;
        }finally{applyingLibrary=false;}
    }
    private void OpenLibrarySetup()
    {
        if(cloudSync?.Session is not {} session)return;
        var panel=new System.Windows.Controls.StackPanel {Margin=new Thickness(16)};
        panel.Children.Add(new System.Windows.Controls.TextBlock {Text="打开当前 Supabase 项目的 SQL Editor，将初始化脚本粘贴到新查询并点击 Run。设备会自动重新连接。",TextWrapping=TextWrapping.Wrap});
        var dialog=ToolWindow("启用云资料库",panel);
        dialog.SizeToContent=SizeToContent.Height;dialog.MinHeight=0;
        var project=new Uri(session.Project);
        if(project.Host.EndsWith(".supabase.co",StringComparison.OrdinalIgnoreCase))
        {
            var address=new System.Windows.Controls.TextBox{Text="https://supabase.com/dashboard/project/"+Uri.EscapeDataString(project.Host.Split('.')[0])+"/sql/new",IsReadOnly=true};
            Field(panel,"当前项目的 SQL Editor 地址",address);
        }
        panel.Children.Add(ToolButton("复制初始化脚本",()=>{
            try{
                using var stream=typeof(MainWindow).Assembly.GetManifestResourceStream("MoChiTodo.mochi_library.sql")??throw new IOException("未找到初始化脚本");
                using var reader=new StreamReader(stream);Clipboard.SetText(reader.ReadToEnd());
                libraryRetry=DateTimeOffset.MinValue;MessageBox.Show(dialog,"已复制，可在 SQL Editor 粘贴运行。");
            }catch(Exception e){MessageBox.Show(dialog,e.Message);}
        }));
        dialog.ShowDialog();
    }

    private enum LibraryExchange { Complete, More, Deferred }

    private async Task<LibraryExchange> ExchangeLibrary(CloudSync cloud, bool fromCloudDialog)
    {
        if (appSettings?.State.SyncLibrary == false) return LibraryExchange.Complete;
        if (!CloudExchangeAvailable || shelf == null || cloud.Session is not { } session ||
            DateTimeOffset.UtcNow < libraryRetry || (!fromCloudDialog && ModalBlocksSync))
            return LibraryExchange.Deferred;
        FlushFeedbackLibrary();
        string peer=session.Project+"/"+session.UserId;
        if(peer!=libraryPeer){cloudLibraryVersions=[];libraryPeer=peer;}
        try{
            var packet=shelf.Packet(cloudLibraryVersions);
            var reply=await cloud.ExchangeLibraryAsync(session,packet);
            if (appSettings?.State.SyncLibrary == false) return LibraryExchange.Complete;
            if (!CloudExchangeAvailable || cloud.Session?.UserId != session.UserId ||
                (!fromCloudDialog && ModalBlocksSync) || dragAdorner is not null) return LibraryExchange.Deferred;
            if(ReceiveLibrary(reply.Rows,"云端接收"))phoneSync?.Changes.Advance();
            ReportShelf("云端发送",packet.Rows.Where(r=>reply.Known.GetValueOrDefault(r.Key)==r.Version),cloudLibraryVersions.ContainsKey);
            if(reply.Rows.Count+packet.Rows.Count>0) HealthLog.Note($"云资料库  发送 {packet.Rows.Count} 接收 {reply.Rows.Count} 其中移除 {reply.Rows.Count(x=>x.Value==null)}");
            bool sent=packet.Rows.Any(r=>reply.Known.GetValueOrDefault(r.Key)==r.Version);
            if(sent)_=CloudWakeListener.PublishAsync(session,true);
            cloudLibraryVersions=reply.Known;
            libraryStatus="";
            if (shelf.Packet(cloudLibraryVersions).Rows.Count > 0 || reply.Rows.Count == 8)
                return LibraryExchange.More;
            if (appSettings?.State.SyncTasks == false) cloud.RememberLibrarySuccess();
            return LibraryExchange.Complete;
        }catch(HttpRequestException ex) when(ex.StatusCode==HttpStatusCode.NotFound){HealthLog.Note("云资料库尚未初始化 HTTP 404",ex);libraryStatus="云资料库待初始化 · 运行 mochi_library.sql";libraryRetry=DateTimeOffset.UtcNow.AddMinutes(1);}
        catch(Exception ex){HealthLog.Note("资料库同步失败",ex);libraryStatus="云资料库稍后重试";libraryRetry=DateTimeOffset.UtcNow.AddSeconds(30);}
        return LibraryExchange.Deferred;
    }
}
