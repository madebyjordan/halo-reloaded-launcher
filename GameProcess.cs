using System.Diagnostics;
using System.Globalization;

namespace HaloReloaded;

internal sealed record Command(string Program, string[] Arguments, string? ManagedData = null, string? OdstProfiles = null,
    Game? BuiltinPlayer = null, GamePaths? LinkedPaths = null, Game? LinkedTitle = null, MacEnvironment? Mac = null,
    string? SelectedPlayer = null)
{
    public ProcessStartInfo StartInfo()
    {
        var start = new ProcessStartInfo(Program)
        {
            UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(Program)!,
            CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string arg in Arguments) start.ArgumentList.Add(arg);
        start.Environment.Remove("RECOMPLAUNCHER");
        start.Environment.Remove("RECOMPLAUNCHER_DATA");
        start.Environment.Remove("HALO_RELOADED_PLAYER");
        if (LinkedPaths is { } linked && LinkedTitle is { } title)
        {
            string prefix = title == Game.Halo3 ? "HALO3_" : "ODST_";
            start.Environment[prefix + "DATA"] = linked.Data;
            start.Environment[prefix + "CONFIG"] = linked.Config;
            start.Environment[prefix + "DLC"] = linked.Dlc;
            if (title == Game.Odst) start.Environment["ODST_PROFILES"] = linked.Profiles;
        }
        if (ManagedData is not null)
        {
            start.Environment["RECOMPLAUNCHER"] = "1";
            start.Environment["RECOMPLAUNCHER_DATA"] = ManagedData;
            // Identify only a named first-party play request. The native games
            // own sign-in and independently validate the matching online name.
            if (SelectedPlayer != null) start.Environment["HALO_RELOADED_PLAYER"] = SelectedPlayer;
            foreach (var name in new[] { "HALO3_DISC", "HALO3_DLC", "HALO3_CONFIG", "HALO3_DATA", "ODST_DISC",
                         "ODST_DLC", "ODST_CONFIG", "ODST_DATA", "ODST_PROFILES", "APPDIR", "APPIMAGE" })
                start.Environment.Remove(name);
            // --data scopes ODST's profiles as well as its shaders unless this is explicit.
            if (OdstProfiles != null) start.Environment["ODST_PROFILES"] = OdstProfiles;
        }
        // The Halo 3 launcher hashes a literal --profile "Player 1" as a custom
        // gamertag. Its normal preference path clears that override before play,
        // retaining the built-in ...0001 player ID and that player's original saves.
        if (BuiltinPlayer is { } game)
            start.Environment[game == Game.Halo3 ? "HALO3_PROFILE_NAME" : "ODST_PROFILE_NAME"] = PlayerProfiles.Default;
        Mac?.Apply(start.Environment);
        return start;
    }

    public static Command Extract(Title t, string programDir, string image, string directory) =>
        new(t.Tool(programDir, "xiso"), ["extract", "--progress", image, directory]);

    private static Command ForPlayer(Title t, Installation game, List<string> args, string data, GameProfile profile)
    {
        bool builtin = profile.Name == PlayerProfiles.Default;
        if (!builtin) args.AddRange(["--profile", profile.Name]);
        return new(game.Entry, args.ToArray(), game.Managed ? data : null,
            game.Managed && t == Title.Odst ? profile.Paths.Profiles : null, builtin ? t.Id : null,
            game.LinkedPaths, game.LinkedPaths == null ? null : t.Id,
            SelectedPlayer: !builtin && args[0] == "--play" ? profile.Name : null);
    }

    public static Command Prepare(Title t, Installation game, string folder, string data, GameProfile profile, string? existingDlc = null)
    {
        var args = new List<string> { "--prepare", "--disc", folder, "--jobs", "1" };
        if (game.Managed) args.AddRange(["--data", data, "--config", Path.Combine(data, t.Ini)]);
        if (existingDlc != null) args.AddRange(["--dlc", existingDlc]);
        else if (t == Title.Halo3 && game.Mythic != null) args.Add("--odst-dlc=" + game.Mythic);
        return ForPlayer(t, game, args, data, profile);
    }

    public static Command Play(Title t, Installation game, GameProfile profile)
    {
        var paths = profile.Paths;
        var args = new List<string> { "--play" };
        if (game.Managed)
        {
            if (game.Disc == null) throw new InvalidDataException($"Set up {t.Name} before playing.");
            args.AddRange(["--disc", game.Disc, "--data", paths.Data, "--config", paths.Config]);
            if (t == Title.Halo3) args.AddRange(["--dlc", paths.Dlc]);
        }
        else if (game.LinkedPaths != null && t.ValidDisc(game.Disc))
            args.AddRange(["--disc", game.Disc!]);
        return ForPlayer(t, game, args, paths.Data, profile);
    }

    public static Command Maintenance(Title t, Installation game, GameProfile profile)
    {
        if (game.Managed) throw new InvalidOperationException("Use the library to repair a managed title.");
        return ForPlayer(t, game, ["--setup", "--no-update", "--jobs", "1"], profile.Paths.Data, profile);
    }
}

