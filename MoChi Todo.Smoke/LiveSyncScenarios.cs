using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using MoChiTodo;

internal static class LiveSyncScenarios
{
    public static async Task Run(string scratch)
    {
        var folder = Path.Combine(scratch, "live-sync");
        Directory.CreateDirectory(Path.Combine(folder,"cloud-sync"));
        var task = new TodoTask { Id = Guid.NewGuid(), Text = "标题", Note = "备注" };
        var binding = new CloudBinding("https://example.supabase.co", "test", "test@example.test", "test", DateTimeOffset.UtcNow);
        File.WriteAllText(Path.Combine(folder,"cloud-sync","account.json"),JsonSerializer.Serialize(binding));
        var cloud = new CloudSync(folder);
        cloud.SaveLedger(new CloudLedger(new() { [task.Id] = new("first",task) }, new()));
        var offline = TaskWorkspace.Clone(task); offline.Text = "离线修改";
        var reopened = new CloudSync(folder);
        var edits = reopened.Plan([offline]);
        if(edits.Count != 1 || edits[0].Base != "first") throw new Exception("Offline edit lost after restart");

        var remote = TaskWorkspace.Clone(task); remote.Note = "另一设备的备注";
        var merged = reopened.Merge([offline],[task],[],new CloudReply([new("second",remote)],[],[]));
        if (merged.Tasks.Single() is not { Text: "离线修改", Note: "另一设备的备注" } || merged.Ledger.Conflicts.Count != 0)
            throw new Exception("Incoming notification overwrote a concurrent edit");
        reopened.SaveLedger(merged.Ledger);
        if (reopened.Plan(merged.Tasks).Single().Base != "second") throw new Exception("Rebase was not queued");
        var acknowledged = reopened.Merge(merged.Tasks,merged.Tasks,reopened.Plan(merged.Tasks),
            new CloudReply([new("third",merged.Tasks.Single())],[],[]));
        reopened.SaveLedger(acknowledged.Ledger);
        if(reopened.Plan(acknowledged.Tasks).Count != 0) throw new Exception("A pull echoed back as an upload");
        var secondLocal = TaskWorkspace.Clone(acknowledged.Tasks[0]); secondLocal.Text = "我的标题";
        var competing = TaskWorkspace.Clone(acknowledged.Tasks[0]); competing.Text = "对方标题";
        var collision = reopened.Merge([secondLocal],acknowledged.Tasks,[],new CloudReply([new("fourth",competing)],[],[]));
        if (collision.Ledger.Conflicts.Count != 1 || collision.Tasks[0].Text != secondLocal.Text)
            throw new Exception("Same-field conflict was not preserved");

        using var reservation = new TcpListener(IPAddress.Loopback,0);
        reservation.Start();
        var port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();
        var items=new List<TodoTask>();
        PhoneSyncServer? server=null;
        server = new PhoneSyncServer(folder,(request,_) =>
        {
            var reply = PhoneTaskSync.Apply(items,request,DateTimeOffset.Now,()=>server!.Changes.Advance());
            return Task.FromResult<string?>(PhoneSyncServer.Serialize(reply with { ChangeToken=server!.Changes.Current }));
        });
        await server.StartAsync(port);
        try
        {
            string pairing = server.PairingCode(IPAddress.Loopback,port);
            using var info=JsonDocument.Parse(Convert.FromBase64String(pairing.Substring("mochi1:".Length)));
            var root=info.RootElement;
            string pin=root.GetProperty("Fingerprint").GetString()!;
            using var client = new HttpClient(new HttpClientHandler { UseProxy=false,
                ServerCertificateCustomValidationCallback=(_,cert,_,_)=>cert?.GetCertHashString(HashAlgorithmName.SHA256)==pin })
                { BaseAddress=new Uri($"https://127.0.0.1:{port}"),Timeout=TimeSpan.FromSeconds(5) };
            string version=server.Changes.Current;
            string url="/mochi/v1/changes?since="+version;
            using var denied=await client.GetAsync(url);
            if(denied.StatusCode != HttpStatusCode.Unauthorized) throw new Exception("LAN change feed requires pairing");
            client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",root.GetProperty("Token").GetString());
            if (await client.GetStringAsync("/mochi/v1/scope") != "3") throw new Exception("LAN scope negotiation failed");
            var waiting=client.GetStringAsync(url);
            var newTask = new TodoTask { Id=Guid.NewGuid(),Text="局域网测试" };
            using var body=new StringContent(JsonSerializer.Serialize(new PhoneTaskRequest([new(newTask.Id,null,newTask)])),Encoding.UTF8,"application/json");
            using var response=await client.PostAsync("/mochi/v1/sync",body);
            response.EnsureSuccessStatusCode();
            var reply=JsonSerializer.Deserialize<PhoneTaskReply>(await response.Content.ReadAsByteArrayAsync())!;
            string changed=await waiting;
            if(changed==version || changed!=reply.ChangeToken || reply.Tasks.Single().Task.Id!=newTask.Id ||
                await client.GetStringAsync(url)!=changed) throw new Exception("Missed LAN change around subscription");
            Console.WriteLine("Offline replay, concurrent edits, echo suppression, and authenticated LAN wake passed");
        }
        finally { await server.StopAsync(); }
    }
}
