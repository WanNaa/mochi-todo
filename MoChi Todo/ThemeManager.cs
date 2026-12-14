using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace MoChiTodo;

public sealed record ThemePalette(
    string Base, string Surface, string Soft, string Quote, string Accent, string AccentStrong,
    string Text, string Muted, string Border, string Secondary, string OnAccent);

public sealed record ThemePreset(string Key, string Name, string Description, ThemePalette Light, ThemePalette Dark)
{
    public IEnumerable<(string Key, string Color)> Swatches(bool dark)
    {
        var palette = dark ? Dark : Light;
        yield return ($"Preview_{Key}_Base", palette.Base);
        yield return ($"Preview_{Key}_Soft", palette.Soft);
        yield return ($"Preview_{Key}_Accent", palette.Accent);
        yield return ($"Preview_{Key}_Text", palette.Text);
    }
}

public static class ThemeManager
{
    private static ThemePalette ClassicDark(string accent, string strong, string text, string muted) =>
        new("#1D1E26", "#292A35", "#353541", "#333044", accent, strong, text, muted, "#51505F", strong, "#FFFFFF");

    public static readonly ThemePreset[] Presets =
    [
        new("sakura", "樱花奶霜", "MoChi Todo 原有的粉色",
            new("#FFF9FC", "#FFFFFF", "#F6F0FB", "#F3F0FF", "#E7A8C8",
                "#98325F", "#48203D", "#75345E", "#F2E6F0", "#D987AE", "#190C24"),
            ClassicDark("#9C577C", "#F0A8CF", "#FFF0F7", "#FBBEDD")),
        new("latte", "拿铁薰衣草", "Catppuccin Latte",
            new("#EFF1F5", "#FFFFFF", "#E6E9F4", "#E7E7FA", "#8839EF",
                "#6D28C6", "#33205D", "#573784", "#CCD0DA", "#7287FD", "#FFFFFF"),
            ClassicDark("#7150B3", "#C7AEFF", "#F4E9FF", "#DDBFFF")),
        new("dawn", "晨曦玫瑰", "Rosé Pine Dawn",
            new("#FAF4ED", "#FFFAF3", "#F2E9E1", "#F9E7E9", "#D7827E",
                "#993749", "#502236", "#773A4D", "#DFDAD9", "#907AA9", "#190C24"),
            ClassicDark("#955A68", "#F2ADB3", "#FFF0E9", "#FFC6B4")),
        new("nord", "极光雪境", "Nord Snow Storm",
            new("#ECEFF4", "#FFFFFF", "#E5E9F0", "#E2EEF4", "#5E81AC",
                "#255684", "#15354E", "#235572", "#D8DEE9", "#88C0D0", "#190C24"),
            ClassicDark("#42698C", "#9CCDE8", "#E5F7FF", "#A3DFFF")),
        new("forest", "苔庭抹茶", "柔和的苔绿与茶白",
            new("#F0F3E8", "#FAFCF5", "#DEE9D5", "#E8EBD6", "#527345",
                "#395B35", "#263C2C", "#465D44", "#C4D1B8", "#61805F", "#FFFFFF"),
            new("#19251E", "#243128", "#304034", "#364536", "#A7C789",
                "#BADD9E", "#E8F1DA", "#BDCEB2", "#495D4E", "#8AB3A1", "#18271B")),
        new("sea", "海盐青瓷", "海水青与瓷白",
            new("#EBF5F2", "#F9FDFC", "#D8EDE7", "#DDF1F0", "#23786F",
                "#145D5C", "#133E41", "#355F61", "#B4D5D0", "#468690", "#FFFFFF"),
            new("#10282C", "#18363A", "#21464A", "#1D4146", "#79CEC4",
                "#93E6D7", "#DFF6EF", "#ABD7D0", "#395D61", "#85B8D3", "#102B2B")),
        new("amber", "琥珀手账", "麦芽金与暖纸色",
            new("#F7EFDE", "#FFFAEE", "#F1E3C6", "#F4E5BB", "#C18B37",
                "#80551B", "#443323", "#6B533A", "#DCCBA8", "#A3673E", "#27180C"),
            new("#28221D", "#352C24", "#42362A", "#453927", "#D7AA53",
                "#F0C77C", "#F9ECD3", "#DBC9A9", "#63503B", "#D69577", "#2A1F13")),
        new("citrus", "蜜柑汽水", "橘皮色与杏仁奶白",
            new("#FFF2E8", "#FFFAF4", "#FFE1CA", "#FFF0C9", "#B34D19",
                "#943C12", "#4F2E24", "#764B35", "#E9C8B0", "#CB7045", "#FFFFFF"),
            new("#2B201E", "#392924", "#493329", "#48392A", "#FFA66D",
                "#FFBC91", "#FFEBDA", "#ECC5AF", "#674D3E", "#E9BE72", "#312016")),
        new("tokyo", "东京夜蓝", "靛蓝与淡紫",
            new("#EEF1FC", "#F9FAFF", "#DFE5F6", "#EBE4F7", "#495FB4",
                "#414C99", "#283255", "#49527A", "#C6CDE5", "#7560A0", "#FFFFFF"),
            new("#181B2C", "#23283E", "#303851", "#323249", "#8BADF4",
                "#A6C4FF", "#E6ECFF", "#BDC9F2", "#465171", "#BE9CE8", "#192440")),
        new("ink", "石墨素描", "石墨与素纸色",
            new("#F1F1ED", "#FCFCF9", "#E5E5DE", "#E8E8E2", "#484C48",
                "#414640", "#292C29", "#565C56", "#CACDC5", "#757D73", "#FFFFFF"),
            new("#1C1E1D", "#282B29", "#353936", "#333832", "#C3C9BF",
                "#E2E5DB", "#F1F3EC", "#C9CDC4", "#525850", "#A2AD9E", "#20251F")),
        new("blueprint", "钴蓝画廊", "钴蓝与冷白",
            new("#EEF3FF", "#FCFDFF", "#E3EBFC", "#E7EDFF", "#2449BB",
                "#21449E", "#142655", "#40527D", "#C3CFEA", "#2D69BE", "#FFFFFF"),
            new("#141A2B", "#1B2440", "#273454", "#26355B", "#87AAFF",
                "#A9C4FF", "#EFF3FF", "#BCCBEE", "#4B5D8C", "#77BAE8", "#142143")),
        new("mulberry", "暮梅紫绒", "梅紫与灰雾",
            new("#F5EEF7", "#FFFBFF", "#EEDFF2", "#ECE3F5", "#79388C",
                "#6F327F", "#3D214A", "#65416E", "#DBC5E3", "#8555A7", "#FFFFFF"),
            new("#221A29", "#302438", "#403048", "#3A2B49", "#D69BF2",
                "#E7B0FF", "#F7EAFB", "#D6B9E2", "#624C6D", "#BFA2E8", "#281633")),
        new("lemon", "柠檬奶油", "柠檬黄与奶油白",
            new("#FFF8D9", "#FFFEF3", "#F6EDBC", "#F0F1CF", "#A47706",
                "#765506", "#383212", "#5B4F23", "#DED18E", "#58753F", "#100D06"),
            new("#252419", "#333122", "#423E29", "#393D2A", "#EBCF60",
                "#F3D97F", "#FCF4D0", "#DDD2A6", "#635D3E", "#B8C87B", "#26200F")),
        new("chestnut", "栗木咖啡", "栗棕与燕麦白",
            new("#F5EEE8", "#FFFBF7", "#ECE0D4", "#EFE5D7", "#84553C",
                "#754732", "#3F2A22", "#654737", "#D8C3B1", "#927055", "#FFFFFF"),
            new("#231C19", "#302622", "#40312B", "#3E3027", "#D8A88C",
                "#F2BC9C", "#FBEBE1", "#DBC2B3", "#644D41", "#C2AD7D", "#301F18")),
        new("lagoon", "珊瑚浅海", "珊瑚红与海沫青",
            new("#EAF5F2", "#F9FFFC", "#DEF0EA", "#F8E8E3", "#A83D4D",
                "#962E41", "#234249", "#3C565B", "#BECFD0", "#317B77", "#FFFFFF"),
            new("#152429", "#20333A", "#2B4249", "#38343D", "#FF9D91",
                "#FFB3A7", "#E8F5F2", "#B8D4D2", "#486169", "#80C4BB", "#2F1D22")),
        new("berry", "莓果苏打", "覆盆子红与粉雾",
            new("#FCEEF5", "#FFFBFE", "#F7DCED", "#F1E2F5", "#B02169",
                "#922354", "#4B2041", "#703853", "#E7BED3", "#9B4895", "#FFFFFF"),
            new("#281827", "#361F34", "#482940", "#422741", "#F37BB6",
                "#FF9BCA", "#FDEAF4", "#E2BCD3", "#704664", "#CC9AE8", "#32192D")),
        new("lime", "青柠电光", "青柠绿与灰绿",
            new("#F1F6E8", "#FBFFF5", "#E3EFCF", "#ECF2D6", "#587A20",
                "#436417", "#2A3C21", "#49603A", "#C6D7AF", "#4B794B", "#FFFFFF"),
            new("#1A241A", "#233323", "#30422A", "#34442A", "#B8ED58",
                "#D0F286", "#F1F8E1", "#CDDCB8", "#4F6643", "#8ECDB1", "#1A2912")),
        new("vermilion", "朱砂宣纸", "朱红与暖白",
            new("#FCF2E8", "#FFFCF7", "#F5E7D8", "#F8E7E3", "#B13728",
                "#9A3528", "#452B22", "#6E473B", "#E5CABC", "#9B6E37", "#FFFFFF"),
            new("#281D1B", "#382724", "#48312C", "#452D2D", "#F88E78",
                "#FFAA98", "#FBECE5", "#E9C2B3", "#704A40", "#D6A564", "#311B16"))
    ];

