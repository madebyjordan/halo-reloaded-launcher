using System.Runtime.InteropServices;

namespace HaloReloaded;

internal enum Target { Windows, Linux, MacArm64, MacIntel }

internal static class Platforms
{
    public static Target Current => Detect(OperatingSystem.IsWindows(), OperatingSystem.IsLinux(),
        OperatingSystem.IsMacOS(), RuntimeInformation.OSArchitecture);

    internal static Target Detect(bool windows, bool linux, bool mac, Architecture arch) =>
        (windows, linux, mac, arch) switch
        {
            (true, _, _, _) => Target.Windows,
            (_, true, _, _) => Target.Linux,
            (_, _, true, Architecture.Arm64) => Target.MacArm64,
            (_, _, true, Architecture.X64) => Target.MacIntel,
            _ => throw new PlatformNotSupportedException("Unsupported system or processor.")
        };

    public static bool IsMac(this Target target) => target is Target.MacArm64 or Target.MacIntel;
    public static string MacArch(this Target target) => target switch
    {
        Target.MacArm64 => "arm64",
        Target.MacIntel => "x86_64",
        _ => throw new PlatformNotSupportedException()
    };
    public static bool Supports(this Target target, Title title) => !target.IsMac() || title == Title.Halo3;
    public static void Require(this Target target, Title title)
    {
        if (!target.Supports(title))
            throw new PlatformNotSupportedException("ODST Campaign and Firefight are not available on Mac yet.");
    }
    public static string GameAsset(this Target target, Title title, string version)
    {
        target.Require(title);
        return target.IsMac() ? $"Halo3-macos-{target.MacArch()}.dmg" : title.Asset(version, target == Target.Windows);
    }
    public static string LauncherAsset(this Target target) => target switch
    {
        Target.Windows => "HaloReloaded-Setup.exe",
        Target.Linux => "HaloReloaded-Linux-x86_64.run",
        Target.MacArm64 or Target.MacIntel => "HaloReloaded.dmg",
        _ => throw new PlatformNotSupportedException()
    };
    public static string Entry(this Target target, Title title)
    {
        target.Require(title);
        return target.IsMac() ? MacGame.RelativeEntry : title.EntryName(target == Target.Windows);
    }
}
