using System.Runtime.InteropServices;
using Diduny.Win.Core.Agents;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Settings;
using Microsoft.Win32;

namespace Diduny.Win.Services;

/// <summary>
/// P10 CLI (spec 15 section 5): the <c>diduny</c> tool next to the app (<c>bin\diduny.exe</c>) and its folder in the
/// user PATH. Port of: AgentCommandLineTool (Diduny/Core/Agents/AgentIntegration.swift); the Mac links the tool into
/// <c>~/.local/bin</c> instead.
/// </summary>
public static class CommandLineTool
{
    /// <summary><c>diduny</c> for the release build, <c>diduny-dev</c> for DEV: the skill folder name (Mac commandName).</summary>
    public static string CommandName => AppInfo.Channel == AppChannel.Dev ? "diduny-dev" : "diduny";

    /// <summary><c>&lt;install&gt;\current\bin</c>.</summary>
    public static string Folder => Path.Combine(AppContext.BaseDirectory, "bin");

    public static string ExecutablePath => Path.Combine(Folder, "diduny.exe");

    /// <summary>False in a dev run from the build folder: the publish step puts the tool in place.</summary>
    public static bool IsShipped => File.Exists(ExecutablePath);

    public static bool IsOnPath(IUserEnvironment environment) =>
        UserPathEntry.Contains(environment.ReadPath(), Folder, Environment.ExpandEnvironmentVariables);

    /// <summary>What agents run: <c>diduny</c> when the folder is in PATH (release only), else the full quoted path.</summary>
    public static string Invocation(IUserEnvironment environment) =>
        AppInfo.Channel != AppChannel.Dev && IsShipped && IsOnPath(environment) ? "diduny" : $"\"{ExecutablePath}\"";

    /// <summary>Velopack hooks (Program.cs): after install, and after an update unless the user removed it.</summary>
    public static void OnInstalledOrUpdated(bool isUpdate)
    {
        try
        {
            // Read only: SettingsStore.Load would write the first-run values from inside the installer.
            var file = AppPaths.ForChannel(AppInfo.Channel).SettingsFile;
            var root = File.Exists(file) ? System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file)) as System.Text.Json.Nodes.JsonObject : null;
            if (isUpdate && AgentJson.Bool(root?[UserPathEntry.OnPathKey]) == false)
            {
                return;
            }

            if (IsShipped)
            {
                UserPathEntry.Add(new RegistryUserEnvironment(), Folder);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.Text.Json.JsonException)
        {
            Log.Update.Error($"command line tool not added to PATH {Log.Error(ex)}");
        }
    }

    /// <summary>Velopack hook (Program.cs): before uninstall.</summary>
    public static void OnUninstalling()
    {
        try
        {
            UserPathEntry.Remove(new RegistryUserEnvironment(), Folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Update.Error($"command line tool not removed from PATH {Log.Error(ex)}");
        }
    }
}

/// <summary>
/// <c>HKCU\Environment\Path</c>: read without expanding, written as <c>REG_EXPAND_SZ</c>, then
/// <c>WM_SETTINGCHANGE "Environment"</c> so new terminals see it. (<c>Environment.SetEnvironmentVariable</c> would
/// write <c>REG_SZ</c> and expand the user's <c>%VARS%</c>.)
/// </summary>
public sealed partial class RegistryUserEnvironment : IUserEnvironment
{
    private const uint HwndBroadcast = 0xFFFF;
    private const uint WmSettingChange = 0x001A;
    private const uint SmtoAbortIfHung = 0x0002;

    public string? ReadPath()
    {
        using var key = Registry.CurrentUser.OpenSubKey("Environment");
        return key?.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    public void WritePath(string value)
    {
        using (var key = Registry.CurrentUser.CreateSubKey("Environment"))
        {
            key.SetValue("Path", value, RegistryValueKind.ExpandString);
        }

        _ = SendMessageTimeout(HwndBroadcast, WmSettingChange, 0, "Environment", SmtoAbortIfHung, 1000, out _);
    }

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint SendMessageTimeout(nuint hWnd, uint msg, nuint wParam, string lParam, uint flags, uint timeout, out nuint result);
}
