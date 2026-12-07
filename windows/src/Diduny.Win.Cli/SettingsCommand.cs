using System.Text.Json.Nodes;
using Diduny.Win.Core.Agents;

namespace Diduny.Win.Cli;

// Port of: SettingsCommand (DidunyCLI/SettingsCommand.swift)
/// <summary>
/// <c>diduny settings list|get|set</c>. Reads and writes only the agent settings file; Diduny watches it and applies
/// valid changes. The value is checked here before it is written.
/// </summary>
public static class SettingsCommand
{
    public static string Run(IReadOnlyList<string> args, CliContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var path = AgentSettings.FilePath(context.Environment.HomeDirectory, context.Environment.Channel);
        var current = AgentSettings.ReadSettings(path);
        var sub = args.Count > 0 ? args[0] : "list";
        switch (sub)
        {
            case "list":
                if (context.Arguments.Json)
                {
                    return Render.Json(new JsonArray([.. AgentSettings.Keys.Select(key =>
                    {
                        var row = new JsonObject { ["key"] = key.Name, ["help"] = key.Help };
                        if (current?[key.Name] is { } value)
                        {
                            row["value"] = value.DeepClone();
                        }

                        return (JsonNode)row;
                    })]));
                }

                if (current is null)
                {
                    return $"No settings file at {path} yet. Open Diduny once; it writes the file.\n";
                }

                var lines = new List<string> { $"Settings agents may change ({path}):", string.Empty };
                foreach (var key in AgentSettings.Keys)
                {
                    lines.Add($"- {key.Name} = {AgentSettings.Display(current[key.Name])}");
                    lines.Add($"  {key.Help}");
                }

                return string.Join("\n", lines) + "\n";
            case "get":
                if (args.Count < 2)
                {
                    throw new CliException("Usage: diduny settings get <key>");
                }

                if (AgentSettings.Find(args[1]) is null)
                {
                    throw new CliException(AgentSettings.UnknownKey(args[1]));
                }

                return AgentSettings.Display(current?[args[1]]) + "\n";
            case "set":
                {
                    if (args.Count < 3)
                    {
                        throw new CliException("Usage: diduny settings set <key> <value>");
                    }

                    var name = args[1];
                    var raw = string.Join(" ", args.Skip(2));
                    var (value, error) = AgentSettings.Validate(name, AgentSettings.ParseArgument(raw, name));
                    if (error is not null)
                    {
                        throw new CliException(error);
                    }

                    if (current is null)
                    {
                        throw new CliException($"No settings file at {path} yet. Open Diduny once; it writes the file.");
                    }

                    current[name] = value;
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    var temp = path + ".tmp";
                    File.WriteAllBytes(temp, AgentSettings.FileData(current, []));
                    File.Move(temp, path, overwrite: true);
                    return $"{name} = {AgentSettings.Display(value)}. Diduny applies it within a second, or at its next launch.\n";
                }

            default:
                throw new CliException($"Unknown: settings {sub}. Use list, get or set.");
        }
    }
}
