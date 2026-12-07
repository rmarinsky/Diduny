using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Tests.Engines;

/// <summary>A settings file and a models folder in a fresh temp directory per test.</summary>
public abstract class EngineTestBase : IDisposable
{
    protected EngineTestBase()
    {
        Directory.CreateDirectory(Root);
        Settings = SettingsStore.Load(Path.Combine(Root, "settings.json"));
    }

    protected string Root { get; } = Path.Combine(Path.GetTempPath(), "DidunyEngines." + Guid.NewGuid().ToString("N"));

    protected SettingsStore Settings { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // A model file still open by a cancelled download; the temp folder is cleaned later.
        }

        GC.SuppressFinalize(this);
    }
}
