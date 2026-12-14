using System;
using System.Collections.Generic;
using System.Linq;

namespace MoChiTodo;

internal sealed class FolderCatalog
{
    private readonly Dictionary<string, string> marks = new(StringComparer.OrdinalIgnoreCase);
    public FolderCatalog(IEnumerable<string> values)
    {
        foreach (var line in values)
        {
            var parts = line.Split('\t');
            if (parts.Length != 4 || !long.TryParse(parts[0], out _) || parts[1] is not ("active" or "archive" or "rename") ||
                TaskOrganization.ListName(parts[2]) != parts[2] || parts[1] == "rename" && TaskOrganization.ListName(parts[3]) != parts[3]) continue;
            if (!marks.TryGetValue(parts[2], out var old) || string.CompareOrdinal(line, old) > 0) marks[parts[2]] = line;
        }
    }
    public IEnumerable<string> Values => marks.Values;
    public IEnumerable<string> Names => marks.Keys;
    public static string Mark(string name, string action, string target = "") =>
        $"{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds():D13}\t{action}\t{name}\t{target}";
    public bool Archived(string name) => marks.TryGetValue(Resolve(name), out var value) && value.Split('\t')[1] == "archive";
    public string Resolve(string name)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (seen.Add(name) && marks.TryGetValue(name, out var value))
        {
            var parts = value.Split('\t');
            if (parts[1] != "rename") break;
            name = parts[3];
        }
        return name;
    }
}
