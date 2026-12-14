using System;
using System.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MoChiTodo;

internal static class CloudConnection
{
    public static string ListMetadataKey(string name) => "mochi_list_" + Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(name.ToUpperInvariant())).AsSpan(0, 8)).ToLowerInvariant();

    public static string ActivityText(string? value) => DateTimeOffset.TryParse(value, out var time)
        ? time.ToLocalTime().ToString("MM-dd HH:mm") : "暂无记录";
    public static (string Project, string Key) Validate(string project, string key)
    {
        project = project.Trim().TrimEnd('/').ToLowerInvariant();
        key = key.Trim();
        if (!Regex.IsMatch(project, @"\Ahttps://[a-z0-9]+\.supabase\.co\z") ||
            !Regex.IsMatch(key, @"\Asb_publishable_[a-zA-Z0-9_-]{10,200}\z"))
            throw new InvalidOperationException("请输入 Supabase 项目 URL 和 sb_publishable_ 开头的公开密钥");
        return (project, key);
    }

    public static string PairingCode(string project, string key)
    {
        (project, key) = Validate(project, key);
        string json = JsonSerializer.Serialize(new { project, key });
        return "mochi-cloud:v1:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
    }

    public static object RecoveryProof(string project, string email, string proof)
    {
        proof = proof.Trim();
        if (Regex.IsMatch(proof, @"\A[0-9]{6,10}\z")) return new { email, token = proof, type = "recovery" };
        if (Uri.TryCreate(proof, UriKind.Absolute, out var url) &&
            url.GetLeftPart(UriPartial.Authority).Equals(project, StringComparison.OrdinalIgnoreCase) &&
            url.AbsolutePath == "/auth/v1/verify" && url.UserInfo.Length == 0)
        {
            var query = System.Web.HttpUtility.ParseQueryString(url.Query);
            if (query["type"] == "recovery" && (query["token_hash"] ?? query["token"]) is { Length: >= 20 and <= 512 } token)
                return new { token_hash = token, type = "recovery" };
        }
        throw new ArgumentException("请粘贴这封邮件里的原始重置链接，或填写邮件中的验证码。");
    }
}
