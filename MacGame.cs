namespace HaloReloaded;

internal static class MacGame
{
    internal const string Name = "Halo 3.app";
    internal const string Identifier = "io.github.madebyjordan.halo3";
    internal const string Launcher = "Halo3Launcher";
    internal static readonly string RelativeEntry = Path.Combine(Name, "Contents", "MacOS", Launcher);
    internal static readonly string ShaderPack = "shaders/halo3_shaders_macos.pack";
    internal static string Data(string root) => Path.Combine(root, "Halo 3 macOS");
    internal static string Entry(string app) => Path.Combine(app, "Contents", "MacOS", Launcher);
    internal static string Tool(string program, string name) =>
        Path.Combine(program, Name, "Contents", "Resources", "Tools", name);

    internal static string? Disc(string data)
    {
        string file = Path.Combine(data, "disc-path");
        if (!File.Exists(file) || new FileInfo(file).Length > 16384) return null;
        string value = File.ReadAllText(file).TrimEnd('\r', '\n');
        return Path.IsPathFullyQualified(value) && Title.Halo3.ValidDisc(value) ? value : null;
    }

    internal static string Validate(string app, Target target, string? expected = null)
    {
        var info = MacBundles.Info(app);
        string version = MacBundles.Version(info, Identifier, Launcher);
        string? arch = info.GetValueOrDefault("Halo3Architecture");
        // A pre-existing Intel copy can still be linked on an Apple silicon Mac.
        // New downloads always have to match the native architecture.
        if (arch != target.MacArch() && !(expected == null && target == Target.MacArm64 && arch == "x86_64"))
            throw new InvalidDataException("This Halo 3 app is for another processor.");
        if (expected != null && (version != expected || info.GetValueOrDefault("Halo3SetupProtocol") != "1"))
            throw new InvalidDataException("This version of Halo 3 does not support unified setup.");
        string contents = Path.Combine(app, "Contents");
        foreach (string part in new[] { "MacOS/Halo3Launcher", "MacOS/halo3-game", "Frameworks/libMoltenVK.dylib",
            "Resources/Tools/xiso", "Resources/Tools/shaderpack", "Resources/Tools/xex2pe", "Resources/Tools/extract-odst-dlc" })
        {
            string file = Path.Combine(contents, part);
            if (!File.Exists(file) || new FileInfo(file).LinkTarget != null ||
                (OperatingSystem.IsMacOS() && !part.EndsWith(".dylib", StringComparison.Ordinal) &&
                 (File.GetUnixFileMode(file) & UnixFileMode.UserExecute) == 0))
                throw new InvalidDataException("The Halo 3 app is incomplete. Reinstall or repair it.");
        }
        if (OperatingSystem.IsMacOS()) MacBundles.VerifySignature(app, arch!, downloaded: expected != null);
        return version;
    }

    internal static Installation Link(LibraryStore store, string path)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string app = Path.GetFileName(full) == Launcher ? Path.GetFullPath(Path.Combine(full, "..", "..", "..")) : full;
        string version = Validate(app, store.Platform);
        var paths = store.Paths(Title.Halo3);
        return new(Entry(app), version, false, Disc(paths.Data), LinkedPaths: paths);
    }

    internal static void Install(Target target, Release release, string image, string program, CancellationToken token)
    {
        if (release.Asset != target.GameAsset(release.Title, release.Version))
            throw new InvalidDataException("The selected download is for another platform.");
        MacBundles.CopyImage(image, Path.Combine(program, Name), app => Validate(app, target, release.Version), token);
    }

    // HALO3_DATA is authoritative on Mac. A built-in Player 1 must have no
    // name override, otherwise the runtime hashes the literal name into a new ID.
    internal static Command Launch(Installation game, GameProfile player, string? staging = null,
        string? disc = null, bool setup = false) =>
        new(game.Entry, staging != null ? ["--prepare"] : setup ? ["--game-setup"] : [],
            Mac: new(player, game.Managed, staging, disc ?? (game.Managed ? game.Disc : null),
                staging == null ? null : game.Mythic));
}

internal sealed record MacEnvironment(GameProfile Player, bool Managed, string? Staging, string? Disc, string? Maps)
{
    internal void Apply(IDictionary<string, string?> env)
    {
        foreach (string key in new[] { "HALO3_DISC", "HALO3_CONFIG", "HALO3_SHADER_PACK", "HALO3_ODST_DISC",
            "HALO3_PROFILE_NAME", "HALO3_NO_PROFILE", "HALO3_MANAGED", "HALO3_NO_UPDATE", "HALO3_RELEASE_VERSION" })
            env.Remove(key);
        env["HALO3_DATA"] = Staging ?? Player.Paths.Data;
        env["HALO3_DLC"] = Player.Paths.Dlc;
        if (Disc != null) env["HALO3_DISC"] = Disc;
        if (Maps != null) env["HALO3_ODST_DISC"] = Maps;
        if (Player.Name != PlayerProfiles.Default) env["HALO3_PROFILE_NAME"] = Player.Name;
        if (Managed)
        {
            env["HALO3_MANAGED"] = "1";
            env["HALO3_NO_UPDATE"] = "1";
        }
        // Let the native bootstrap create its Mac display defaults on first play.
        if (Staging == null && File.Exists(Player.Paths.Config)) env["HALO3_CONFIG"] = Player.Paths.Config;
    }
}
