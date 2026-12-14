using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.DataProtection;

namespace MoChiTodo;

internal sealed record CloudSession(string Project, string Key, string Email, string UserId,
    string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt, DateTimeOffset JoinedAt,
    CloudProfile? Profile = null);
internal sealed record CloudProfile(string Nickname, string AvatarUrl, string? AvatarData = null,
    string ListNames = "", string WindowsActivity = "", string AndroidActivity = "", string FolderMarks = "", string WakeRoom = "");
internal sealed record CloudBinding(string Project, string Key, string Email, string UserId, DateTimeOffset JoinedAt);
internal sealed record CloudSyncReceipt(DateTimeOffset At, int RemoteCount);
internal sealed record CloudDeletion(Guid Id, string Tag);
internal sealed record CloudReply(List<PhoneTaskVersion> Tasks, List<CloudDeletion> Deleted, List<Guid> Conflicts);
internal sealed record CloudConflict(string? Tag, TodoTask? Task);
internal sealed record CloudLedger(Dictionary<Guid, CloudConflict> Baseline,
    Dictionary<Guid, CloudConflict> Conflicts);

internal sealed class CloudSync
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 20_000_000 };
    private readonly string folder;
    private readonly HttpClient client;
    private IDataProtector? protector;
    private IDataProtector Protector => protector ??= DataProtectionProvider.Create(
        new DirectoryInfo(Path.Combine(folder, "keys")), options => options.ProtectKeysWithDpapi())
        .CreateProtector("MochiTodo.Supabase.v1");
    private string SessionPath => Path.Combine(folder, "session.bin");
    private string AvatarPath => Path.Combine(folder, "avatar-hd.bin");
    private sealed record SavedAvatar(string Project, string UserId, PickedAvatar Image);
    internal int AvatarRevision { get; private set; }
    private string LedgerPath => Path.Combine(folder, "ledger.json");
    private string ReceiptPath => Path.Combine(folder, "last-sync.json");
    private string BindingPath => Path.Combine(folder, "account.json");
    private DateTimeOffset nextProfileCheck;
    internal Func<bool> TaskSyncEnabled { get; init; } = () => true;
    private string[] localLists = [];
    internal string[] LocalFolderMarks { get; set; } = [];
    internal IEnumerable<string> ProfileFolderMarks => Session?.Profile?.FolderMarks.Split('\n', StringSplitOptions.RemoveEmptyEntries) ?? [];
    private string status = "尚未登录";
    public event Action? StateChanged;
    public CloudSession? Session { get; private set; }
    public CloudBinding? Binding { get; private set; }
    public CloudSyncReceipt? LastSync { get; private set; }
    public DateTimeOffset? LegacySavedAt { get; }
    public bool IsConfigured => Session is not null;
    public bool IsPaused => File.Exists(Path.Combine(folder, "paused"));
    public bool Busy { get; private set; }
    public bool NeedsLogin { get; private set; }
    public string Status
    {
        get => status;
        set { status = value; StateChanged?.Invoke(); }
    }
    public CloudLedger Ledger { get; private set; } = new([], []);
    public IEnumerable<string> ProfileLists => Session?.Profile?.ListNames.Split('\n', StringSplitOptions.RemoveEmptyEntries) ?? [];

    public void SetLocalLists(IEnumerable<string> names) => localLists = names.Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToArray();

    public CloudSync(string root, HttpClient? client = null)
    {
        folder = Path.Combine(root, "cloud-sync");
        this.client = client ?? Http;
        if (File.Exists(BindingPath))
            Binding = JsonSerializer.Deserialize<CloudBinding>(File.ReadAllText(BindingPath))
                ?? throw new InvalidDataException("云同步账号记录为空");
        if (File.Exists(SessionPath))
        {
            Session = JsonSerializer.Deserialize<CloudSession>(Protector.Unprotect(File.ReadAllBytes(SessionPath)))
                ?? throw new InvalidDataException("云同步登录资料为空");
            if (Binding is { } saved && (saved.UserId != Session.UserId || saved.Project != Session.Project))
                throw new InvalidDataException("云同步会话和账号记录不匹配");
            Binding ??= ToBinding(Session);
        }
        if (Binding is not null)
        {
            if (File.Exists(LedgerPath))
            {
                Ledger = JsonSerializer.Deserialize<CloudLedger>(File.ReadAllText(LedgerPath))
                    ?? throw new InvalidDataException("云同步记录为空");
                LegacySavedAt = File.GetLastWriteTimeUtc(LedgerPath);
            }
            try
            {
                if (File.Exists(ReceiptPath))
                    LastSync = JsonSerializer.Deserialize<CloudSyncReceipt>(File.ReadAllText(ReceiptPath));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            if (Session is not null) Status = IsPaused ? "已暂停" : "等待同步";
        }
    }

    public void Pause(bool paused)
    {
        string path = Path.Combine(folder, "paused");
        if (paused) WriteAtomic(path, []);
        else File.Delete(path);
        Status = paused ? "已暂停" : "等待同步";
    }

    public async Task LoginAsync(string project, string key, string email, string password)
    {
        (project, key) = CloudConnection.Validate(project, key);
        if (Busy) throw new InvalidOperationException("正在同步，请稍后重试");
        Busy = true;
        try
        {
            using var auth = await PostAsync(project, key, null, "/auth/v1/token?grant_type=password",
                new { email = email.Trim(), password });
            var next = ReadSession(auth.RootElement, project, key, email.Trim());
            if (Binding is { } previous && (next.UserId != previous.UserId || next.Project != previous.Project))
                throw new InvalidOperationException("此 Windows 待办库已绑定另一个项目或账号，请登录原账号");
            if (Binding is { } connected) next = next with { JoinedAt = connected.JoinedAt };
            if (TaskSyncEnabled())
            {
                using var probe = await PostAsync(project, key, next.AccessToken, "/rest/v1/rpc/mochi_sync_v1",
                    new { edits = Array.Empty<PhoneTaskEdit>() });
                _ = ReadReply(probe.RootElement);
            }
            SaveSession(next);
            nextProfileCheck = DateTimeOffset.UtcNow.AddMinutes(1);
            NeedsLogin = false;
            Pause(false);
        }
        finally { Busy = false; }
    }

    public async Task<CloudReply> ExchangeAsync(List<PhoneTaskEdit> edits, bool refreshProfile = false)
    {
        if (!TaskSyncEnabled() || Busy || Session is null || IsPaused) throw new InvalidOperationException("待办云同步暂不可用");
        Busy = true;
        try
        {
            Status = "正在同步…";
            var session = Session;
            if (session.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(1))
                session = await RefreshAsync(session);
            CloudReply reply;
            try { reply = await FetchAsync(session, edits); }
            catch (HttpRequestException failure) when (failure.StatusCode == HttpStatusCode.Unauthorized)
            {
                session = await RefreshAsync(session);
                reply = await FetchAsync(session, edits);
            }
            NeedsLogin = false;
            bool catalogWritten = false;
            if (refreshProfile || !CloudWakeListener.ValidRoom(session.Profile?.WakeRoom) || DateTimeOffset.UtcNow >= nextProfileCheck)
            {
                nextProfileCheck = DateTimeOffset.UtcNow.AddMinutes(1);
                catalogWritten = await TryReadProfileAsync(session);
            }
            if (Session is { } active && (catalogWritten || edits.Any(edit => !reply.Conflicts.Contains(edit.Id))))
                _ = CloudWakeListener.PublishAsync(active, catalogWritten);
            return reply;
        }
        catch (HttpRequestException failure) when (failure.StatusCode == HttpStatusCode.Unauthorized)
        {
            NeedsLogin = true;
            throw;
        }
        finally { Busy = false; }
    }

    private async Task<CloudSession> RefreshAsync(CloudSession previous)
    {
        JsonDocument result;
        try
        {
            result = await PostAsync(previous.Project, previous.Key, null,
                "/auth/v1/token?grant_type=refresh_token", new { refresh_token = previous.RefreshToken });
        }
        catch (HttpRequestException failure) when (failure.StatusCode is HttpStatusCode.BadRequest or
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            NeedsLogin = true;
            throw;
        }
        using var auth = result;
        var next = ReadSession(auth.RootElement, previous.Project, previous.Key, previous.Email);
        if (next.UserId != previous.UserId) throw new InvalidDataException("云同步账号发生变化");
        next = next with { JoinedAt = previous.JoinedAt };
        SaveSession(next);
        return next;
    }

    private async Task<bool> TryReadProfileAsync(CloudSession session)
    {
        try
        {
            var updates = new Dictionary<string, string>();
            if (!CloudWakeListener.ValidRoom(session.Profile?.WakeRoom))
            {
                using var lookup = new HttpRequestMessage(HttpMethod.Get, session.Project + "/auth/v1/user");
                lookup.Headers.Add("apikey", session.Key);
                lookup.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                using var result = await client.SendAsync(lookup, limit.Token);
                result.EnsureSuccessStatusCode();
                using var fetched = JsonDocument.Parse(await result.Content.ReadAsByteArrayAsync(limit.Token));
                if (Text(fetched.RootElement, "id") != session.UserId) return false;
                session = session with { Profile = ReadProfile(fetched.RootElement) };
                SaveSession(session);
                if (!CloudWakeListener.ValidRoom(session.Profile.WakeRoom)) updates["mochi_wake_room"] = Guid.NewGuid().ToString("N");
            }
            var remoteMarks = ProfileFolderMarks.ToHashSet(StringComparer.Ordinal);
            foreach (var mark in new FolderCatalog(ProfileFolderMarks.Concat(LocalFolderMarks)).Values.Where(m => !remoteMarks.Contains(m)))
                updates[CloudConnection.ListMetadataKey(mark.Split('\t')[2]).Replace("mochi_list_", "mochi_folder_")] = mark;
            var known = ProfileLists.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string name in localLists.Where(name => !known.Contains(name)))
                updates[CloudConnection.ListMetadataKey(name)] = name;
            if (!DateTimeOffset.TryParse(session.Profile?.WindowsActivity, out var activity) || activity < DateTimeOffset.UtcNow.AddMinutes(-30))
                updates["mochi_windows_activity"] = DateTimeOffset.UtcNow.ToString("o");
            using var request = new HttpRequestMessage(updates.Count == 0 ? HttpMethod.Get : HttpMethod.Put,
                session.Project + "/auth/v1/user");
            if (updates.Count > 0) request.Content = new StringContent(JsonSerializer.Serialize(new { data = updates }), Encoding.UTF8, "application/json");
            request.Headers.Add("apikey", session.Key);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            using var response = await client.SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode) return false;
            using var user = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token));
            if (Text(user.RootElement, "id") == session.UserId && ReadProfile(user.RootElement) is var profile &&
                profile != session.Profile)
                SaveSession(session with { Profile = profile });
            return updates.Keys.Any(k => k.StartsWith("mochi_list_") || k.StartsWith("mochi_folder_"));
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or
            IOException or UnauthorizedAccessException) { return false; }
    }

    internal System.Windows.Media.Imaging.BitmapSource? DisplayAvatar()
    {
        if (Session is not { Profile.AvatarData: { Length: > 0 } preview } active) return null;
        try
        {
            if (File.Exists(AvatarPath))
            {
                var saved = JsonSerializer.Deserialize<SavedAvatar>(Protector.Unprotect(File.ReadAllBytes(AvatarPath)));
                if (saved?.Project == active.Project && saved.UserId == active.UserId && saved.Image?.Preview == preview)
                    return CloudAvatar.ReadPng(saved.Image.Png);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
            System.Security.Cryptography.CryptographicException or NotSupportedException or ArgumentException or FormatException) { }
        return CloudAvatar.Decode(preview);
    }

    public async Task UpdateProfileAsync(string nickname, PickedAvatar? selection, bool resetAvatar = false)
    {
        if (Busy || Session is null || NeedsLogin) throw new InvalidOperationException("请确认已登录并等待当前同步完成");
        nickname = nickname.Trim();
        if (nickname.Length is 0 or > 40 || nickname.Any(char.IsControl))
            throw new ArgumentException("请输入 1–40 个字符的昵称");
        string? avatarData = resetAvatar ? "" : selection?.Preview;
        if (avatarData is { Length: > CloudAvatar.MaxEncodedLength })
            throw new ArgumentException("头像文件超出大小限制");
        Busy = true;
        try
        {
            var active = Session.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(1)
                ? await RefreshAsync(Session) : Session;
            var data = new Dictionary<string, string> { ["nickname"] = nickname };
            if (avatarData is not null) data["mochi_avatar"] = avatarData;
            using var request = new HttpRequestMessage(HttpMethod.Put, active.Project + "/auth/v1/user");
            request.Headers.Add("apikey", active.Key);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", active.AccessToken);
            request.Content = new StringContent(JsonSerializer.Serialize(new { data }), Encoding.UTF8, "application/json");
            using var response = await client.SendAsync(request);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                NeedsLogin = true;
                throw new InvalidOperationException("登录已过期，请重新登录后保存资料");
            }
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"云端未保存资料（{(int)response.StatusCode}）");
            using var user = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
            if (Text(user.RootElement, "id") != active.UserId) throw new InvalidDataException("云端返回了不同的账号");
            var profile = ReadProfile(user.RootElement);
            if (selection is not null && !resetAvatar && profile.AvatarData == avatarData)
                WriteAtomic(AvatarPath, Protector.Protect(JsonSerializer.SerializeToUtf8Bytes(
                    new SavedAvatar(active.Project, active.UserId, selection))));
            else if (resetAvatar) File.Delete(AvatarPath);
            if (avatarData is not null) AvatarRevision++;
            SaveSession(active with { Profile = profile });
            nextProfileCheck = DateTimeOffset.UtcNow.AddMinutes(1);
        }
        finally { Busy = false; StateChanged?.Invoke(); }
    }

    public async Task<bool> SignOutAsync()
    {
        if (Busy) throw new InvalidOperationException("请等待当前操作完成");
        if (Session is not { } active) return true;
        Busy = true;
        try
        {
            SaveBinding(active);
            File.Delete(SessionPath);
            Session = null;
            NeedsLogin = false;
            Status = "已退出本机";
            if (active.ExpiresAt <= DateTimeOffset.UtcNow) return false;
            using var request = new HttpRequestMessage(HttpMethod.Post, active.Project + "/auth/v1/logout?scope=local");
            request.Headers.Add("apikey", active.Key);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", active.AccessToken);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var response = await client.SendAsync(request, timeout.Token);
            return response.IsSuccessStatusCode || response.StatusCode is HttpStatusCode.Unauthorized or
                HttpStatusCode.Forbidden or HttpStatusCode.NotFound;
        }
        catch (Exception ex) when (Session is null && (ex is HttpRequestException or OperationCanceledException))
        {
            return false;
        }
        finally { Busy = false; StateChanged?.Invoke(); }
    }

    public async Task SendRecoveryEmailAsync(string project, string key, string email)
    {
        (project, key) = CloudConnection.Validate(project, key);
        if (string.IsNullOrWhiteSpace(email)) throw new ArgumentException("请输入账号邮箱");
        using var response = await PostAsync(project, key, null, "/auth/v1/recover", new { email = email.Trim() });
    }

    public async Task ResetPasswordAsync(string project, string key, string email, string proof, string password)
    {
        (project, key) = CloudConnection.Validate(project, key);
        ValidatePassword(password);
        using var response = await PostAsync(project, key, null, "/auth/v1/verify",
            CloudConnection.RecoveryProof(project, email.Trim(), proof));
        var recovery = ReadSession(response.RootElement, project, key, email.Trim());
        string verified = Text(response.RootElement.GetProperty("user"), "email");
        if (!verified.Equals(email.Trim(), StringComparison.OrdinalIgnoreCase) ||
            Binding is { } current && (current.UserId != recovery.UserId || current.Project != project))
            throw new InvalidOperationException("重置邮件对应的账号与当前待办账号不一致");
        await SendPasswordAsync(recovery, password);
    }

    public async Task ChangePasswordAsync(string currentPassword, string nextPassword)
    {
        if (Busy || Session is not { } current || NeedsLogin) throw new InvalidOperationException("请先登录并等待同步结束");
        ValidatePassword(nextPassword);
        if (string.IsNullOrEmpty(currentPassword)) throw new ArgumentException("请输入当前密码");
        Busy = true;
        try
        {
            using var response = await PostAsync(current.Project, current.Key, null, "/auth/v1/token?grant_type=password",
                new { email = current.Email, password = currentPassword });
            var verified = ReadSession(response.RootElement, current.Project, current.Key, current.Email);
            if (verified.UserId != current.UserId) throw new InvalidOperationException("当前密码对应的账号发生变化");
            await SendPasswordAsync(verified, nextPassword);
            SaveSession(verified with { JoinedAt = current.JoinedAt });
        }
        finally { Busy = false; StateChanged?.Invoke(); }
    }

    private async Task SendPasswordAsync(CloudSession session, string password)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, session.Project + "/auth/v1/user");
        request.Headers.Add("apikey", session.Key);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        request.Content = new StringContent(JsonSerializer.Serialize(new { password }), Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"云端未修改密码（{(int)response.StatusCode}）。请检查密码要求或重新申请重置邮件。");
    }

    private static void ValidatePassword(string password)
    {
        if (password.Length is < 8 or > 128) throw new ArgumentException("新密码请输入 8–128 个字符");
    }

    private async Task<CloudReply> FetchAsync(CloudSession session, List<PhoneTaskEdit> edits)
    {
        using var document = await PostAsync(session.Project, session.Key, session.AccessToken,
            "/rest/v1/rpc/mochi_sync_v1", new { edits });
        return ReadReply(document.RootElement);
    }

    private static CloudReply ReadReply(JsonElement data)
    {
        var reply = data.Deserialize<CloudReply>();
        if (reply?.Tasks is null || reply.Deleted is null || reply.Conflicts is null)
            throw new InvalidDataException("云端返回的待办格式无效");
        return reply;
    }

    internal async Task<ShelfPacket> ExchangeLibraryAsync(CloudSession session,ShelfPacket packet)
    {
        if (Busy) throw new InvalidOperationException("云同步正在运行");
        Busy = true;
        try
        {
            if (session.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(1)) session = await RefreshAsync(session);
            return await SendLibraryAsync(session, packet);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            try { return await SendLibraryAsync(await RefreshAsync(session), packet); }
            catch (HttpRequestException retry) when (retry.StatusCode == HttpStatusCode.Unauthorized) { NeedsLogin = true; throw; }
        }
        finally { Busy = false; }
    }

    private async Task<ShelfPacket> SendLibraryAsync(CloudSession session, ShelfPacket packet)
    {
        using var doc=await PostAsync(session.Project,session.Key,session.AccessToken,"/rest/v1/rpc/mochi_library_v1",new {packet});
        return doc.RootElement.Deserialize<ShelfPacket>() ?? throw new InvalidDataException("云端资料库响应无效");
    }

    private async Task<JsonDocument> PostAsync(string project, string key, string? access, string path, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, project + path);
        request.Headers.Add("apikey", key);
        if (access is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request);
        if (!response.IsSuccessStatusCode)
        {
            string detail = response.StatusCode switch
            {
                HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized when access is null => "登录资料无效或会话过期，请核对账号并重新登录",
                HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => "云同步会话无效，请重新登录",
                HttpStatusCode.NotFound => "找不到云同步接口，请在 Supabase 项目执行初始化 SQL",
                HttpStatusCode.BadRequest => "云端未接受这批待办，请检查项目的同步 SQL 版本",
                _ => $"云同步暂不可用（{(int)response.StatusCode}）"
            };
            throw new HttpRequestException(detail, null, response.StatusCode);
        }
        return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
    }

    private static CloudSession ReadSession(JsonElement data, string project, string key, string email) => new(
        project, key, email, data.GetProperty("user").GetProperty("id").GetString()!,
        data.GetProperty("access_token").GetString()!, data.GetProperty("refresh_token").GetString()!,
        DateTimeOffset.UtcNow.AddSeconds(data.GetProperty("expires_in").GetInt32()), DateTimeOffset.UtcNow,
        ReadProfile(data.GetProperty("user")));

    private static CloudProfile ReadProfile(JsonElement user)
    {
        if (!user.TryGetProperty("user_metadata", out var metadata) || metadata.ValueKind != JsonValueKind.Object)
            return new("", "");
        string nickname = new[] { "nickname", "display_name", "full_name", "name" }
            .Select(key => Text(metadata, key)).FirstOrDefault(value => value.Length is > 0 and <= 80) ?? "";
        string? data = metadata.TryGetProperty("mochi_avatar", out var avatar) && avatar.ValueKind == JsonValueKind.String
            ? avatar.GetString() : null;
        var lists = metadata.EnumerateObject().Where(field => field.Name.StartsWith("mochi_list_", StringComparison.Ordinal)
                && field.Value.ValueKind == JsonValueKind.String)
            .Select(field => TaskOrganization.ListName(field.Value.GetString())).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Take(100);
        return new(nickname, Text(metadata, "avatar_url"), data is { Length: > CloudAvatar.MaxEncodedLength } ? null : data,
            string.Join('\n', lists), Text(metadata, "mochi_windows_activity"), Text(metadata, "mochi_android_activity"),
            string.Join('\n', metadata.EnumerateObject().Where(f => f.Name.StartsWith("mochi_folder_", StringComparison.Ordinal) &&
                f.Value.ValueKind == JsonValueKind.String).Select(f => f.Value.GetString()).Order(StringComparer.Ordinal)), Text(metadata, "mochi_wake_room"));
    }

    private static string Text(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object &&
        value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String
        ? item.GetString()!.Trim() : "";

    private void SaveSession(CloudSession session)
    {
        SaveBinding(session);
        WriteAtomic(SessionPath, Protector.Protect(JsonSerializer.SerializeToUtf8Bytes(session)));
        Session = session;
    }

    private static CloudBinding ToBinding(CloudSession session) =>
        new(session.Project, session.Key, session.Email, session.UserId, session.JoinedAt);

    private void SaveBinding(CloudSession session)
    {
        var binding = ToBinding(session);
        if (binding != Binding || !File.Exists(BindingPath))
            WriteAtomic(BindingPath, JsonSerializer.SerializeToUtf8Bytes(binding));
        Binding = binding;
    }

    public List<PhoneTaskEdit> Plan(IReadOnlyList<TodoTask> snapshot)
    {
        var byId = snapshot.ToDictionary(task => task.Id);
        var batch = new List<PhoneTaskEdit>();
        int bytes = 0;
        foreach (Guid id in snapshot.Reverse().Select(task => task.Id).Concat(Ledger.Baseline.Keys).Distinct())
        {
            if (Ledger.Conflicts.ContainsKey(id)) continue;
            var current = byId.GetValueOrDefault(id);
            var original = Ledger.Baseline.GetValueOrDefault(id);
            if (Same(current, original?.Task)) continue;
            bool newCompletion = current is { Done: true, CompletedAt: { } completed } &&
                Session is { } session && completed >= session.JoinedAt;
            var item = new PhoneTaskEdit(id, original?.Tag, current, newCompletion);
            int size = JsonSerializer.SerializeToUtf8Bytes(item).Length + 1;
            if (batch.Count == 100 || (batch.Count > 0 && bytes + size > 1_500_000)) break;
            batch.Add(item);
            bytes += size;
        }
        return batch;
    }

    public (List<TodoTask> Tasks, CloudLedger Ledger) Merge(IReadOnlyList<TodoTask> local,
        IReadOnlyList<TodoTask> snapshot, List<PhoneTaskEdit> edits, CloudReply reply)
    {
        var localById = local.ToDictionary(task => task.Id);
        var snapshotById = snapshot.ToDictionary(task => task.Id);
        var remote = reply.Tasks.ToDictionary(row => row.Task.Id);
        var deleted = reply.Deleted.ToDictionary(row => row.Id);
        var sent = edits.Select(edit => edit.Id).ToHashSet();
        var rejected = reply.Conflicts.ToHashSet();
        var baseline = new Dictionary<Guid, CloudConflict>(Ledger.Baseline);
        var conflicts = new Dictionary<Guid, CloudConflict>(Ledger.Conflicts);
        var merged = new List<TodoTask>();
        foreach (Guid id in local.Select(task => task.Id).Concat(reply.Tasks.Select(row => row.Task.Id))
                     .Concat(snapshotById.Keys).Concat(Ledger.Baseline.Keys).Concat(deleted.Keys).Concat(conflicts.Keys).Distinct())
        {
            var current = localById.GetValueOrDefault(id);
            var before = snapshotById.GetValueOrDefault(id);
            var cloud = remote.GetValueOrDefault(id);
            var original = Ledger.Baseline.GetValueOrDefault(id);
            string? remoteTag = cloud?.Tag ?? deleted.GetValueOrDefault(id)?.Tag;
            bool accepted = sent.Contains(id) && !rejected.Contains(id);
            bool newerLocal = !Same(current, before);
            bool unsentLocal = !sent.Contains(id) && !Same(current, original?.Task);
            if (rejected.Contains(id) || conflicts.ContainsKey(id) ||
                (unsentLocal && original?.Tag != remoteTag))
            {
                if (TaskOrganization.Merge(original?.Task, current, cloud?.Task) is { } combined)
                {
                    baseline[id] = new CloudConflict(remoteTag, cloud!.Task);
                    conflicts.Remove(id);
                    merged.Add(combined);
                    continue;
                }
                conflicts[id] = new CloudConflict(remoteTag, cloud?.Task);
                if (current is not null) merged.Add(current);
                continue;
            }
            if (accepted || !unsentLocal)
            {
                if (remoteTag is null) baseline.Remove(id);
                else baseline[id] = new CloudConflict(remoteTag, cloud?.Task);
            }
            var selected = newerLocal || unsentLocal ? current : cloud?.Task;
            if (selected is not null) merged.Add(selected);
        }
        return (merged, new CloudLedger(baseline, conflicts));
    }

    public void SaveLedger(CloudLedger ledger)
    {
        if (JsonSerializer.Serialize(Ledger) != JsonSerializer.Serialize(ledger))
            WriteAtomic(LedgerPath, JsonSerializer.SerializeToUtf8Bytes(ledger));
        Ledger = ledger;
    }

    public void RememberSuccess(int remoteCount, bool hasPending)
    {
        SaveReceipt(remoteCount);
        Status = Ledger.Conflicts.Count > 0 ? $"{Ledger.Conflicts.Count} 条待处理冲突"
            : hasPending ? "部分修改待同步" : "同步成功";
    }

    internal void RememberLibrarySuccess()
    {
        SaveReceipt(LastSync?.RemoteCount ?? 0);
        Status = "共享资料库已同步";
    }

    private void SaveReceipt(int remoteCount)
    {
        var receipt = new CloudSyncReceipt(DateTimeOffset.UtcNow, remoteCount);
        WriteAtomic(ReceiptPath, JsonSerializer.SerializeToUtf8Bytes(receipt));
        LastSync = receipt;
    }

    public static bool Same(TodoTask? first, TodoTask? second)
    {
        if (ReferenceEquals(first, second)) return true;
        if (first is null || second is null) return false;
        var left = first.Attachments; var right = second.Attachments;
        if (!ReferenceEquals(left, right) && ((left?.Count ?? 0) != (right?.Count ?? 0) ||
            left is { Count: > 0 } && !left.Zip(right!).All(pair => pair.First.Name == pair.Second.Name &&
                pair.First.Data.AsSpan().SequenceEqual(pair.Second.Data)))) return false;
        var a = first.WithoutFiles(); var b = second.WithoutFiles();
        return a.SeriesCarry is null && b.SeriesCarry is null ? JsonSerializer.Serialize(a) == JsonSerializer.Serialize(b)
            : System.Text.Json.Nodes.JsonNode.DeepEquals(JsonSerializer.SerializeToNode(a), JsonSerializer.SerializeToNode(b));
    }

    private static void WriteAtomic(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
