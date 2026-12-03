using Microsoft.Win32;

namespace Diduny.Win.Native.Shell;

/// <summary>What Windows privacy settings allow for desktop apps and the microphone.</summary>
public enum MicrophoneAccess
{
    Unknown,
    Allowed,
    Denied,
}

/// <summary>
/// Spec 05 section 4.2 (microphone check): <c>HKCU\...\CapabilityAccessManager\ConsentStore\microphone\Value</c>
/// (the global switch) and its <c>NonPackaged\Value</c> (desktop apps). Both must be "Allow". The settings page is
/// <c>ms-settings:privacy-microphone</c>. Opening the capture device is the second check; the caller does that.
/// </summary>
public static class MicrophonePrivacy
{
    public const string SettingsUri = "ms-settings:privacy-microphone";

    private const string ConsentKey = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";

    public static MicrophoneAccess Read()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(ConsentKey);
            using var desktop = key?.OpenSubKey("NonPackaged");
            return Evaluate(key?.GetValue("Value") as string, desktop?.GetValue("Value") as string);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return MicrophoneAccess.Unknown;
        }
    }

    /// <summary>Both values "Allow" = allowed; either "Deny" = denied; missing values = unknown (Windows default allows).</summary>
    public static MicrophoneAccess Evaluate(string? global, string? desktopApps)
    {
        if (IsDeny(global) || IsDeny(desktopApps))
        {
            return MicrophoneAccess.Denied;
        }

        return IsAllow(global) && IsAllow(desktopApps) ? MicrophoneAccess.Allowed : MicrophoneAccess.Unknown;
    }

    private static bool IsAllow(string? value) => string.Equals(value, "Allow", StringComparison.OrdinalIgnoreCase);

    private static bool IsDeny(string? value) => string.Equals(value, "Deny", StringComparison.OrdinalIgnoreCase);
}
