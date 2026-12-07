using Diduny.Win.Core.Library;
using Diduny.Win.Core.Library.Trim;

namespace Diduny.Win.Core.Tests.Library.Trim;

// Port of: AudioTrimEditorTests (DidunyTests/AudioTrimEditorTests.swift), all 7 cases, plus one Windows format case.
public sealed class AudioTrimEditorTests
{
    private static AudioTrimRange R(double start, double end) => new() { StartSeconds = start, EndSeconds = end };

    [Fact]
    public void DragIsOneUndoAndNewEditClearsRedo()
    {
        var editor = new AudioTrimEditorState(28800, null);
        editor.BeginGesture();
        editor.SetEnd(7200);
        editor.SetEnd(4500);
        editor.EndGesture();
        Assert.Equal(4500, editor.Range.EndSeconds);
        editor.Undo();
        Assert.Equal(28800, editor.Range.EndSeconds);
        Assert.False(editor.CanUndo);
        Assert.True(editor.CanRedo);
        editor.Redo();
        Assert.Equal(4500, editor.Range.EndSeconds);
        editor.Undo();
        editor.SetStart(60);
        Assert.False(editor.CanRedo);
        Assert.True(editor.IsDirty);
    }

    [Fact]
    public void RestoreOriginalCanBeUndoneAndCancelLeavesSavedRange()
    {
        var saved = R(60, 4500);
        var editor = new AudioTrimEditorState(28800, saved);
        Assert.False(editor.IsDirty);
        editor.RestoreOriginal();
        Assert.True(editor.IsDirty);
        editor.Undo();
        Assert.Equal(saved, editor.Range);
        Assert.False(editor.IsDirty);
        editor.SetEnd(5000);
        editor.Cancel();
        Assert.Equal(saved, editor.Range);
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public void TimeFieldsRejectInvalidInputAndClampHandles()
    {
        var editor = new AudioTrimEditorState(28800, null);
        Assert.False(editor.SetTime("00:90:00", isStart: false));
        Assert.False(editor.SetTime("abc", isStart: true));
        Assert.False(editor.SetTime("09:00:00", isStart: false));
        Assert.True(editor.SetTime("01:15:00", isStart: false));
        editor.SetStart(6000);
        Assert.True(editor.Range.StartSeconds < editor.Range.EndSeconds);
        Assert.Equal(4500, editor.Range.EndSeconds);
    }

    [Fact]
    public void IncompleteTimeDraftBlocksSaveAndRemainsDirty()
    {
        var editor = new AudioTrimEditorState(28800, null);
        editor.EditTime("01:15:00", isStart: false);
        editor.EditTime("00:12", isStart: false);
        Assert.True(editor.HasInvalidTime);
        Assert.True(editor.IsDirty);
        Assert.False(editor.CommitTimeFields());
        editor.EditTime("00:01:00", isStart: true);
        Assert.True(editor.HasInvalidTime);
        editor.EditTime("01:15:00", isStart: false);
        Assert.False(editor.HasInvalidTime);
        Assert.True(editor.CommitTimeFields());
        Assert.Equal(60, editor.Range.StartSeconds);
        Assert.Equal(4500, editor.Range.EndSeconds);
    }

    [Fact]
    public void ChangingFromFieldToDragPreservesBothUndoSteps()
    {
        var editor = new AudioTrimEditorState(28800, null);
        editor.BeginGesture();
        editor.SetEnd(4500);
        editor.BeginGesture();
        editor.SetStart(60);
        editor.EndGesture();
        editor.Undo();
        Assert.Equal(R(0, 4500), editor.Range);
        editor.Undo();
        Assert.Equal(R(0, 28800), editor.Range);
    }

    [Fact]
    public void UndoCommitsAndRevertsAnActiveFieldEdit()
    {
        var editor = new AudioTrimEditorState(28800, null);
        editor.BeginGesture();
        editor.SetEnd(4500);
        Assert.True(editor.CanUndo);
        editor.Undo();
        Assert.Equal(28800, editor.Range.EndSeconds);
        Assert.True(editor.CanRedo);
    }

    [Fact]
    public void IncompleteFirstTimeEditCanBeUndoneAndRedone()
    {
        var editor = new AudioTrimEditorState(28800, null);
        editor.BeginGesture();
        editor.EditTime("00:12", isStart: false);
        editor.EndGesture();
        Assert.True(editor.CanUndo);
        editor.Undo();
        Assert.Equal("08:00:00", editor.EndText);
        Assert.False(editor.HasInvalidTime);
        editor.Redo();
        Assert.Equal("00:12", editor.EndText);
        Assert.True(editor.HasInvalidTime);
    }

    [Fact]
    public void FormatShowsMillisecondsOnlyWithAFraction()
    {
        Assert.Equal("01:02:03", AudioTrimEditorState.Format(3723));
        Assert.Equal("00:00:10.250", AudioTrimEditorState.Format(10.25));
        Assert.Equal(10.25, AudioTrimEditorState.Parse("00:00:10.250"));
        Assert.Null(new AudioTrimEditorState(100, null).RangeToSave);
    }
}
