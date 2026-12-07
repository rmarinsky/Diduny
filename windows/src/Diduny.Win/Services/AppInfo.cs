using System.Reflection;
using System.Runtime.InteropServices;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Services;

public static class AppInfo
{
#if DEV_BUILD
    public const AppChannel Channel = AppChannel.Dev;
#else
    public const AppChannel Channel = AppChannel.Release;
#endif

    /// <summary>The tray icon GUID per channel, so Windows keeps the user's pin choice.</summary>
    public static Guid TrayIconId => Channel == AppChannel.Dev
        ? new Guid("5c1d0b5e-6f0e-4c39-9d0e-0d1d0b5e0001")
        : new Guid("5c1d0b5e-6f0e-4c39-9d0e-0d1d0b5e0000");

    /// <summary>The version from the win-v* tag (CI sets Version); 0.0.0 locally.</summary>
    public static string Version =>
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0";

    public static ClientIdentity Identity => new(
        Version,
        Environment.GetEnvironmentVariable("DIDUNY_BUILD") ?? "0",
        Channel,
        ClientIdentity.OsVersionText(Environment.OSVersion.Version),
        ClientIdentity.ArchName(RuntimeInformation.ProcessArchitecture));
}