    private static readonly List<(WeakReference<SolidColorBrush> Brush, string Original)> tracked = [];
    public static ThemePreset Active { get; private set; } = Presets[0];
    private static ThemePalette palette = Active.Light;

    public static bool IsKnown(string? key) =>
        Array.Exists(Presets, preset => preset.Key == key);

    public static SolidColorBrush OnAccent() => Brush("OnAccent");

    public static SolidColorBrush Brush(string original)
    {
        var brush = new SolidColorBrush(Resolve(original));
        tracked.Add((new WeakReference<SolidColorBrush>(brush), original));
        return brush;
    }

    public static SolidColorBrush Brush(Color original) => Brush(
        $"#{original.R:X2}{original.G:X2}{original.B:X2}");

    private static bool dark;
    public static void Apply(string? key, string? brightness = "light")
    {
        dark = brightness == "dark" || brightness == "system" &&
            Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is int light && light == 0;
        Active = Array.Find(Presets, preset => preset.Key == key) ?? Presets[0];
        palette = dark ? Active.Dark : Active.Light;
        for (int i = tracked.Count - 1; i >= 0; i--)
        {
            var item = tracked[i];
            if (!item.Brush.TryGetTarget(out var brush)) { tracked.RemoveAt(i); continue; }
            if (!brush.IsFrozen) brush.Color = Resolve(item.Original);
        }
        if (Application.Current is null) return;
        var resources = Application.Current.Resources;
        if (resources["MoChiPreviewDark"] is not bool previous || previous != dark)
        {
            foreach (var preset in Presets)
                foreach (var (swatchKey, color) in preset.Swatches(dark))
                    resources[swatchKey] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            resources["MoChiPreviewDark"] = dark;
        }
        foreach (var (resource, color) in new (ResourceKey, string)[]
        {
            (SystemColors.WindowBrushKey, "#FFFFFF"), (SystemColors.WindowTextBrushKey, "#51465F"),
            (SystemColors.ControlBrushKey, "#F6F0FB"), (SystemColors.ControlTextBrushKey, "#51465F"),
            (SystemColors.MenuBrushKey, "#FFFFFF"), (SystemColors.MenuTextBrushKey, "#51465F"),
            (SystemColors.InfoBrushKey, "#F6F0FB"), (SystemColors.InfoTextBrushKey, "#51465F"),
            (SystemColors.GrayTextBrushKey, "#9C8EA4")
        })
        {
            if (dark || resource == SystemColors.WindowTextBrushKey || resource == SystemColors.ControlTextBrushKey ||
                resource == SystemColors.MenuTextBrushKey || resource == SystemColors.InfoTextBrushKey ||
                resource == SystemColors.GrayTextBrushKey)
                resources[resource] = new SolidColorBrush(Resolve(color));
            else resources.Remove(resource);
        }
        foreach (string original in XamlColors)
            Application.Current.Resources["Theme_" + original[1..]] = new SolidColorBrush(Resolve(original));
        resources["MoChiOnAccent"] = new SolidColorBrush(Resolve("OnAccent"));
    }

