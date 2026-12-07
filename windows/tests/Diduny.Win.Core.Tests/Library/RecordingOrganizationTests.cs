using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Tests.Library;

// Port of: the RecordingsLibraryStorage.updateOrganization / cleanNames behaviour (Diduny/Core/Storage/RecordingsLibraryStorage.swift)
// and the spec 12 section 8.2 acceptance cases.
public sealed class RecordingOrganizationTests : LibraryTestBase
{
    private RecordingsLibraryStorage FailingStorage(Func<bool> fail) => MakeStorage(Options(metadataWriter: (rows, path) =>
    {
        if (fail())
        {
            return false;
        }

        File.WriteAllBytes(path, LibraryJson.Serialize(rows));
        return true;
    }));

    [Fact]
    public void Tags_are_trimmed_blank_dropped_and_deduplicated_ignoring_case()
    {
        var storage = MakeStorage();
        var id = SaveVoice(storage);
        Assert.True(storage.UpdateOrganization(id, r => r with { Tags = "a, B, a, ,b".Split(',') }));
        Assert.Equal(["a", "B"], storage.Recordings.Single().Tags);
    }

    [Fact]
    public void Empty_values_store_null()
    {
        var storage = MakeStorage();
        var id = SaveVoice(storage);
        Assert.True(storage.UpdateOrganization(id, r => r with
        {
            Project = "  ",
            Tags = [" ", ""],
            People = [],
            SpeakerNames = new Dictionary<string, string> { ["Speaker 1"] = "  " },
        }));
        var row = storage.Recordings.Single();
        Assert.Null(row.Project);
        Assert.Null(row.Tags);
        Assert.Null(row.People);
        Assert.Null(row.SpeakerNames);
    }

    [Fact]
    public void Project_people_and_speaker_names_are_trimmed_and_persist()
    {
        var storage = MakeStorage();
        var id = SaveVoice(storage);
        Assert.True(storage.UpdateOrganization(id, r => r with
        {
            Project = " Apollo ",
            People = [" Olena ", "olena", "Taras"],
            SpeakerNames = new Dictionary<string, string> { ["Speaker 1"] = " Olena " },
        }));

        var reloaded = MakeStorage().Recordings.Single();
        Assert.Equal("Apollo", reloaded.Project);
        Assert.Equal(["Olena", "Taras"], reloaded.People);
        Assert.Equal("Olena", reloaded.SpeakerNames!["Speaker 1"]);
    }

    [Fact]
    public void A_failed_write_rolls_back_and_an_unchanged_value_does_not_write()
    {
        var fail = false;
        var storage = FailingStorage(() => fail);
        var id = SaveVoice(storage);
        Assert.True(storage.UpdateOrganization(id, r => r with { Project = "Apollo" }));

        fail = true;
        Assert.True(storage.UpdateOrganization(id, r => r with { Project = " Apollo " })); // same after cleanup: no write
        Assert.False(storage.UpdateOrganization(id, r => r with { Project = "Other" }));
        Assert.Equal("Apollo", storage.Recordings.Single().Project);
        Assert.False(storage.UpdateOrganization(Guid.NewGuid(), r => r));
    }

    [Fact]
    public void Clearing_the_title_brings_the_derived_name_back()
    {
        var storage = MakeStorage();
        var id = SaveVoice(storage);
        Assert.True(storage.UpdateDetails(id, "Renamed", string.Empty));
        Assert.Equal("Renamed", storage.Recordings.Single().CustomTitle);
        Assert.True(storage.UpdateDetails(id, "   ", string.Empty));
        Assert.Null(storage.Recordings.Single().Title);
        Assert.Equal("Voice", Core.Library.Search.RecordingsSearch.DisplayTitle(storage.Recordings.Single(), "Voice"));
    }

    [Fact]
    public void Clean_names_keeps_the_first_spelling()
    {
        Assert.Null(RecordingsLibraryStorage.CleanNames(null));
        Assert.Equal(["Kyiv", "lviv"], RecordingsLibraryStorage.CleanNames(["Kyiv", "KYIV ", " lviv", "Lviv"]));
    }
}
