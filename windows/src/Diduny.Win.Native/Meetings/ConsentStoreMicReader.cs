using Diduny.Win.Core.Meetings.Detection;
using Microsoft.Win32;

namespace Diduny.Win.Native.Meetings;

/// <summary>
/// The fallback when audio session enumeration fails (spec 11 section 7.2): the microphone privacy ConsentStore says
/// which executables use the microphone now (<c>LastUsedTimeStart</c> set, <c>LastUsedTimeStop == 0</c>). Desktop apps
/// sit under <c>NonPackaged</c> with "#" for "\" in the path; packaged apps (the new Teams) under their package family
/// name. Gives input only; output counts as false, as on the Mac. Paths stay in memory: only the file name leaves.
/// </summary>
internal static class ConsentStoreMicReader
{
    private const string MicrophoneKey = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";

    /// <summary>Package family name prefixes of packaged call apps → their image name. OPEN-QUESTION Q35.</summary>
    private static readonly (string Prefix, string Image)[] Packaged =
    [
        ("MSTeams_", "ms-teams.exe"),
    ];

    public static IReadOnlyList<CallAudioProcess> Read()
    {
        var images = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var microphone = Registry.CurrentUser.OpenSubKey(MicrophoneKey);
            if (microphone is null)
            {
                return [];
            }

            using (var desktop = microphone.OpenSubKey("NonPackaged"))
            {
                foreach (var name in desktop?.GetSubKeyNames() ?? [])
                {
                    using var app = desktop!.OpenSubKey(name);
                    if (InUse(app) && ImageOf(name) is { } image && CallApps.IsSupported(image))
                    {
                        images.Add(image);
                    }
                }
            }

            foreach (var name in microphone.GetSubKeyNames())
            {
                if (name == "NonPackaged" || Packaged.FirstOrDefault(p => name.StartsWith(p.Prefix, StringComparison.OrdinalIgnoreCase)).Image is not { } image)
                {
                    continue;
                }

                using var app = microphone.OpenSubKey(name);
                if (InUse(app))
                {
                    images.Add(image);
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return [];
        }

        return images.Select(image => new CallAudioProcess(image, InputActive: true, OutputActive: false)).ToList();
    }

    /// <summary>"C:#Program Files#Zoom#bin#Zoom.exe" → "Zoom.exe".</summary>
    internal static string? ImageOf(string keyName)
    {
        var index = keyName.LastIndexOf('#');
        var file = index >= 0 ? keyName[(index + 1)..] : keyName;
        return file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? file : null;
    }

    private static bool InUse(RegistryKey? app) =>
        app?.GetValue("LastUsedTimeStart") is long start && start != 0
        && app.GetValue("LastUsedTimeStop") is long stop && stop == 0;
}
