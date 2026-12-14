using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MoChiTodo;

internal sealed class CloudWakeListener(Action<bool> wake) : IDisposable
{
    internal static readonly string Sender = Guid.NewGuid().ToString("N");
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(4) };
    private CancellationTokenSource? lifetime;
    private string? identity;
    private volatile bool connected;
    public bool Connected => connected;

    internal static bool ValidRoom(string? room) => room is { Length: 32 } && Guid.TryParseExact(room, "N", out _);
    public void Configure(CloudSession? session)
    {
        string? room = session?.Profile?.WakeRoom;
        string? next = session is not null && ValidRoom(room) ? session.Project + "|" + session.AccessToken + "|" + room : null;
        if (identity == next) return;
        Dispose();
        identity = next;
        if (next is null) return;
        var stop = new CancellationTokenSource();
        lifetime = stop;
        _ = Task.Run(async () =>
        {
            try { await ListenAsync(session!, room!, stop.Token); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            finally { stop.Dispose(); }
        });
    }
    public void Dispose()
    {
        identity = null; connected = false;
        lifetime?.Cancel(); lifetime = null;
    }

    internal static async Task<bool> PublishAsync(CloudSession session, bool catalog, string? sender = null)
    {
        if (!ValidRoom(session.Profile?.WakeRoom)) return false;
        try
        {
            var message = new { topic = "mochi-" + session.Profile!.WakeRoom, @event = catalog ? "catalog" : "changed",
                payload = new { sender = sender ?? Sender }, @private = false };
            using var request = new HttpRequestMessage(HttpMethod.Post, session.Project + "/realtime/v1/api/broadcast");
            request.Headers.Add("apikey", session.Key);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
            request.Content = new StringContent(JsonSerializer.Serialize(new { messages = new[] { message } }), Encoding.UTF8, "application/json");
            using var response = await Http.SendAsync(request);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { return false; }
    }

    private async Task ListenAsync(CloudSession session, string room, CancellationToken stop)
    {
        var url = new UriBuilder(session.Project) { Scheme = "wss", Port = -1, Path = "/realtime/v1/websocket",
            Query = "vsn=1.0.0&apikey=" + Uri.EscapeDataString(session.Key) }.Uri;
        string channel = "realtime:mochi-" + room;
        int retry = 1;
        while (!stop.IsCancellationRequested)
        {
            using var socket = new ClientWebSocket();
            using var connection = CancellationTokenSource.CreateLinkedTokenSource(stop);
            Task? heartbeat = null;
            try
            {
                connection.CancelAfter(TimeSpan.FromSeconds(12));
                await socket.ConnectAsync(url, connection.Token);
                await SendAsync(socket, channel, "phx_join", "1", new { config = new { broadcast = new { self = false, ack = false },
                    presence = new { enabled = false }, postgres_changes = Array.Empty<object>(), @private = false }, access_token = session.AccessToken }, connection.Token);
                var buffer = new byte[4096];
                bool joined = false;
                while (socket.State == WebSocketState.Open)
                {
                    using var frame = new MemoryStream();
                    WebSocketReceiveResult part;
                    do
                    {
                        part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), connection.Token);
                        if (part.MessageType != WebSocketMessageType.Text || frame.Length + part.Count > 16384)
                            throw new IOException("实时通道已关闭");
                        frame.Write(buffer, 0, part.Count);
                    } while (!part.EndOfMessage);
                    using var json = JsonDocument.Parse(frame.ToArray());
                    var root = json.RootElement;
                    string? topic = root.GetProperty("topic").GetString(), kind = root.GetProperty("event").GetString();
                    if (topic == channel && kind is "phx_error" or "phx_close") break;
                    if (topic == channel && kind == "phx_reply" && root.GetProperty("ref").GetString() == "1")
                    {
                        if (root.GetProperty("payload").GetProperty("status").GetString() != "ok") break;
                        if (!joined)
                        {
                            stop.ThrowIfCancellationRequested();
                            joined = true; retry = 1; connected = true;
                            heartbeat = HeartbeatAsync(socket, connection);
                            wake(false); // Catch up between the initial request and the subscription acknowledgement.
                        }
                    }
                    else if (joined && topic == channel && kind == "broadcast")
                    {
                        var body = root.GetProperty("payload");
                        string? name = body.GetProperty("event").GetString();
                        if (name is "changed" or "catalog" && body.GetProperty("payload").TryGetProperty("sender", out var from) &&
                            from.ValueKind == JsonValueKind.String && from.GetString() != Sender) wake(name == "catalog");
                    }
                    if (joined) connection.CancelAfter(TimeSpan.FromSeconds(52));
                }
            }
            catch (Exception ex) when (ex is WebSocketException or IOException or JsonException or
                OperationCanceledException or InvalidOperationException or System.Collections.Generic.KeyNotFoundException) { }
            finally
            {
                if (!stop.IsCancellationRequested) connected = false;
                connection.Cancel();
                if (heartbeat is not null) await heartbeat;
            }
            await Task.Delay(TimeSpan.FromSeconds(retry), stop);
            retry = Math.Min(30, retry * 2);
        }
    }

    private static Task SendAsync(ClientWebSocket socket, string topic, string kind, string reference, object payload, CancellationToken token) =>
        socket.SendAsync(new ArraySegment<byte>(JsonSerializer.SerializeToUtf8Bytes(new { topic, @event = kind, @ref = reference, payload })),
            WebSocketMessageType.Text, true, token);

    private static async Task HeartbeatAsync(ClientWebSocket socket, CancellationTokenSource connection)
    {
        try
        {
            for (int sequence = 2; ; sequence++)
            {
                await Task.Delay(TimeSpan.FromSeconds(20), connection.Token);
                await SendAsync(socket, "phoenix", "heartbeat", sequence.ToString(), new { }, connection.Token);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or InvalidOperationException or OperationCanceledException or IOException)
        { connection.Cancel(); }
    }
}
