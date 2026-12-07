using Diduny.Win.Core.Audio;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Dictation;

// Port of: AppDelegate.checkForOrphanedRecordings (voice part), RecoveryRecordingProcessor.process and
// AppDelegate.recoverRecording (.voice branch) (Diduny/App/AppDelegate.swift, Diduny/Core/Storage/RecoveryStateManager.swift).
// Windows deviation (P1 exit check "a Needs processing row; Process now finishes it"): instead of the Mac's modal
// "Recover Previous Recording?" alert, the orphaned WAV becomes a needsRecovery library row with the
// orphanedSession badge; Process now transcribes it, Save audio only keeps it as unprocessed.
/// <summary>Crash recovery of a dictation (spec 08 section 7.1). Call on the UI thread after the library loaded.</summary>
public sealed class DictationRecovery(
    RecordingsLibrary library,
    RecoveryStateManager recovery,
    IDictationCloud cloud,
    IDictationSettings settings,
    IDictationDelivery delivery,
    IDictationFeedback feedback)
{
    /// <summary>
    /// At launch: turns a leftover voice (or voice translation) WAV into a needsRecovery row and clears the state.
    /// A state without its file is cleared. Meeting states are left alone (their own recovery owns them).
    /// Returns the new row id.
    /// </summary>
    public async Task<Guid?> PromoteOrphanedRecordingAsync()
    {
        if (recovery.HasOrphanedRecording() is not { } orphan)
        {
            return null;
        }

        var (state, fileExists) = orphan;
        if (state.RecordingType is RecoveryRecordingType.Meeting or RecoveryRecordingType.MeetingTranslation)
        {
            return null;
        }

        if (!fileExists)
        {
            recovery.ClearState();
            return null;
        }

        Log.App.Info($"Found an orphaned dictation recording");
        byte[] audio;
        double duration;
        try
        {
            // Pcm16WavWriter.ReadSamples also reads a WAV whose header sizes were never written (killed process).
            var samples = Pcm16WavWriter.ReadSamples(state.TempFilePath, out var rate);
            duration = rate > 0 ? samples.Length / (double)rate : 0;
            audio = DictationCapturePipeline.EncodeFlac(samples);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.App.Error($"Orphaned dictation unreadable {Log.Error(ex)}: kept for another attempt");
            return null;
        }

        var id = await library.AddAsync(
            audio,
            new NewRecording
            {
                Type = state.RecordingType.LibraryType(),
                DurationSeconds = duration,
                TranslationTargetLanguageCode = state.TranslationTargetLanguage,
                CreatedAt = state.StartTime,
                RecoverySource = RecoverySource.OrphanedSession,
            },
            forceSave: true);
        if (id is not { } recordingId)
        {
            Log.App.Error($"Orphaned dictation could not be saved: kept for another attempt");
            return null;
        }

        await library.MarkNeedsRecoveryAsync(recordingId, state.StartTime.AddSeconds(duration), duration);
        TryDelete(state.TempFilePath);
        recovery.ClearState();
        Log.App.Info($"Orphaned dictation saved as a recovery row {recordingId}");
        return recordingId;
    }

    /// <summary>
    /// "Process recovery" on a voice row (or a translation row with its target): processing → transcribe or translate
    /// (HTTP), clean, format → transcribed, copy the text
    /// (no paste), play the completion sound. On failure the row is <c>failed</c> with the message key in
    /// <c>errorMessage</c>. Returns the text, or null.
    /// </summary>
    public async Task<string?> ProcessAsync(Guid recordingId, CancellationToken cancellationToken = default)
    {
        var recording = library.Items.FirstOrDefault(r => r.Id == recordingId);
        if (recording is null || !recording.HasAttachedAudio)
        {
            return null;
        }

        var translationTarget = recording.Type == RecordingType.Translation ? recording.TranslationTargetLanguageCode : null;
        if (recording.Type != RecordingType.Voice && translationTarget is null)
        {
            Log.App.Warning($"Process recovery: type {Log.Public(recording.Type.RawValue())} is not handled yet");
            return null;
        }

        await library.UpdateStatusAsync(recordingId, ProcessingStatus.Processing);
        try
        {
            var audio = await File.ReadAllBytesAsync(library.AudioPath(recording), cancellationToken);
            // OPEN-QUESTION: the row does not keep the pair hints of the recovery state; a translation uses Your languages.
            var raw = translationTarget is null
                ? await cloud.TranscribeAsync(audio, settings.FillerWords, settings.SpeechLanguageHints, cancellationToken)
                : await cloud.TranslateAsync(audio, translationTarget, settings.SpeechLanguageHints, cancellationToken);
            var cleaned = await cloud.CleanAsync(raw, settings.FillerWords, Net.TranscriptCleanupService.DefaultTimeout, cancellationToken);
            if (translationTarget is not null)
            {
                cleaned = Net.TranscriptCleanupService.ReplaceSemicolonsWithCommas(cleaned);
            }

            var text = MessageFormatting.RequireNonempty(
                MessageFormatting.PreparedMessageText(cleaned, isMessage: true, settings.MessageFormattingMode));
            await library.UpdateStatusAsync(recordingId, ProcessingStatus.Transcribed, text, translationTargetLanguageCode: translationTarget);
            await delivery.CopyAndPasteAsync(text, paste: false, targetProcessId: null, cancellationToken);
            if (settings.PlaySoundOnCompletion)
            {
                feedback.PlayCompletionSound();
            }

            Log.App.Info($"Process recovery: transcribed");
            return text;
        }
        catch (Exception ex)
        {
            Log.App.Error($"Process recovery failed {Log.Error(ex)}");
            var message = ex is EmptyTranscriptionException or Net.TranscriptionException { Error: Net.TranscriptionError.EmptyTranscription }
                ? DictationMessageKeys.NoSpeechDetected
                : DictationMessages.ForError(ex).Key;
            // OPEN-QUESTION: errorMessage holds a resource key here (the Mac stores English text).
            await library.UpdateStatusAsync(recordingId, ProcessingStatus.Failed, error: message);
            return null;
        }
    }

    /// <summary>"Save audio only": the row stays with its audio and no text.</summary>
    public Task<bool> SaveAudioOnlyAsync(Guid recordingId) =>
        library.UpdateStatusAsync(recordingId, ProcessingStatus.Unprocessed);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
