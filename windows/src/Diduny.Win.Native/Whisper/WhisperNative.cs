using System.Runtime.InteropServices;

namespace Diduny.Win.Native.Whisper;

/// <summary>
/// P/Invoke into <c>diduny_whisper.dll</c>, the flat C shim over whisper.cpp v1.9.5 (spec 10 §9.2,
/// <c>windows/native/whisper/</c>). The shim takes wide paths, so model files under a Cyrillic user folder load.
/// </summary>
internal static unsafe partial class WhisperNative
{
    private const string Library = "diduny_whisper";

    [LibraryImport(Library, EntryPoint = "dw_init", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint Init(string path, int useGpu);

    [LibraryImport(Library, EntryPoint = "dw_free")]
    internal static partial void Free(nint context);

    [LibraryImport(Library, EntryPoint = "dw_transcribe")]
    internal static partial int Transcribe(
        nint context,
        float* samples,
        int count,
        byte* languageOrNull,
        int translate,
        byte* promptOrNull,
        int threads,
        delegate* unmanaged[Cdecl]<int, nint, void> progress,
        delegate* unmanaged[Cdecl]<nint, int> abort,
        nint user);

    [LibraryImport(Library, EntryPoint = "dw_segment_count")]
    internal static partial int SegmentCount(nint context);

    [LibraryImport(Library, EntryPoint = "dw_segment_text")]
    internal static partial nint SegmentText(nint context, int index);

    [LibraryImport(Library, EntryPoint = "dw_segment_t0")]
    internal static partial long SegmentT0(nint context, int index);

    [LibraryImport(Library, EntryPoint = "dw_segment_t1")]
    internal static partial long SegmentT1(nint context, int index);

    [LibraryImport(Library, EntryPoint = "dw_vad_init", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint VadInit(string path);

    [LibraryImport(Library, EntryPoint = "dw_vad_detect")]
    internal static partial int VadDetect(nint vad, float* samples, int count);

    [LibraryImport(Library, EntryPoint = "dw_vad_n_probs")]
    internal static partial int VadProbabilityCount(nint vad);

    [LibraryImport(Library, EntryPoint = "dw_vad_probs")]
    internal static partial float* VadProbabilities(nint vad);

    [LibraryImport(Library, EntryPoint = "dw_vad_free")]
    internal static partial void VadFree(nint vad);
}
