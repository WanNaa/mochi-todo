using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MoChiTodo;

internal sealed record ShelfRow(string Key, string Version, JsonObject? Value);
internal sealed record ShelfPacket(Dictionary<string,string> Known, List<ShelfRow> Rows);
internal sealed class SharedShelf
{
    private readonly string path;
    private Dictionary<string,ShelfRow> state;
    internal SharedShelf(string root)
    {
        path = Path.Combine(root, "shared-library-v1.json");
        state = File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string,ShelfRow>>(File.ReadAllText(path))
            ?? throw new InvalidDataException("资料库为空") : [];
        if(state.Any(p=>p.Value==null || p.Key!=p.Value.Key || !Valid(p.Value)))throw new InvalidDataException("共享资料格式无效");
    }
    internal string? VersionOf(string key)=>state.GetValueOrDefault(key)?.Version;
    private bool batching;
    internal void Batch(Action action)
    {
        if(batching){action();return;}
        var original=state;batching=true;
        try{action();if(!ReferenceEquals(original,state))Persist(state);}
        catch{state=original;throw;}
        finally{batching=false;}
    }
    private void Persist(Dictionary<string,ShelfRow> next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path+".tmp",JsonSerializer.Serialize(next)); File.Move(path+".tmp",path,true);
    }
    internal IEnumerable<ShelfRow> Items(string kind) => state.Values.Where(r => r.Key.StartsWith(kind + "/",StringComparison.Ordinal) && r.Value != null);
    internal JsonObject? Get(string key) => state.GetValueOrDefault(key)?.Value;
    internal bool Put(string key, JsonObject? value)
    {
        var old = state.GetValueOrDefault(key);
        if (JsonNode.DeepEquals(old?.Value,value)) return false;
        long previous = old == null ? 0 : long.Parse(old.Version[..13],System.Globalization.CultureInfo.InvariantCulture);
        long ms = Math.Max(previous+1,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return Merge([new(key,ms.ToString("D13",System.Globalization.CultureInfo.InvariantCulture)+"_"+Guid.NewGuid().ToString("N"), value)]);
    }
    internal ShelfPacket Packet(Dictionary<string,string>? known)
    {
        var rows = state.Values.Where(r => string.CompareOrdinal(r.Version,known?.GetValueOrDefault(r.Key))>0)
            .OrderBy(r=>r.Key,StringComparer.Ordinal).Take(8).ToList();
        return new(state.ToDictionary(p=>p.Key,p=>p.Value.Version),rows);
    }
    internal static bool Valid(ShelfRow row) => row is {Key.Length: > 2 and <= 120,Version.Length:46} &&
        System.Text.RegularExpressions.Regex.IsMatch(row.Key,@"^(smart|image|quote|list)/[a-zA-Z0-9_-]+$") &&
        System.Text.RegularExpressions.Regex.IsMatch(row.Version,@"^[0-9]{13}_[a-f0-9]{32}$") &&
        (row.Value?.ToJsonString().Length ?? 0)<=160000;
    internal bool Merge(IEnumerable<ShelfRow> rows)
    {
        var next = new Dictionary<string,ShelfRow>(state);
        bool changed=false;
        foreach(var row in rows)
        {
            if(!Valid(row)) throw new InvalidDataException("共享资料条目格式无效");
            if(string.CompareOrdinal(row.Version,next.GetValueOrDefault(row.Key)?.Version)<=0) continue;
            next[row.Key]=row; changed=true;
        }
        if(!changed) return false;
        if(!batching)Persist(next);
        state=next;
        return true;
    }
}
