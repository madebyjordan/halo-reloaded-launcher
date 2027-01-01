using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HaloReloaded.Tests;

internal enum Fault { None, Lost, ReplyLost, Hang, Unavailable, Odd, Broken }

// Follows the account calls of Halo 3 Online's server.js, without a network. It checks what the launchers send.
internal sealed class StandIn : HttpMessageHandler
{
    internal sealed record Device(string Id, string Platform, string TokenHash);
    internal sealed class Player(string xuid, string name, string tokenHash)
    {
        public string Xuid = xuid, Name = name, TokenHash = tokenHash;
        public string? Platform;
        public List<Device> Devices = [];
        public Dictionary<string, (long Version, long Changed, byte[] Data)> Saves = [];
    }
    private sealed class Link(Player account, string by, long expires)
    {
        public Player Account = account;
        public string By = by;
        public long Expires = expires;
        public string? Number, Platform, TokenHash;
        public bool? Approved;
    }

    private const string Letters = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
    private readonly object gate = new();
    private readonly Dictionary<string, Link> links = [];
    private int wrong, codes;
    private long version = 1766275200000;
    public List<Player> Players = [];
    public List<string> Calls = [];
    // Seconds, and the server's own.
    public long Time = 1_000_000;
    public int Seconds = 300;
    public bool Full;
    // Transfers of these items get 429.
    public string Slow = "";
    // With the first.
    public int Most = 10;
    // The last code given out.
    public string Code = "";
    public Func<string, Fault> Trouble = _ => Fault.None;

    public Player Register(string xuid, string name, string token)
    {
        var player = new Player(xuid, name, AccountSignIn.Hash(token));
        Players.Add(player);
        return player;
    }