    private static Color Resolve(string original)
    {
        if (original == "OnAccent")
            return (Color)ColorConverter.ConvertFromString(palette.OnAccent);
        var originalColor = (Color)ColorConverter.ConvertFromString(original);
        string key = original.ToUpperInvariant();
        string mapped = key switch
        {
            "#443A56" or "#51465F" or "#51455F" or "#65576F" or
            "#725D80" or "#584B63" => palette.Text,
            "#8E719F" or "#9C8EA4" or "#9E8DA5" or "#8A7D92" or
            "#A99DAF" or "#B5AABA" or "#B8A7BA" or "#9478A0" or
            "#AC81A5" or "#AA9BB2" => palette.Muted,
            "#B6658B" or "#A55E87" or "#8F5A8A" => palette.AccentStrong,
            _ when !dark && Active.Key == "sakura" => original,
            "#FFF9FC" => palette.Base,
            "#FFFFFF" or "#FFFDFE" or "#FFFBFD" or "#FFFAFD" or
            "#E8FFF9FC" => palette.Surface,
            "#F6F0FB" or "#F8F1FA" or "#FFF6FA" or "#FFF7FB" or
            "#FFF0F4" or "#FFF0F7" or "#F8E9F2" or "#F9E9F2" or
            "#F4E2EE" or "#F3E7F0" or "#F5EDF7" or "#FFF8FC" => palette.Soft,
            "#F3F0FF" or "#EAF7FF" or "#DDECFD" => palette.Quote,
            "#E7A8C8" or "#E8A6C7" or "#D987AE" or "#D46C9E" or
            "#C77AA3" or "#C7839E" or "#C7809C" or "#C7A3DA" => palette.Accent,
            "#F2E6F0" or "#EAE4F8" or "#EDE1EF" or "#E9DDEB" or
            "#D9B7D1" or "#D8B6D0" or "#E4C4D9" or "#E5B8D0" or
            "#EAD7E9" or "#F7DCEB" or "#EACFE2" or "#EEE3EF" or
            "#F0E4EF" or "#F1E7F0" or "#EAE4F0" => palette.Border,
            _ => palette.Secondary
        };
        Color result = (Color)ColorConverter.ConvertFromString(mapped);
        result.A = originalColor.A;
        return result;
    }

