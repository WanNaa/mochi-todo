using System;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace MoChiTodo;

internal sealed class PhoneSyncServer
{
    public const int Port = 48653;
    public const string SettingsFile = "phone-sync.json";
    private static readonly JsonSerializerOptions Wire = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly string config;
    private readonly Func<PhoneTaskRequest, CancellationToken, Task<string?>> apply;
    private WebApplication? app;
    private X509Certificate2? certificate;
    private string? token;
    internal LanChangeFeed Changes { get; } = new();

    internal Func<(bool Tasks, bool Library)> ReadScopes { get; init; } = () => (true,true);
    public PhoneSyncServer(string root, Func<PhoneTaskRequest, CancellationToken, Task<string?>> apply)
    {
        config = Path.Combine(root, SettingsFile);
        this.apply = apply;
    }

    public bool IsRunning => app is not null;
    public bool Enabled => File.Exists(config) && ReadIdentity().Enabled;

    public async Task StartAsync(int port = Port)
    {
        if (app is not null) return;
        Identity identity = File.Exists(config) ? ReadIdentity() : NewIdentity();
        var cert = new X509Certificate2(Convert.FromBase64String(identity.Certificate), (string?)null,
            X509KeyStorageFlags.UserKeySet);
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        { Args = [], ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 4_000_000;
            options.Limits.MaxConcurrentConnections = 12;
            options.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(20);
            options.Listen(IPAddress.Any, port, endpoint => endpoint.UseHttps(cert));
        });
        var server = builder.Build();
        byte[] expected = Encoding.ASCII.GetBytes("Bearer " + identity.Token);
        bool Authorized(HttpContext context) =>
            context.Connection.RemoteIpAddress is { } remote && IsLocalAddress(remote) &&
            CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(context.Request.Headers.Authorization.ToString()));
        server.MapGet("/mochi/v1/scope", (HttpContext context) =>
        {
            if (!Authorized(context)) return Results.Unauthorized();
            var scope = ReadScopes();
            // Bit 0 selects tasks, bit 1 selects the shared library.
            return Results.Text(((scope.Tasks ? 1 : 0) | (scope.Library ? 2 : 0)).ToString());
        });
        server.MapGet("/mochi/v1/changes", async (HttpContext context) =>
        {
            if (!Authorized(context)) return Results.Unauthorized();
            string previous = context.Request.Query["since"].ToString();
            if (!Guid.TryParseExact(previous, "N", out _)) return Results.BadRequest();
            string version = await Changes.WaitAsync(previous, context.RequestAborted);
            return Results.Text(version);
        });
        server.MapPost("/mochi/v1/sync", async (HttpContext context) =>
        {
            if (!Authorized(context))
                return Results.Unauthorized();

            PhoneTaskRequest? request;
            try { request = await JsonSerializer.DeserializeAsync<PhoneTaskRequest>(context.Request.Body, Wire, context.RequestAborted); }
            catch (JsonException) { return Results.BadRequest(); }
            if (!PhoneTaskSync.Valid(request)) return Results.BadRequest();
            string? json = await apply(request!, context.RequestAborted);
            return json is null ? Results.StatusCode(503) : Results.Text(json, "application/json", Encoding.UTF8);
        });
        try
        {
            await server.StartAsync().ConfigureAwait(false);
            WriteIdentity(identity with { Enabled = true });
            certificate = cert;
            token = identity.Token;
            app = server;
        }
        catch
        {
            await server.DisposeAsync().ConfigureAwait(false);
            cert.Dispose();
            throw;
        }
    }

    public async Task PauseAsync()
    {
        WriteIdentity(ReadIdentity() with { Enabled = false });
        await StopAsync();
    }

    public async Task StopAsync()
    {
        if (app is not { } server) return;
        app = null;
        Changes.Advance();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try { await server.StopAsync(timeout.Token).ConfigureAwait(false); }
        finally
        {
            await server.DisposeAsync().ConfigureAwait(false);
            certificate?.Dispose();
            certificate = null;
        }
    }

    public string PairingCode(IPAddress address, int port = Port)
    {
        var pairing = new
        {
            Host = address.ToString(), Port = port, Token = token,
            Fingerprint = certificate!.GetCertHashString(HashAlgorithmName.SHA256)
        };
        return "mochi1:" + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(pairing));
    }

    public static string Serialize(PhoneTaskReply reply) => JsonSerializer.Serialize(reply, Wire);

    public static bool IsLocalAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        byte[] ip = address.GetAddressBytes();
        return ip.Length == 4 && (ip[0] is 10 or 127 ||
            (ip[0] == 172 && ip[1] is >= 16 and <= 31) ||
            (ip[0] == 192 && ip[1] == 168));
    }

    private Identity ReadIdentity() => JsonSerializer.Deserialize<Identity>(File.ReadAllText(config))
        ?? throw new InvalidDataException("手机同步设置无法读取");

    private void WriteIdentity(Identity identity)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(config)!);
        string temp = config + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(identity));
            File.Move(temp, config, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static Identity NewIdentity()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=MoChi Todo LAN", rsa, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature |
            X509KeyUsageFlags.KeyEncipherment, true));
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        return new Identity(false, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
            Convert.ToBase64String(cert.Export(X509ContentType.Pfx)));
    }

    private sealed record Identity(bool Enabled, string Token, string Certificate);
}
