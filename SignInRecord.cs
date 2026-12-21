using System.Text.Json;

namespace HaloReloaded;

// Halo 3 writes signin.json in its data folder each time it tries to sign in (note_signin in its live.c). It names the
// local profile, the online account and the reason for a refusal. The account files themselves are never read here.
internal sealed record SignInRecord(string Profile, string Online, string Status, string Detail, DateTimeOffset When)
{
    public bool Ok => Status == "ok";
    public bool OtherName => Online.Length > 0 && !Online.Equals(Profile, StringComparison.OrdinalIgnoreCase);
    public string Label => Ok ? "Signed in as " + Online : "Couldn’t sign in";

    // Safe to post in public: no player names.
    public string Support => $"Halo 3 Online: {(Ok ? "signed in" : "refused, " + Status)}" +
        (OtherName ? ", online name differs from the profile" : "") + $" ({When.UtcDateTime:yyyy-MM-dd HH:mm} UTC)";

    public string Explanation => Status switch
    {
        "ok" when OtherName => $"Halo 3 signs in as {Online}. Your online stats and friends are under that name.",
        "ok" => $"Halo 3 signed in as {Online} the last time you played.",
        "taken" => $"{Profile} is taken on Halo 3 Online, and this device has no sign-in for it. " +
            "Switch to the gamertag you play on. To choose a new one, press Home in Halo 3 and sign in.",
        "unreachable" => "Halo 3 couldn’t reach Halo 3 Online. Check your connection and play again.",
        "busy" or "server" => "Halo 3 Online couldn’t sign you in. Try again in a few minutes.",
        "rejected" => $"Halo 3 Online didn’t accept the saved sign-in for {(Online.Length > 0 ? Online : Profile)}. " +
            "Copy the details and ask for help on Discord.",
        "update" => "Update Halo 3 to play online.",
        "storage" => "Halo 3 couldn’t save your sign-in. Check that its data folder isn’t read-only and the drive isn’t full.",
        "invalid" => $"{Profile} can’t be used on Halo 3 Online. Choose another gamertag.",
        _ => Detail
    };

    public static SignInRecord? Read(GameProfile player)
    {
        string file = Path.Combine(player.Paths.Data, "signin.json");
        try
        {
            if (!File.Exists(file)) return null;
            using var json = JsonDocument.Parse(ProfileFiles.Small(file, 4096));
            string Text(string key) => json.RootElement.TryGetProperty(key, out var value) &&
                value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
            var record = new SignInRecord(Text("profile"), Text("online"), Text("status"), Text("detail"),
                new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero));
            // A record left by another player says nothing about this one.
            return record.Profile.Equals(player.Name, StringComparison.OrdinalIgnoreCase) && record.Status.Length is > 0 and < 16 &&
                record.Status.All(char.IsAsciiLetterLower) && (!record.Ok || record.Online.Length > 0) ? record : null;
        }
        catch (Exception e) when (ProfileFiles.FileProblem(e) || e is InvalidOperationException) { return null; }
    }
}
