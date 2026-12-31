using System.Reflection;

namespace Cindra.Core
{
    public static class AppInfo
    {
        public const string SupportUrl = "https://github.com/SyntheticOnyx/Cindra/blob/main/docs/TROUBLESHOOTING.md";
        public const string ReleasesUrl = "https://github.com/SyntheticOnyx/Cindra/releases";
        public const string LatestReleaseUrl = "https://api.github.com/repos/SyntheticOnyx/Cindra/releases/latest";
        public const byte ProtocolVersion = 6;
        public const char VersionMark = (char)31;

        public static string Version { get; } =
            typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion.Split('+')[0] ?? "?";
    }
}
