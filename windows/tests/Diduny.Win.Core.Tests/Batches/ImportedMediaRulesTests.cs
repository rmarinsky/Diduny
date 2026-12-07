using Diduny.Win.Core.Batches;

namespace Diduny.Win.Core.Tests.Batches;

// Port of: ImportedMediaAudioPreparerTests (DidunyTests/ImportedMediaAudioPreparerTests.swift), the validate tests.
// The decode tests (prepare_writesCompactAudioOnlyM4A, the video fixture and the inflated container) are in
// Diduny.Win.Native.Tests/Media/ImportedMediaDecoderTests.cs.
public sealed class ImportedMediaRulesTests
{
    [Fact]
    public void Validate_accepts_maximum_supported_duration() =>
        ImportedMediaRules.Validate(ImportedMediaRules.MaximumDurationSeconds);

    [Fact]
    public void Validate_rejects_duration_above_limit()
    {
        var error = Assert.Throws<MediaPreparationException>(() => ImportedMediaRules.Validate(ImportedMediaRules.MaximumDurationSeconds + 0.1));
        Assert.Equal(MediaPreparationFailure.DurationLimitExceeded, error.Failure);
        Assert.Equal([300], ImportedMediaRules.MessageArguments(error));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NaN)]
    public void Validate_rejects_invalid_durations(double duration)
    {
        var error = Assert.Throws<MediaPreparationException>(() => ImportedMediaRules.Validate(duration));
        Assert.Equal(MediaPreparationFailure.InvalidDuration, error.Failure);
    }

    [Fact]
    public void Limit_is_300_minutes_and_frames_past_it_exceed()
    {
        Assert.Equal(300, ImportedMediaRules.MaximumMinutes);
        Assert.False(ImportedMediaRules.ExceedsLimit(300L * 60 * 16000, 16000));
        Assert.True(ImportedMediaRules.ExceedsLimit((300L * 60 * 16000) + 1, 16000));
    }

    [Fact]
    public void Every_failure_has_a_media_key_and_extraction_shows_only_the_hresult()
    {
        foreach (var failure in Enum.GetValues<MediaPreparationFailure>())
        {
            Assert.StartsWith("Media_", ImportedMediaRules.MessageKey(failure), StringComparison.Ordinal);
        }

        Assert.Equal("0xC00D36C4", ImportedMediaRules.HresultDetail(unchecked((int)0xC00D36C4)));
        var error = new MediaPreparationException(MediaPreparationFailure.ExtractionFailed, ImportedMediaRules.HresultDetail(-2147024894));
        Assert.Equal(["0x80070002"], ImportedMediaRules.MessageArguments(error));
    }

    [Fact]
    public void Import_file_names_are_unique_wavs_in_the_diduny_temp_folder()
    {
        var name = ImportedMediaRules.NewImportFileName();
        Assert.StartsWith("import-", name, StringComparison.Ordinal);
        Assert.EndsWith(".wav", name, StringComparison.Ordinal);
        Assert.NotEqual(name, ImportedMediaRules.NewImportFileName());
        Assert.Equal("Diduny", Path.GetFileName(ImportedMediaRules.DefaultTemporaryDirectory));
    }
}
