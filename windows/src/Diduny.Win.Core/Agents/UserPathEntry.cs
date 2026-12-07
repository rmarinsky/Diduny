namespace Diduny.Win.Core.Agents;

/// <summary>The user's PATH (<c>HKCU\Environment\Path</c>). The app reads and writes the registry; tests pass a fake.</summary>
public interface IUserEnvironment
{
    /// <summary>The raw value, not expanded (<c>%USERPROFILE%\bin</c> stays as typed); null when unset.</summary>
    string? ReadPath();

    /// <summary>Writes the value (as <c>REG_EXPAND_SZ</c>) and tells running programs that the environment changed.</summary>
    void WritePath(string value);
}

/// <summary>
/// P10 CLI (spec 15 section 5): adds the folder of <c>diduny.exe</c> to the user PATH on install and removes it on
/// uninstall. Other entries keep their text, order and <c>%VARS%</c>. A Windows rule; the Mac links the tool into
/// <c>~/.local/bin</c> (AgentCommandLineTool).
/// </summary>
public static class UserPathEntry
{
    /// <summary>settings.json key: false when the user removed the tool in General → Agents. Unset means on.</summary>
    public const string OnPathKey = "agents.cliOnPath";

    public static bool Contains(string? path, string folder, Func<string, string>? expand = null) =>
        Split(path).Any(entry => Same(entry, folder, expand));

    /// <summary>The value with <paramref name="folder"/> appended, or null when it is already there.</summary>
    public static string? Added(string? path, string folder, Func<string, string>? expand = null)
    {
        if (Contains(path, folder, expand))
        {
            return null;
        }

        var current = (path ?? string.Empty).TrimEnd(';');
        return current.Length == 0 ? folder : current + ";" + folder;
    }

    /// <summary>The value without <paramref name="folder"/>, or null when it was not there.</summary>
    public static string? Removed(string? path, string folder, Func<string, string>? expand = null)
    {
        var entries = (path ?? string.Empty).Split(';');
        if (!entries.Any(e => Same(e, folder, expand)))
        {
            return null;
        }

        return string.Join(';', entries.Where(e => !Same(e, folder, expand)));
    }

    /// <summary>True when the PATH changed.</summary>
    public static bool Add(IUserEnvironment environment, string folder)
    {
        ArgumentNullException.ThrowIfNull(environment);
        if (Added(environment.ReadPath(), folder, Environment.ExpandEnvironmentVariables) is not { } next)
        {
            return false;
        }

        environment.WritePath(next);
        return true;
    }

    /// <summary>True when the PATH changed.</summary>
    public static bool Remove(IUserEnvironment environment, string folder)
    {
        ArgumentNullException.ThrowIfNull(environment);
        if (Removed(environment.ReadPath(), folder, Environment.ExpandEnvironmentVariables) is not { } next)
        {
            return false;
        }

        environment.WritePath(next);
        return true;
    }

    private static string[] Split(string? path) =>
        (path ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries);

    private static bool Same(string entry, string folder, Func<string, string>? expand)
    {
        static string Normal(string value) => value.Trim().Trim('"').TrimEnd('\\', '/');
        var a = Normal(expand?.Invoke(entry) ?? entry);
        var b = Normal(folder);
        return a.Length > 0 && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}
