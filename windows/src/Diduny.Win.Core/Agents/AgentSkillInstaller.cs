using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Agents;

// Port of: AgentSkillInstaller (Diduny/Core/Agents/AgentIntegration.swift)
/// <summary>
/// Writes a short <c>diduny</c> skill into every agent home that is already on this PC (spec 15 section 5). The skill
/// only says when to use Diduny and to run <c>diduny guide</c>, so the instructions always match the installed tool.
/// Folders without the agent are left alone, and a skill with the same name that Diduny did not write is never replaced.
/// </summary>
public static class AgentSkillInstaller
{
    /// <summary>settings.json key; default on (Mac <c>agents.installSkill</c>).</summary>
    public const string EnabledKey = "agents.installSkill";

    public const string Marker = "managed-by: Diduny";

    /// <summary>Homes that read <c>skills\&lt;name&gt;\SKILL.md</c>. A home that is not on this PC is skipped.</summary>
    public static IReadOnlyList<(string Agent, string Directory)> Candidates { get; } =
    [
        ("Claude Code", ".claude"),
        ("Codex", ".codex"),
        ("Cursor", ".cursor"),
        ("Agents", ".agents"),
        ("Gemini", ".gemini"),
        ("Grok", ".grok"),
        ("Continue", ".continue"),
    ];

    public sealed record Target(string Agent, string Home)
    {
        public string SkillFile(string commandName) => Path.Combine(Home, "skills", commandName, "SKILL.md");
    }

    /// <summary>Only agents whose folder exists. Codex follows <c>CODEX_HOME</c> when it is set.</summary>
    public static IReadOnlyList<Target> Targets(string homeDirectory, string? codexHome, Func<string, bool>? exists = null)
    {
        exists ??= System.IO.Directory.Exists;
        return [.. Candidates
            .Select(c => new Target(c.Agent, c.Agent == "Codex" && !string.IsNullOrEmpty(codexHome) ? codexHome : Path.Combine(homeDirectory, c.Directory)))
            .Where(t => exists(t.Home))];
    }

    /// <param name="commandName"><c>diduny</c> for release, <c>diduny-dev</c> for DEV (the skill folder name).</param>
    /// <param name="invocation">What the agent runs: <c>diduny</c> when it is in PATH, else the full quoted path.</param>
    public static string SkillText(string commandName, string invocation)
    {
        var build = commandName == "diduny" ? string.Empty : $" ({commandName} build)";
        return $"""
            ---
            name: {commandName}
            description: Read the user's Diduny{build} meetings, voice notes and translations on this PC, and review mistyped words for the vocabulary or a replacement. Use when the user asks about a meeting, what was decided or said, action items, a summary or a search, or about mistypes, words they keep, and replacements. Also, when the user asks, for adding to notes, tagging, linking people, transcribing again, and changing Diduny settings. Run the guide before using the tool.
            metadata:
              {Marker}
            ---

            # Diduny

            Before using Diduny, run this once and follow what it prints:

            ```
            {invocation} guide
            ```

            Reading meetings and the typing log is always fine. A change only when the user asks for it
            in the conversation.

            This file is written by Diduny and updated when Diduny updates. Turn it off in
            Diduny > Settings > General > Agents.

            """.Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    /// <summary>Run at launch and when the setting changes. Returns how many files were written or removed.</summary>
    public static int Sync(bool enabled, IReadOnlyList<Target> targets, string commandName, string text)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var changed = 0;
        foreach (var target in targets)
        {
            var file = target.SkillFile(commandName);
            string? existing = null;
            try
            {
                existing = File.Exists(file) ? File.ReadAllText(file) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (existing is not null && !existing.Contains(Marker, StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                if (enabled)
                {
                    if (existing == text)
                    {
                        continue;
                    }

                    System.IO.Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    var temp = file + ".tmp";
                    File.WriteAllText(temp, text);
                    File.Move(temp, file, overwrite: true);
                    changed++;
                    Log.App.Info($"wrote the Diduny skill for {Log.Public(target.Agent)}");
                }
                else if (existing is not null)
                {
                    File.Delete(file);
                    // The folder goes too, but only when nothing else is in it.
                    var folder = Path.GetDirectoryName(file)!;
                    if (!System.IO.Directory.EnumerateFileSystemEntries(folder).Any())
                    {
                        System.IO.Directory.Delete(folder);
                    }

                    changed++;
                    Log.App.Info($"removed the Diduny skill for {Log.Public(target.Agent)}");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.App.Error($"could not change the Diduny skill for {Log.Public(target.Agent)} {Log.Error(ex)}");
            }
        }

        return changed;
    }
}
