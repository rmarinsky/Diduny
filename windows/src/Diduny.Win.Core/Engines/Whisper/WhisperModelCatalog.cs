using System.Globalization;

namespace Diduny.Win.Core.Engines.Whisper;

// Port of: WhisperModelManager.WhisperModel (Diduny/Core/Whisper/WhisperModelManager.swift)
public sealed record WhisperModel(
    string Name,
    string DisplayName,
    string SizeDescription,
    double Speed,
    double Accuracy,
    bool IsEnglishOnly,
    string RamUsage)
{
    public string Id => Name;

    /// <summary>Large v3 Turbo is the model the menus recommend.</summary>
    public bool IsRecommended => Name == WhisperModelCatalog.RecommendedName;

    /// <summary>Whisper translates only into English, and only multilingual non-Turbo models do.</summary>
    public bool TranslatesToEnglish => !IsEnglishOnly && !Name.Contains("turbo", StringComparison.Ordinal);

    /// <summary><see cref="SizeDescription"/> in bytes, decimal units ("547 MB", "1.5 GB"); 0 if unreadable.</summary>
    public long SizeBytes
    {
        get
        {
            var parts = SizeDescription.Split(' ');
            if (parts.Length != 2 || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                return 0;
            }

            var unit = parts[1] switch
            {
                "GB" => 1_000_000_000d,
                "MB" => 1_000_000d,
                _ => 0d,
            };
            return (long)Math.Round(value * unit, MidpointRounding.AwayFromZero);
        }
    }

    public string FileName => Name + ".bin";

    public string Sha256 => WhisperModelCatalog.Sha256ByName.GetValueOrDefault(Name, string.Empty);

    public Uri DownloadUrl => new($"https://huggingface.co/ggerganov/whisper.cpp/resolve/{WhisperModelCatalog.PinnedCommit}/{FileName}");
}

// Port of: WhisperModelManager.availableModels and WhisperModel statics (Diduny/Core/Whisper/WhisperModelManager.swift)
public static class WhisperModelCatalog
{
    public const string RecommendedName = "ggml-large-v3-turbo";

    /// <summary>Pinned to one commit of the repository, so a changed file on <c>main</c> is never downloaded.</summary>
    public const string PinnedCommit = "5359861c739e955e79d9a303bcbc70fb988958b1";

    /// <summary>SHA-256 of each file at <see cref="PinnedCommit"/>. A download that does not match is deleted.</summary>
    public static readonly IReadOnlyDictionary<string, string> Sha256ByName = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ggml-tiny"] = "be07e048e1e599ad46341c8d2a135645097a538221678b7acdd1b1919c6e1b21",
        ["ggml-tiny.en"] = "921e4cf8686fdd993dcd081a5da5b6c365bfde1162e72b08d75ac75289920b1f",
        ["ggml-base"] = "60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe",
        ["ggml-base.en"] = "a03779c86df3323075f5e796cb2ce5029f00ec8869eee3fdfb897afe36c6d002",
        ["ggml-small"] = "1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b",
        ["ggml-small.en"] = "c6138d6d58ecc8322097e0f987c32f1be8bb0a18532a3f88f734d1bbf9c41e5d",
        ["ggml-medium"] = "6c14d5adee5f86394037b4e4e8b59f1673b6cee10e3cf0b11bbdbee79c156208",
        ["ggml-medium.en"] = "cc37e93478338ec7700281a7ac30a10128929eb8f427dda2e865faa8f6da4356",
        ["ggml-large-v2"] = "9a423fe4d40c82774b6af34115b8b935f34152246eb19e80e376071d3f999487",
        ["ggml-large-v3"] = "64d182b440b98d5203c4f9bd541544d84c605196c4f7b845dfa11fb23594d1e2",
        ["ggml-large-v3-turbo"] = "1fc70f774d38eb169993ac391eea357ef47c88757ef72ee5943879b7e8e2bc69",
        ["ggml-large-v3-turbo-q5_0"] = "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2",
    };

    // Display names are not localized (the Mac catalog has them in code); "(recommended)" is a UI suffix.
    public static readonly IReadOnlyList<WhisperModel> All =
    [
        new("ggml-tiny", "Tiny", "75 MB", 0.95, 0.60, false, "~0.3 GB"),
        new("ggml-tiny.en", "Tiny (English)", "75 MB", 0.95, 0.65, true, "~0.3 GB"),
        new("ggml-base", "Base", "142 MB", 0.85, 0.72, false, "~0.5 GB"),
        new("ggml-base.en", "Base (English)", "142 MB", 0.85, 0.75, true, "~0.5 GB"),
        new("ggml-small", "Small", "466 MB", 0.65, 0.82, false, "~1.0 GB"),
        new("ggml-small.en", "Small (English)", "466 MB", 0.65, 0.85, true, "~1.0 GB"),
        new("ggml-medium", "Medium", "1.5 GB", 0.45, 0.90, false, "~2.6 GB"),
        new("ggml-medium.en", "Medium (English)", "1.5 GB", 0.45, 0.92, true, "~2.6 GB"),
        new("ggml-large-v2", "Large v2", "2.9 GB", 0.30, 0.96, false, "~3.8 GB"),
        new("ggml-large-v3", "Large v3", "2.9 GB", 0.30, 0.98, false, "~3.9 GB"),
        new("ggml-large-v3-turbo", "Large v3 Turbo", "1.5 GB", 0.75, 0.97, false, "~1.8 GB"),
        new("ggml-large-v3-turbo-q5_0", "Large v3 Turbo (Q5)", "547 MB", 0.75, 0.95, false, "~1.0 GB"),
    ];

    /// <summary><c>%LOCALAPPDATA%\Diduny\models\</c>: one folder for every channel (spec 08 §1.1, §2).</summary>
    public static string DefaultModelsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Diduny", "models");

    public static WhisperModel? Find(string? name) => All.FirstOrDefault(m => m.Name == name);
}