    // Populated with every brush color referenced by MainWindow.xaml and UiTheme.xaml.
    private static readonly string[] XamlColors =
    [
        "#FFF9FC", "#FFFFFF", "#FFFDFE", "#FFFBFD", "#FFFAFD", "#F6F0FB",
        "#F8F1FA", "#FFF6FA", "#FFF7FB", "#FFF0F4", "#FFF0F7", "#F8E9F2",
        "#F9E9F2", "#F4E2EE", "#F3E7F0", "#F3F0FF", "#EAF7FF", "#DDECFD",
        "#E7A8C8", "#E8A6C7", "#D987AE", "#D46C9E", "#C77AA3", "#C7839E",
        "#C7809C", "#C7A3DA", "#B6658B", "#A55E87", "#8F5A8A", "#443A56",
        "#51465F", "#51455F", "#65576F", "#725D80", "#8E719F", "#9C8EA4",
        "#9E8DA5", "#8A7D92", "#A99DAF", "#B5AABA", "#B8A7BA", "#9478A0",
        "#AC81A5", "#F2E6F0", "#EAE4F8", "#EDE1EF", "#E9DDEB", "#D9B7D1",
        "#D8B6D0", "#E4C4D9", "#E5B8D0", "#EAD7E9", "#F7DCEB", "#F7C5DC",
        "#FAD6E6", "#F7CB88", "#FFD8E8", "#D79FBF", "#E8FFF9FC"
    ];
}
