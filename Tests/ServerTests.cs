using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;

namespace HaloReloaded.Tests;

internal static partial class Tests
{
    // Sends the launcher's calls to a server on this computer instead.
    private sealed class LocalServer(int port) : DelegatingHandler(new SocketsHttpHandler())
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            request.RequestUri = new Uri($"http://127.0.0.1:{port}{request.RequestUri!.PathAndQuery}");
            return base.SendAsync(request, token);
        }
    }

    private static int[] FreePorts(int count)
    {
        var found = Enumerable.Range(0, count).Select(_ => new TcpListener(IPAddress.Loopback, 0)).ToArray();
        foreach (var listener in found) listener.Start();
        var ports = found.Select(l => ((IPEndPoint)l.LocalEndpoint).Port).ToArray();
        foreach (var listener in found) listener.Stop();
        return ports;
    }

    // Halo 3 Online's own server.js, with a temporary folder and a made-up account. Needs Node.js.
    private static async Task CheckServer(string script)
    {
        using var temp = new Temporary();
        var ports = FreePorts(3);
        var start = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(script);
        foreach (var (name, value) in new[] { ("API_PORT", $"{ports[0]}"), ("RELAY_PORT", $"{ports[1]}"), ("STORAGE_PORT", $"{ports[2]}"),
            ("API_HOST", "127.0.0.1"), ("DATA_DIR", temp.Folder("server")), ("STORAGE_DIR", temp.Folder("storage")),
            ("STORAGE_DIR_12070", temp.Folder("storage 2")) }) start.Environment[name] = value;
        using var node = Process.Start(start)!;
        node.OutputDataReceived += (_, _) => { };
        node.ErrorDataReceived += (_, e) => { if (e.Data != null) Console.Error.WriteLine(e.Data); };
        node.BeginOutputReadLine();
        node.BeginErrorReadLine();
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            var handler = new LocalServer(ports[0]);
            using var game = new HttpClient(handler, false) { BaseAddress = new Uri("http://127.0.0.1") };
            game.DefaultRequestHeaders.Add("X-Halo3-Protocol-Version", "1");
            // Wait for the listener without risking a second registration.
            while (true)
            {
                if (node.HasExited) throw new InvalidOperationException("The server stopped.");
                try { using var ready = await game.GetAsync("/status", limit.Token); break; }
                catch (HttpRequestException) { await Task.Delay(100, limit.Token); }
            }

            var a = new Computer(temp, handler, "A").Open();
            var b = new Computer(temp, handler, "B", Target.MacArm64).Open();
            await a.App.UseOnlineProfile(Pilot, limit.Token);
            string xuid = a.App.SignIn!.Xuid, secret = a.App.SignIn.Token;
            // Resume as the game, using only the sign-in in the folder shared by both games.
            var shared = Path.Combine(a.App.Store.SharedAccounts, AccountSignIn.FileName(Pilot));
            using var saved = JsonDocument.Parse(File.ReadAllBytes(shared));
            game.DefaultRequestHeaders.Authorization = new("Bearer", saved.RootElement.GetProperty("token").GetString());
            using var resumed = await game.PostAsJsonAsync("/xlive/v1/accounts", new { gamertag = Pilot }, limit.Token);
            Check(resumed.StatusCode == HttpStatusCode.OK &&
                (await resumed.Content.ReadFromJsonAsync<JsonElement>(limit.Token)).GetProperty("xuid").GetString() == xuid,
                "a native game can use the launcher's profile");
            try
            {
                await b.App.UseOnlineProfile(Pilot, limit.Token);
                throw new InvalidOperationException("The same gamertag was registered twice.");
            }
            catch (AccountException e) when (e.Status == HttpStatusCode.Conflict)
            {
                Check(b.App.SignIn == null && !b.App.Profiles.Names.Contains(Pilot), "a second device is directed to recovery");
            }
            a.Played(1, 1000, (40, 1));
            FourAchievements(a);
            b.App.SelectProfile(Pilot);
            b.Played(5, 0, (42, 4));
            LinkDevices(a, b);
            Check(b.Look == 1 && b.Earned(40) == 1 && b.Earned(42) == 4 && b.App.SignIn!.Xuid == xuid, "the first link");
            Check(b.App.State.Score(Pilot).Total == 70, "the existing server carries account gamerscore at first link");
            Check(a.Sync() && a.Look == 1 && a.Earned(42) == 4, "the added mission reaches the first machine");
            var machines = (await a.App.Devices(limit.Token))!.Machines;
            Check(machines.Select(m => m.Platform).SequenceEqual(["windows", "mac"]) && machines[0].You && machines[1].CanRemove &&
                !(await b.App.Devices(limit.Token))!.Machines.Any(m => m.CanRemove), "both are listed");

            a.Played(2, 0, (40, 1), (41, 1));
            a.Sync();
            Check(b.Sync() && b.Look == 2 && b.Earned(41) == 1, "play on A, then open B");
            a.Played(3, 600, (43, 1));
            b.Played(4, 100, (44, 1));
            a.Sync();
            b.Sync();
            a.Sync();
            Check(a.Look == 4 && b.Look == 4 && new[] { a, b }.All(m => m.Earned(41) == 1 && m.Earned(43) == 1 && m.Earned(44) == 1),
                "played on both: the later look, and every mission");
            Check(!a.Sync() && !b.Sync(), "and then nothing is left to do");

            var code = await b.App.GetCode(b.App.SignIn!, limit.Token);
            await Throws<InvalidDataException>(() => a.App.Join(code.Code, _ => { }, limit.Token), "a machine that has the account");
            Check(a.App.SignIn!.Token == secret, "keeps its sign-in");

            await a.App.Remove(machines[1], limit.Token);
            b.Played(6, 0, (45, 1));
            Check(!b.Sync() && b.Look == 6 && !a.Sync() && a.Look == 4 && (await a.App.Devices(limit.Token))!.Machines.Length == 1,
                "a removed machine keeps its files and sends nothing");
            LinkDevices(a, b);
            Check(b.Look == 4 && b.Earned(45) == 1 && (await a.App.Devices(limit.Token))!.Machines.Length == 2, "and can be linked again");
        }
        finally
        {
            if (!node.HasExited) node.Kill(true);
            node.WaitForExit();
        }
    }
}
