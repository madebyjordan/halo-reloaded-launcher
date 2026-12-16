namespace HaloReloaded;

// The games report setup by step, not by time. Building shaders starts with a step that counts for almost half and
// takes a second, and ends with minutes of work that count for a fifth. Spread the bar by how long each step takes,
// so it does not race to 90% and then appear stuck. Measured with Halo 3 v0.20.4 and v1.0.0-beta.7.
internal sealed class SetupPace
{
    // Reading maps, translating, optimizing and compressing: the tool's own progress, and the share of the time.
    private static readonly (double Reported, double Time)[] Shaders = [(0, 0), (.15, .17), (.60, .19), (.80, .75), (.98, 1), (1, 1)];
    // Adding the Disc 2 maps is reported as the first 40%.
    private static readonly (double, double)[] Setup = [(0, 0), (.40, .12), (1, 1)];
    private double? shaders;
    private double furthest;

    public double At(double fraction, string detail)
    {
        double time;
        if (detail.Contains("shader", StringComparison.OrdinalIgnoreCase))
        {
            // Shaders use the rest of the bar from wherever they start, up to 99%.
            double start = shaders ??= Math.Min(fraction, .98), before = Along(Setup, start);
            time = before + (1 - before) * Along(Shaders, (fraction - start) / (.99 - start));
        }
        else time = Along(Setup, fraction);
        return furthest = Math.Clamp(time, furthest, 1);
    }

    private static double Along((double From, double To)[] line, double value)
    {
        value = Math.Clamp(value, 0, 1);
        int i = Array.FindIndex(line, 1, point => value <= point.From);
        var (a, b) = (line[i - 1], line[i]);
        return a.To + (b.To - a.To) * (value - a.From) / (b.From - a.From);
    }
}