internal sealed record RunResult(int ExitCode, string Message)
{
    public string PlayFailure(Title title, string data)
    {
        if (title == Title.Halo3 && ExitCode == 6 && Message.Contains("halo3.log", StringComparison.OrdinalIgnoreCase))
            return Message.Trim();
        if (title == Title.Halo3 && ExitCode == 6)
            return $"Halo 3 exited unexpectedly. Check the end of {Path.Combine(data, "halo3.log")} for crash details.";
        return $"{title.Name} exited unexpectedly.";
    }

    public void RequirePrepared(Title title, string prepared, string data)
    {
        if (ExitCode == 0) return;
        string context = $"Could not prepare {title.Name}.";
        // The install transaction removes its temporary data on failure.
        string log = Path.Combine(prepared, "setup.log");
        if (File.Exists(log))
        {
            string saved = Path.Combine(data, "last-failed-setup.log");
            try
            {
                File.Move(log, saved, overwrite: true);
                context += $"\nSetup log saved to {saved}";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                context += "\nCould not save the setup log.";
            }
        }
        if (Message.Contains("shader", StringComparison.OrdinalIgnoreCase))
            context += "\nCheck available disk space and verify the game maps before retrying setup.";
        RequireSuccess(context);
    }

    public void RequireSuccess(string context)
    {
        if (ExitCode != 0 && context == Message.Trim()) throw new IOException(context);
        if (ExitCode != 0)
            throw new IOException(string.IsNullOrWhiteSpace(Message) ? $"{context} (exit {ExitCode})." : $"{context}\n{Message}");
    }
}

internal interface IGameProcess
{
    Task<RunResult> Run(Command command, Action<double, string>? progress, CancellationToken token);
}

internal sealed class GameProcess : IGameProcess
{
    // xiso uses whole percentages. Both --prepare implementations report fractions.
    internal static bool Parse(string line, out double fraction, out string detail)
    {
        fraction = 0;
        detail = "";
        var parts = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts[0] is not ("progress" or "PROGRESS") ||
            !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
            !double.IsFinite(value)) return false;
        fraction = Math.Clamp(parts[0] == "PROGRESS" ? value / 100 : value, 0, 1);
        if (parts.Length == 3) detail = parts[2];
        return true;
    }

    public async Task<RunResult> Run(Command command, Action<double, string>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(command.Program)) throw new FileNotFoundException($"Missing {Path.GetFileName(command.Program)}. Repair the game or add it again.");
        using var process = new Process { StartInfo = command.StartInfo() };
        if (!process.Start()) throw new IOException("The game tool could not start.");
        using var registration = token.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        });

        async Task<string> Drain(StreamReader reader)
        {
            string last = "";
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (progress != null && Parse(line, out var value, out var detail))
                    progress(value, detail);
                else if (!string.IsNullOrWhiteSpace(line)) last = line[..Math.Min(line.Length, 300)];
            }
            return last;
        }

        var stdout = Drain(process.StandardOutput);
        var stderr = Drain(process.StandardError);
        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        var error = await stderr.ConfigureAwait(false);
        var output = await stdout.ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return new(process.ExitCode, error.Length == 0 ? output : error);
    }
}