    public void Restart() { lock (gate) links.Clear(); }
    public long Version(Player player, string item = "settings") => player.Saves.TryGetValue(item, out var s) ? s.Version : 0;
    public int Count(string call) { lock (gate) return Calls.Count(c => c == call); }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        string call = request.Method + " " + request.RequestUri!.PathAndQuery;
        if (request.RequestUri.GetLeftPart(UriPartial.Authority) != AccountSignIn.Server ||
            !Regex.IsMatch(call, @"\A(POST /xlive/v1/accounts|POST /account/v1/(link/(start|join|answer)|devices/remove)|GET /(account/v1/devices|sync/v1(/[a-z-]+)?)|PUT /sync/v1/[a-z-]+)\z"))
            throw new InvalidOperationException("Unexpected call " + call);
        if (request.Headers.Date != null) throw new InvalidOperationException("The launcher sent a date.");
        var fault = Trouble(call);
        lock (gate) Calls.Add(call);
        if (fault == Fault.Hang) await Task.Delay(Timeout.Infinite, token);
        if (fault == Fault.Lost) throw new HttpRequestException("Lost");
        if (fault == Fault.Broken) throw new InvalidOperationException("Broken");
        if (fault == Fault.Odd)
        {
            var page = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html></html>") };
            page.Content.Headers.Remove("Content-Type");
            page.Content.Headers.TryAddWithoutValidation("Content-Type", "text/html; charset=utf8");
            return page;
        }
        if (fault == Fault.Unavailable) return new(HttpStatusCode.ServiceUnavailable);
        if (request.Method != HttpMethod.Get && request.Content?.Headers.ContentLength == null) return new(HttpStatusCode.LengthRequired);
        byte[] body = request.Content == null ? [] : await request.Content.ReadAsByteArrayAsync(token);
        HttpResponseMessage reply;
        lock (gate) reply = Answer(request, call, body);
        if (fault == Fault.ReplyLost) throw new HttpRequestException("Lost");
        return reply;
    }

    private static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
    private static HttpResponseMessage Refuse(HttpStatusCode status) => Json(new { error = "refused" }, status);

    private HttpResponseMessage Answer(HttpRequestMessage request, string call, byte[] body)
    {
        var json = call.StartsWith("POST") ? JsonDocument.Parse(body).RootElement : default;
        string? Text(string key) => json.TryGetProperty(key, out var v) ? v.GetString() : null;
        static bool Known(string? platform) => platform is "windows" or "mac" or "linux" or "android";
        if (call == "POST /xlive/v1/accounts")
        {
            if (request.Headers.Authorization != null) throw new InvalidOperationException("Registration must be anonymous.");
            string tag = Text("gamertag")!;
            if (!PlayerProfiles.ValidName(tag)) return Refuse(HttpStatusCode.BadRequest);
            if (Players.Any(p => p.Name.Equals(tag, StringComparison.OrdinalIgnoreCase))) return Refuse(HttpStatusCode.Conflict);
            string key = AccountSignIn.NewToken();
            var created = Register($"0009000000{Players.Count + 1:X6}", tag, key);
            return Json(new { gamertag = tag, xuid = created.Xuid, token = key }, HttpStatusCode.Created);
        }
        if (call == "POST /account/v1/link/join")
        {
            string code = Text("code")!, hash = Text("tokenHash")!;
            if (!Known(Text("platform")) || !Regex.IsMatch(hash, @"\A[0-9a-f]{64}\z")) return Refuse(HttpStatusCode.BadRequest);
            if (!links.TryGetValue(code, out var link) || link.Expires <= Time || link.Approved == false)
                return ++wrong > 10 ? Refuse(HttpStatusCode.TooManyRequests) : Refuse(HttpStatusCode.NotFound);
            if (link.TokenHash != hash)
            {
                if (link.TokenHash != null || Players.Any(p => p.TokenHash == hash || p.Devices.Any(d => d.TokenHash == hash))) return Refuse(HttpStatusCode.Conflict);
                (link.TokenHash, link.Platform, link.Number) = (hash, Text("platform"), "0" + (41000 + ++codes));
            }
            return Json(new { number = link.Number, name = link.Account.Name, xuid = link.Account.Xuid });
        }

        string? secret = request.Headers.Authorization is { Scheme: "Bearer" } bearer ? bearer.Parameter : null;
        string by = secret == null ? "" : AccountSignIn.Hash(secret);
        if (Players.FirstOrDefault(p => p.TokenHash == by || p.Devices.Any(d => d.TokenHash == by)) is not { } player)
            return Refuse(HttpStatusCode.Unauthorized);
        var machines = player.Devices.Prepend(new("first", player.Platform!, player.TokenHash)).ToList();
        int mine = machines.FindIndex(m => m.TokenHash == by);
        switch (call)
        {
            case "POST /account/v1/link/start":
                if (Text("platform") is { } kind && !Known(kind)) return Refuse(HttpStatusCode.BadRequest);
                if (mine == 0) player.Platform = Text("platform") ?? player.Platform;
                foreach (var old in links.Where(l => l.Value.By == by).ToArray()) links.Remove(old.Key);
                string code = string.Concat(Enumerable.Range(0, 6).Select(i => Letters[(codes * 7 + i) % 32]));
                codes++;
                Code = code;
                links[code] = new(player, by, Time + Seconds);
                return Json(new { code, seconds = Seconds });
            case "GET /account/v1/devices":
                var asked = links.Values.FirstOrDefault(l => l.By == by && l.Number != null && l.Approved == null && l.Expires > Time);
                var list = machines.Select((m, i) => new { id = m.Id, platform = m.Platform, you = i == mine, canRemove = i > mine });
                return asked == null ? Json(new { xuid = player.Xuid, name = player.Name, machines = list }) :
                    Json(new { xuid = player.Xuid, name = player.Name, machines = list,
                        request = new { number = asked.Number, platform = asked.Platform } });
            case "POST /account/v1/link/answer":
                bool approve = json.GetProperty("approve").GetBoolean();
                var link = links.Values.FirstOrDefault(l => l.By == by && l.Number == Text("number") && l.Expires > Time);
                if (link == null || link.Approved != null && link.Approved != approve) return Refuse(HttpStatusCode.NotFound);
                if (link.Approved == null && approve && machines.Count >= Most) return Refuse(HttpStatusCode.Conflict);
                if (link.Approved == null && approve)
                    player.Devices.Add(new("d" + ++codes, link.Platform!, link.TokenHash!));
                link.Approved = approve;
                return Json(new { });
            case "POST /account/v1/devices/remove":
                int at = machines.FindIndex(m => m.Id == Text("id"));
                if (at >= 0 && at <= mine) return Refuse(HttpStatusCode.Forbidden);
                if (at > 0) player.Devices.RemoveAt(at - 1);
                return Json(new { });
            case "GET /sync/v1":
                return Json(new { items = player.Saves.ToDictionary(s => s.Key, s => new { version = s.Value.Version,
                    age = Math.Max(0, Time - s.Value.Changed), size = s.Value.Data.Length, deleted = s.Value.Data.Length == 0 }) });
        }

        string item = call[(call.LastIndexOf('/') + 1)..];
        bool saved = player.Saves.TryGetValue(item, out var copy);
        if (Slow.Contains(item)) return Refuse(HttpStatusCode.TooManyRequests);
        if (call.StartsWith("GET"))
        {
            if (!saved) return Refuse(HttpStatusCode.NotFound);
            var data = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(copy.Data) };
            data.Headers.Add("X-Version", copy.Version.ToString());
            return data;
        }
        long Header(string name) => long.Parse(request.Content!.Headers.TryGetValues(name, out var v) ? v.Single() :
            request.Headers.GetValues(name).Single());
        long from = Header("X-Base-Version"), ago = Header("X-Changed-Seconds");
        if (from != copy.Version) return Json(new { version = copy.Version }, HttpStatusCode.Conflict);
        if (body.Length > (item == "settings" ? 65536 : (5 << 20) - 65536)) return Refuse(HttpStatusCode.RequestEntityTooLarge);
        if (Full && item != "settings") return Refuse(HttpStatusCode.InsufficientStorage);
        player.Saves[item] = (version += 977, Time - ago, body);
        return Json(new { version });
    }
}
