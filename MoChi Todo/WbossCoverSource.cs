using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace MoChiTodo;

internal sealed record WbossCover(int ProductId, string ProductKey, string Title, string ImagePath,
    string Extension = ".jpg")
{
    private static readonly char[] InvalidFileNameCharacters = Path.GetInvalidFileNameChars();

    public Guid ImageId => new(ProductId, 0x5742, 0x4F53, [0x80, 0, 0, 0, 0, 0, 0, 1]);
    public string SourcePage => $"https://wboss.huotan.net/p/{ProductKey}";
    public string FileName => new string(Title.Select(character =>
        InvalidFileNameCharacters.Contains(character) ? '_' : character).ToArray()) + $"-{ProductKey}{Extension}";

    public HistoryImage PlaylistItem() => new()
    {
        Id = ImageId, MediaId = -ProductId, Title = Title, SourcePage = SourcePage,
        Extension = Extension, Origin = WbossCoverSource.Key
    };
}

internal static class WbossCoverSource
{
    public const string Key = "wboss";
    public const string Name = "万老板";
    public const string Folder = "万老板商品封面";
    public const int DefaultIntervalMinutes = 30;

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 2_000_000
    };

    public static readonly WbossCover[] Covers =
    [
        new(51963, "r8BGia", "欢笑曲终", "s6/image/2026/11/30/4063_3db3470220.jpg"),
        new(51069, "ZvdVP6", "温水雪国", "s6/image/2026/10/29/4063_de316d0673.jpg"),
        new(49872, "LJoTNf", "晨窗映雪", "s6/image/2026/09/30/4063_d2ac2f6a0c.jpg"),
        new(48898, "mmFZuV", "光落华裳", "s6/image/2026/08/31/4063_a0d11f4a8e.jpg"),
        new(48897, "FAHrfb", "云霄小聚", "s6/image/2026/08/31/4063_7b4bdcb893.jpg"),
        new(47615, "vkCMvU", "冬日旅人", "s6/image/2026/07/31/4063_136fc90be3.jpg"),
        new(46307, "jTnoVJ", "午后余温", "s6/image/2026/07/01/4063_7d2dcf5f49.jpg"),
        new(45504, "sPiWzq", "长路微光", "s6/image/2026/05/31/4063_629d510dfe.jpg"),
        new(44851, "J92S8w", "舷外星河", "s6/image/2026/04/29/4063_eaa31c6050.jpg"),
        new(44173, "11CyHZ", "星神奖励", "s6/image/2026/03/31/4063_a3a308270a.jpg"),
        new(43594, "rWecfn", "海屿晚风", "s6/image/2026/02/28/4063_c502778aa5.jpg"),
        new(43593, "FX4UNh", "桃红映雪", "s6/image/2026/02/28/4063_cd918fd5fa.jpg"),
        new(42982, "ANzE7g", "月久天长", "s6/image/2026/01/31/4063_33b7c0ff53.jpg"),
        new(42974, "11ePVt", "晴日小约", "s6/image/2026/01/31/4063_dc8c719709.jpg"),
        new(42041, "vQKLXC", "午后茶歇", "s6/image/2025/12/29/4063_9b8bb2460a.jpg"),
        new(41107, "2NoaEe", "镜月水花", "s6/image/2025/11/30/4063_e612359f1a.jpg"),
        new(41106, "A8GddK", "日夜浮生", "s6/image/2025/11/30/4063_fe60a28ded.jpg"),
        new(40123, "PUa9RX", "定格检修（双版本）", "s6/image/2025/10/27/4063_5ddad5e8a6.jpg"),
        new(39542, "xQbsbS", "长夜独酌", "s6/image/2025/09/30/4063_6cf1e25c6f.jpg"),
        new(39541, "BRtdPl", "彼岸徊眸", "s6/image/2025/09/30/4063_81f87b35c9.jpg"),
        new(38667, "GcyEUp", "月下花前", "s6/image/2025/08/31/4063_2e5b7eda1b.jpg"),
        new(38666, "ohkBBq", "浮梦午憩", "s6/image/2025/08/31/4063_5bd79833f6.jpg"),
        new(38139, "e6o3jT", "萤日早春", "s6/image/2025/07/31/4063_65ad0be2fd.jpg"),
        new(38135, "RCcjbG", "轻衣入梦", "s6/image/2025/07/29/4063_bc32d8de04.jpg"),
        new(37346, "uVG7QF", "星海溯约", "s6/image/2025/06/29/4063_322884cab1.jpg"),
        new(37345, "3LvVWU", "万篆临渊", "s6/image/2025/06/29/4063_ff38bfb6b5.jpg"),
        new(36713, "f3zwhz", "绵软酒香(三版本)", "s6/image/2025/05/31/4063_271eedd8d8.jpg"),
        new(35915, "kRNkC1", "昼夜余温", "s6/image/2025/04/30/4063_92bfddcfcd.jpg"),
        new(35914, "U35twq", "温水蝶憩", "s6/image/2025/04/30/4063_9144f70262.jpg"),
        new(34910, "YBy8o3", "流溯四季(双版本)", "s6/image/2025/03/29/4063_11307f1f0c.jpg"),
        new(34190, "hu97xj", "流溯朝暮", "s6/image/2025/02/28/4063_1a7c34e085.jpg"),
        new(34189, "J4mqfE", "暮雪桃红", "s6/image/2025/02/28/4063_8f19d6eab5.jpg"),
        new(33519, "8kWbCr", "水雾星光", "s6/image/2025/01/31/4063_1e4ebaa5f8.jpg"),
        new(33518, "0UhX9G", "午后悠然", "s6/image/2025/01/31/4063_4dfad8740e.jpg"),
        new(32802, "qkJxxH", "晨曦星影", "s6/image/2024/12/30/4063_b5b4d6e046.jpg"),
        new(32801, "lMdhg4", "焰火奏鸣", "s6/image/2024/12/30/4063_a105b01f9f.jpg"),
        new(31902, "GbSEiG", "荧火共舞·花海", "s6/image/2024/11/29/4063_ae1cb131be.jpg", ".png"),
        new(31901, "treTLy", "荧火共舞·宫殿", "s6/image/2024/11/29/4063_65264cf740.jpg", ".png"),
        new(30692, "TpAa83", "萤枫秋色", "s6/image/2024/10/31/4063_7a0af513ba.jpg"),
        new(30691, "qw5bKz", "雪径寒山", "s6/image/2024/10/31/4063_60060a9698.jpg"),
        new(29564, "NOeaIY", "萤火倾城【清晨+晚霞】", "s6/image/2024/09/24/4063_092084cf9f.jpg"),
        new(29565, "apRXbq", "萤火倾城【骤雨+雪花】", "s6/image/2024/09/24/4063_205f02822d.jpg"),
        new(28284, "0Owexb", "琼鸟云霄", "s6/image/2024/08/28/4063_f695731fa6.jpg"),
        new(28283, "srqqwV", "曼舞花影", "s6/image/2024/08/28/4063_5ab932a571.jpg"),
        new(26948, "0pp4Qa", "萤火星河", "s6/image/2024/07/31/4063_b4e9b139cb.jpg"),
        new(26947, "l0PzAP", "夏水海风（双版本）", "s6/image/2024/07/31/4063_aae4560771.jpg"),
        new(25351, "aKEx6O", "萤火之约（双版本）", "s6/image/2024/06/30/4063_216ab8308a.jpg"),
        new(25350, "V0J28a", "残光逐影（双版本）", "s6/image/2024/06/30/4063_39b2d40cc3.jpg"),
        new(23844, "4SdOI9", "破晓萤光", "s6/image/2024/05/18/4063_b22b0794a2.jpg"),
        new(23629, "IwdLsH", "群星协奏", "s6/image/2024/05/09/4063_b582f30729.jpg"),
        new(23090, "XC5LMd", "灰烬恩泽", "s6/image/2024/05/01/4063_cd9b477fff.jpg"),
        new(22422, "ktep9i", "星夜残梦（三版本）", "s6/image/2024/03/29/4063_de9368422c.jpg"),
        new(22420, "v10Oen", "春裁早樱", "s6/image/2024/03/29/4063_f7f795f3c0.jpg"),
        new(22417, "PSj9MS", "塞北寒风", "s6/image/2024/03/29/4063_5995586af9.jpg"),
        new(21388, "BXvSWS", "寒辞春归", "s6/image/2024/03/01/4063_ae1b3111d2.jpg"),
        new(21387, "0vb8vP", "闲云暮雪", "s6/image/2024/03/01/4063_409d2951f4.jpg"),
        new(20274, "GmqXPP", "冬日花火（双版本）", "s6/image/2024/01/29/4063_393e4bdd16.jpg"),
        new(19409, "k5CrBb", "暮海仙山（双版本）", "s6/image/2024/05/29/4063_bd791a6b4e.jpg"),
        new(19408, "TGn9Yq", "甜点时光", "s6/image/2023/12/31/4063_cd149c368c.jpg"),
        new(19407, "8flTHR", "千雪长川", "s6/image/2023/12/31/4063_7c0898ec35.jpg"),
        new(17170, "C8OCG0", "舞会前奏（双版本）", "s6/image/2023/12/05/4063_095a72318b.jpg"),
        new(17168, "K5EO79", "海岸星光(双版本)", "s6/image/2023/11/24/4063_3f724b6e85.jpg"),
        new(16016, "OrCVlU", "倾海之约", "s6/image/2023/10/24/4063_2abbfe8af0.jpg"),
        new(16015, "O11qII", "苍雪飞光", "s6/image/2023/10/24/4063_f55d023bc8.jpg"),
        new(14395, "F8PBl0", "茶点时光", "s6/image/2023/09/25/4063_bead67efd5.jpg"),
        new(14394, "PaGgbi", "帝君远征", "s6/image/2023/09/25/4063_41257af3d8.jpg"),
        new(12954, "Ypt5T5", "朝露水光", "s6/image/2023/08/28/4063_770bcdaff2.jpg"),
        new(12953, "iKIM5P", "星夜小酌", "s6/image/2023/08/28/4063_a9c2019fb6.jpg"),
        new(10943, "DmRHAH", "碧海潮落", "s6/image/2023/08/01/4063_72d26b89c1.jpg"),
        new(10942, "LemjpJ", "浪花与酒（双版本）", "s6/image/2023/08/01/4063_283e88c2a0.jpg"),
        new(3620, "LfjCmA", "碧海潮生", "s6/image/2022/09/27/4063_3d3a636a2c.jpg"),
        new(8965, "TEcHBI", "千雪远山", "s6/image/2023/06/30/4063_a3770a4a6a.jpg"),
        new(8964, "GI6OoB", "枫叶还乡", "s6/image/2023/06/30/4063_e7c73973ba.jpg"),
        new(7734, "cNnb43", "星之旅", "s6/image/2023/05/31/4063_802a21ba7f.jpg"),
        new(7721, "yInOQl", "晨露荻花（双版本）", "s6/image/2023/05/31/4063_7afd71a6ae.jpg"),
        new(4992, "zozJko", "温水暖乡（双版本）", "s6/image/2022/12/31/4063_dbca3915f0.jpg"),
        new(6934, "ZWu9w2", "云起鹤归", "s6/image/2023/04/30/4063_559322c193.jpg"),
        new(6933, "sR8mrq", "花船幽梦", "s6/image/2023/04/30/4063_61a2da1d16.jpg"),
        new(2812, "QkdhPy", "云海碧空（双版本）", "s6/image/2023/04/29/4063_4541549ae7.jpg"),
        new(6360, "1m48gd", "千雪长街", "s6/image/2023/03/31/4063_98faaa3a34.jpg"),
        new(6357, "TJdFBb", "晴天雨露", "s6/image/2023/03/31/4063_5b1ca3a6ea.jpg"),
        new(5799, "6GFFrO", "旅途风花", "s6/image/2023/02/28/4063_e3f5f08b2e.jpg"),
        new(5798, "Wu6vwI", "旅途新衣", "s6/image/2023/02/28/4063_05c8764bee.jpg"),
        new(5253, "1wTLaV", "雪迹梅香（双版本）", "s6/image/2023/01/28/4063_f1935971c3.jpg"),
        new(5244, "mMWeIu", "高天王座", "s6/image/2023/01/26/4063_9f7eaf8ae3.jpg"),
        new(4991, "N3yfMR", "旅途小憩（双版本）", "s6/image/2022/12/31/4063_fba003cc42.jpg"),
        new(1973, "yNd8HX", "爱琴海的晚风（原版+麋鹿版）", "s6/image/2022/12/23/4063_308b5b3ace.jpg"),
        new(4534, "UJ7UTu", "良缘祈愿", "s6/image/2022/11/30/4063_67a35148f4.jpg"),
        new(3921, "ZH8Ixv", "绿茵幽草（三版本）", "s6/image/2022/10/24/4063_cbcbdfb19a.jpg"),
        new(3920, "iEkV7D", "北境千风（双版本）", "s6/image/2022/10/24/4063_13e9a9137e.jpg"),
        new(3917, "FyNSN3", "空中花园", "s6/image/2022/10/24/4063_aea34daa92.jpg"),
        new(3619, "KTctWA", "晨光星斗（双版本）", "s6/image/2022/09/27/4063_e35a9f16c0.jpg"),
        new(3387, "GeKCLf", "夏夜灯火（双版本）", "s6/image/2022/08/29/4063_b5a254f787.jpg"),
        new(3046, "1fdQ9v", "夏日花火(三版本)", "s6/image/2022/08/10/4063_747d71a14d.jpg"),
        new(2813, "iVq10u", "魔法幻想王国", "s6/image/2022/07/26/4063_e653225d90.jpg"),
        new(2421, "OPjnZU", "朝露晴空", "s6/image/2022/06/27/4063_ee95f71f1b.jpg"),
        new(2420, "mI5wu9", "兰生幽谷", "s6/image/2022/06/27/4063_e8acf19440.jpg"),
        new(2238, "3doYFN", "疏星淡月", "s6/image/2022/05/31/4063_91f9f6a148.jpg"),
        new(2237, "zCd4Gn", "荧光的祈愿", "s6/image/2022/05/30/4063_364d587799.jpg"),
        new(2019, "zbKq2N", "樱春雪（双版本）", "s12/image/2022/04/25/20/4063_87064af1e3.jpg"),
        new(2017, "HvYoJb", "旅行日记·新衣（双版本）", "s12/image/2022/04/25/19/4063_20db97b9cb.jpg"),
        new(1974, "tZr34Y", "旅行日记·云海", "s12/image/2022/03/28/18/4063_2657d7c155.jpg"),
        new(1826, "Q2A8WF", "轻小说与酒", "s12/image/2022/02/28/20/4063_3d5aab1075.jpg"),
        new(1807, "UUa7hR", "旅途的闲暇", "s12/image/2022/02/28/20/4063_5f1a7b5076.jpg"),
        new(1806, "AoU6sy", "浮生绮梦", "s12/image/2022/01/24/17/4063_7e5946a146.jpg"),
        new(1805, "USZhaz", "旅行日记·旧伦敦桥", "s12/image/2022/01/24/17/4063_892a34ff89.jpg"),
        new(1692, "hgR2ZY", "旅行日记·秋日祭典", "s12/image/2021/12/24/22/4063_35f385e640.jpg"),
        new(1691, "XI3x4w", "旅行日记·破晓", "s12/image/2021/12/23/12/4063_4d8dca6b90.jpg"),
        new(1600, "bYuHEC", "初晴", "s12/image/2021/11/25/12/4063_4d046f19e1.jpg"),
        new(1595, "jOQVdk", "旅行日记·下午茶", "s12/image/2021/11/19/00/4063_004e7c4891.jpg"),
        new(1542, "kn9loA", "旅行日记·晨钟", "s6/image/2023/04/20/4063_e8bc6957f4.jpg"),
        new(1541, "lwNcmX", "Smile", "s6/image/2023/04/20/4063_fe223b7815.jpg"),
        new(1492, "c1ZvVu", "天空的音符", "s6/image/2023/06/11/4063_3b7846d95f.jpg"),
        new(1453, "dwHiDA", "暖冬", "s6/image/2023/04/17/4063_8b99b45613.jpg"),
        new(1410, "YF5H2G", "永恒的恋歌", "s1/huotan-img/image/2021/08/23/21/4063_417b66b83e.jpg"),
        new(1366, "x8ATCa", "女神奏鸣曲", "s1/huotan-img/image/2021/08/15/01/4063_133f4862a3.jpg"),
        new(1303, "tiDJaP", "霜", "s6/image/2022/12/23/4063_b93c3059f8.jpg"),
        new(1300, "mDGbeW", "晚霞", "s1/huotan-img/image/2021/07/27/02/4063_f1fd7a9d68.jpg"),
        new(1159, "CuxzxY", "情书", "s1/huotan-img/image/2021/07/01/01/4063_ecb350302f.jpg"),
        new(1007, "FPde0W", "白露", "s6/image/2022/12/23/4063_ed03376d55.jpg"),
        new(984, "do8HuK", "梦中的婚礼", "s1/huotan-img/image/2021/05/29/10/4063_a363c2637a.jpg"),
        new(909, "NPqN1d", "凝霜的音符-婚礼", "s12/image/2021/11/26/03/4063_50cbef050c.jpg"),
        new(908, "FG9zE3", "诸君，拔剑吧", "s1/huotan-img/image/2021/04/30/17/4063_9dc2a7c736.jpg"),
        new(755, "67gXvt", "绫华的邀约&温泉之旅【双版本】", "s1/huotan-img/image/2021/04/02/21/4063_8a2069addb.jpg"),
        new(983, "EbwEGV", "月下神乐铃", "s1/huotan-img/image/2021/05/29/10/4063_2e931c947d.jpg"),
        new(754, "4zy20B", "美梦", "s1/huotan-img/image/2021/03/12/04/4063_152c3a72a8.jpg"),
        new(753, "UwmWfI", "璃月新年-鱼龙灯昼", "s1/huotan-img/image/2021/03/12/04/4063_054098e3af.jpg"),
        new(474, "KT5tvd", "白日梦/空想家", "s1/huotan-img/image/2021/01/22/13/4063_274765cc7e.jpg"),
        new(430, "DECdDw", "异邦来客", "s1/huotan-img/image/2021/01/01/17/4063_fdda58af97.jpg"),
        new(335, "Dez7mC", "椰羊奶工厂", "s1/huotan-img/image/2021/01/01/17/4063_1c6d100c2a.jpg")
    ];

    public static WbossCover? Find(string sourcePage) =>
        Covers.FirstOrDefault(cover => cover.SourcePage == sourcePage);

    public static string LocalPath(string imageDirectory, WbossCover cover)
    {
        string current = Path.Combine(imageDirectory, ArtistImagePlaylist.GroupName, Name, cover.FileName);
        string previous = Path.Combine(imageDirectory, Folder, cover.FileName);
        return File.Exists(current) || !File.Exists(previous) ? current : previous;
    }

    public static Task FetchMissingAsync(string imageDirectory) => Parallel.ForEachAsync(Covers,
        new ParallelOptions { MaxDegreeOfParallelism = 3 }, async (cover, cancellationToken) =>
        {
            string path = LocalPath(imageDirectory, cover);
            if (File.Exists(path)) return;
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                byte[] bytes = await Http.GetByteArrayAsync(
                    "https://ac.huotan.net/" + cover.ImagePath, cancellationToken);
                if (MediaHistoryStore.DetectExtension(bytes) != cover.Extension) return;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllBytesAsync(temp, bytes, cancellationToken);
                File.Move(temp, path);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or
                IOException or UnauthorizedAccessException)
            {
                // Available covers remain playable. Missing downloads are retried on refresh.
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        });
}
