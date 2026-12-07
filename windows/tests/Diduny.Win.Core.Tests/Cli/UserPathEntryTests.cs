using Diduny.Win.Core.Agents;

namespace Diduny.Win.Core.Tests.Cli;

/// <summary>The user PATH code against a fake environment; the real HKCU\Environment is never touched.</summary>
public sealed class UserPathEntryTests
{
    private sealed class FakeEnvironment(string? path) : IUserEnvironment
    {
        public string? Path { get; private set; } = path;

        public int Writes { get; private set; }

        public string? ReadPath() => Path;

        public void WritePath(string value)
        {
            Path = value;
            Writes++;
        }
    }

    private const string Folder = @"C:\Users\Test\AppData\Local\Diduny\current\bin";

    [Fact]
    public void Add_appends_once_and_keeps_other_entries_as_typed()
    {
        var env = new FakeEnvironment(@"%USERPROFILE%\bin;C:\Tools;");
        Assert.True(UserPathEntry.Add(env, Folder));
        Assert.Equal(@"%USERPROFILE%\bin;C:\Tools;" + Folder, env.Path);
        Assert.False(UserPathEntry.Add(env, Folder));
        Assert.Equal(1, env.Writes);
    }

    [Fact]
    public void Add_to_an_unset_path_writes_the_folder_alone()
    {
        var env = new FakeEnvironment(null);
        Assert.True(UserPathEntry.Add(env, Folder));
        Assert.Equal(Folder, env.Path);
    }

    [Fact]
    public void Same_folder_ignores_case_quotes_and_a_trailing_slash()
    {
        Assert.True(UserPathEntry.Contains(@"C:\Tools;""" + Folder.ToUpperInvariant() + @"\""", Folder));
        Assert.Null(UserPathEntry.Added(Folder + @"\", Folder));
        Assert.False(UserPathEntry.Contains(Folder + "2", Folder));
    }

    [Fact]
    public void An_entry_with_variables_is_compared_expanded()
    {
        var path = @"%LOCALAPPDATA%\Diduny\current\bin";
        string Expand(string s) => s.Replace("%LOCALAPPDATA%", @"C:\Users\Test\AppData\Local", StringComparison.OrdinalIgnoreCase);
        Assert.True(UserPathEntry.Contains(path, Folder, Expand));
        Assert.Equal(string.Empty, UserPathEntry.Removed(path, Folder, Expand));
    }

    [Fact]
    public void Remove_takes_out_every_copy_and_keeps_the_rest_in_order()
    {
        var env = new FakeEnvironment($@"C:\A;{Folder};C:\B;{Folder}\");
        Assert.True(UserPathEntry.Remove(env, Folder));
        Assert.Equal(@"C:\A;C:\B", env.Path);
        Assert.False(UserPathEntry.Remove(env, Folder));
        Assert.Equal(1, env.Writes);
    }
}
