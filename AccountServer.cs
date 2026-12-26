using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace HaloReloaded;

internal sealed record LinkCode(string Code, int Seconds);
internal sealed record LinkNumber(string Number, string Name, string Xuid);
internal sealed record LinkRequest(string Number, string Platform);
// The server does not know the first machine's platform until that machine has asked for a code.
internal sealed record Machine(string Id, string? Platform, bool You, bool CanRemove);
internal sealed record Account(string Xuid, string Name, Machine[] Machines, LinkRequest? Request = null);
// Version is only ever compared for equality and sent back. Age is in seconds.
internal sealed record ServerCopy(long Version, long Age, long Size, bool Deleted);

// Status is null when the server could not be reached.
internal sealed class AccountException(HttpStatusCode? status, string message) : IOException(message)
{
    public HttpStatusCode? Status { get; } = status;
    public bool Temporary => Status is null or >= HttpStatusCode.InternalServerError and not HttpStatusCode.InsufficientStorage;
}

// Halo 3 Online's calls for one account on several machines. Codes and sign-ins are never part of an address.
internal sealed class AccountServer(HttpMessageHandler? handler = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HttpClient client = new(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false })
    {
        BaseAddress = new Uri(AccountSignIn.Server), Timeout = TimeSpan.FromMinutes(1),
        MaxResponseContentBufferSize = 8 * 1024 * 1024,
        DefaultRequestHeaders = { { "User-Agent", "Halo-Reloaded/1.0" } }
    };
    internal static bool ValidCode(string code) => code.Length == 6 && code.All("23456789ABCDEFGHJKLMNPQRSTUVWXYZ".Contains);
    internal TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(2);

    // The same registration as the games. Only an explicit request for a new profile can make
    // this call. Never send a bearer token here (the game endpoint can also rename accounts).
    internal async Task<AccountSignIn> Create(string name, CancellationToken token)
    {
        JsonElement json;
        try
        {
            json = await Post<JsonElement>("/xlive/v1/accounts", null, new { gamertag = name }, token);
        }
        catch (AccountException e) when (e.Status == HttpStatusCode.BadRequest)
        {
            throw new AccountException(e.Status, "That gamertag can’t be used online.");
        }
        catch (AccountException e) when (e.Status == HttpStatusCode.TooManyRequests)
        {
            throw new AccountException(e.Status, "Too many profiles created recently. Try again later.");
        }
        string? Field(string key) => json.ValueKind == JsonValueKind.Object && json.TryGetProperty(key, out var value)
            && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        string? id = Field("xuid"), secret = Field("token");
        if (Field("gamertag") != name || !ProfileFiles.ValidId(id) || !AccountSignIn.ValidToken(secret))
            throw Unusable();
        return new(id!.ToUpperInvariant(), name, secret!);
    }

    public Task<LinkCode> Start(string signIn, string platform, CancellationToken token) =>
        Post<LinkCode>("/account/v1/link/start", signIn, new { platform }, token);

    public async Task<LinkNumber> Join(string code, string platform, string tokenHash, CancellationToken token)
    {
        try
        {
            var link = await Post<LinkNumber>("/account/v1/link/join", null, new { code, platform, tokenHash }, token);
            return ProfileFiles.ValidId(link.Xuid) ? link : throw Unusable();
        }
        catch (AccountException e) when (e.Status is HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            throw new AccountException(e.Status, "That code is wrong, used or expired. Get a new one on your other device.");
        }
        catch (AccountException e) when (e.Status == HttpStatusCode.TooManyRequests)
        {
            throw new AccountException(e.Status, "Too many wrong codes. Try again in an hour.");
        }
    }

    public Task Answer(string signIn, string number, bool approve, CancellationToken token) =>
        Post<JsonElement>("/account/v1/link/answer", signIn, new { number, approve }, token);

    public async Task<Account> Devices(string signIn, CancellationToken token)
    {
        var account = await Read<Account>(await Send(HttpMethod.Get, "/account/v1/devices", signIn, null, token), token);
        return ProfileFiles.ValidId(account.Xuid) && account is { Name.Length: > 0, Machines.Length: > 0 } ? account : throw Unusable();
    }

    public Task Remove(string signIn, string id, CancellationToken token) =>
        Post<JsonElement>("/account/v1/devices/remove", signIn, new { id }, token);

    private sealed record Saves(Dictionary<string, ServerCopy> Items);
    public async Task<Dictionary<string, ServerCopy>> Items(string signIn, CancellationToken token) =>
        (await Read<Saves>(await Send(HttpMethod.Get, "/sync/v1", signIn, null, token), token)).Items ?? throw Unusable();

    public async Task<(long Version, byte[] Data)> Download(string signIn, string item, CancellationToken token)
    {
        using var reply = await Send(HttpMethod.Get, "/sync/v1/" + item, signIn, null, token);
        if (!reply.Headers.TryGetValues("X-Version", out var values) || !long.TryParse(values.First(), out long version))
            throw Unusable();
        return (version, await reply.Content.ReadAsByteArrayAsync(token));
    }

    private sealed record Saved(long Version);
    public async Task<long> Upload(string signIn, string item, long from, long age, byte[] data, CancellationToken token)
    {
        var content = new ByteArrayContent(data);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        content.Headers.ContentLength = data.Length;
        content.Headers.Add("X-Base-Version", from.ToString());
        content.Headers.Add("X-Changed-Seconds", age.ToString());
        return (await Read<Saved>(await Send(HttpMethod.Put, "/sync/v1/" + item, signIn, content, token), token)).Version;
    }

    private async Task<T> Post<T>(string path, string? signIn, object body, CancellationToken token)
    {
        // Sent whole, with its length, like every other body.
        var content = JsonContent.Create(body, body.GetType(), options: Json);
        await content.LoadIntoBufferAsync();
        return await Read<T>(await Send(HttpMethod.Post, path, signIn, content, token), token);
    }

    private static async Task<T> Read<T>(HttpResponseMessage reply, CancellationToken token)
    {
        using (reply)
        {
            try { return JsonSerializer.Deserialize<T>(await reply.Content.ReadAsByteArrayAsync(token), Json) ?? throw Unusable(); }
            catch (JsonException) { throw Unusable(); }
        }
    }

    private async Task<HttpResponseMessage> Send(HttpMethod method, string path, string? signIn, HttpContent? content,
        CancellationToken token)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        if (signIn != null) request.Headers.Authorization = new("Bearer", signIn);
        HttpResponseMessage reply;
        try { reply = await client.SendAsync(request, token); }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !token.IsCancellationRequested)
        {
            throw new AccountException(null, "Couldn’t reach Halo 3 Online. Check your connection and try again.");
        }
        if (reply.IsSuccessStatusCode) return reply;
        using (reply)
            throw reply.StatusCode == HttpStatusCode.Unauthorized
                ? new AccountException(reply.StatusCode, "Halo 3 Online didn’t accept this device’s sign-in.") : Unusable(reply.StatusCode);
    }

    private static AccountException Unusable(HttpStatusCode status = HttpStatusCode.InternalServerError) =>
        new(status, "Halo 3 Online couldn’t do that. Try again in a few minutes.");
}
