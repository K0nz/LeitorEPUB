using System.Collections.Generic;
using LeitorEPUB.Services;

namespace LeitorEPUB.Tests;

public class PlaybackCoordinatorTests
{
    private sealed class FakePlaybackEngine : IPlaybackEngine
    {
        public bool IsPlaying { get; set; }
        public bool IsPaused { get; set; }
        public int StartCount { get; private set; }
        public int PauseCount { get; private set; }
        public int ResumeCount { get; private set; }
        public int StopCount { get; private set; }
        public int LastStartIndex { get; private set; } = -1;
        public bool LastStartPaused { get; private set; }
        public List<string>? LastParagraphs { get; private set; }

        public bool StartReading(List<string> paragraphs, int startIndex, bool startPaused)
        {
            StartCount++;
            LastParagraphs = paragraphs;
            LastStartIndex = startIndex;
            LastStartPaused = startPaused;
            IsPlaying = true;
            IsPaused = startPaused;
            return true;
        }

        public void Pause()
        {
            PauseCount++;
            if (IsPlaying)
                IsPaused = true;
        }

        public void Resume()
        {
            ResumeCount++;
            if (IsPlaying)
                IsPaused = false;
        }

        public void Stop()
        {
            StopCount++;
            IsPlaying = false;
            IsPaused = false;
        }
    }

    private sealed class Harness
    {
        public FakePlaybackEngine Engine { get; } = new();
        public List<string> Paragraphs { get; } = new() { "a", "b", "c", "d", "e" };
        public int Index { get; set; } = 1;
        public List<int> Moves { get; } = new();
        public PlaybackCoordinator Coordinator { get; }

        public Harness()
        {
            Coordinator = new PlaybackCoordinator(
                Engine,
                () => Paragraphs,
                () => Index,
                index =>
                {
                    Index = index;
                    Moves.Add(index);
                });
        }
    }

    [Fact]
    public void ToggleStartsReadingWhenStopped()
    {
        var harness = new Harness();

        var toggled = harness.Coordinator.Toggle();

        Assert.True(toggled);
        Assert.True(harness.Engine.IsPlaying);
        Assert.False(harness.Engine.IsPaused);
        Assert.Equal(1, harness.Engine.StartCount);
        Assert.Equal(1, harness.Engine.LastStartIndex);
        Assert.False(harness.Engine.LastStartPaused);
    }

    [Fact]
    public void TogglePausesAndThenResumes()
    {
        var harness = new Harness();
        harness.Coordinator.Start();

        harness.Coordinator.Toggle();
        Assert.True(harness.Engine.IsPaused);
        Assert.Equal(1, harness.Engine.PauseCount);

        harness.Coordinator.Toggle();
        Assert.False(harness.Engine.IsPaused);
        Assert.Equal(1, harness.Engine.ResumeCount);
    }

    [Fact]
    public void MoveToWhilePlayingRestartsAtTheNewIndex()
    {
        var harness = new Harness();
        harness.Coordinator.Start();

        var moved = harness.Coordinator.MoveTo(3);

        Assert.True(moved);
        Assert.Equal(3, harness.Index);
        Assert.Equal(new[] { 3 }, harness.Moves);
        Assert.Equal(2, harness.Engine.StartCount);
        Assert.Equal(3, harness.Engine.LastStartIndex);
        Assert.False(harness.Engine.LastStartPaused);
        Assert.True(harness.Engine.IsPlaying);
        Assert.False(harness.Engine.IsPaused);
    }

    [Fact]
    public void MoveToWhilePausedRestartsPaused()
    {
        var harness = new Harness();
        harness.Coordinator.Start(paused: true);

        harness.Coordinator.MoveTo(4);

        Assert.Equal(4, harness.Engine.LastStartIndex);
        Assert.True(harness.Engine.LastStartPaused);
        Assert.True(harness.Engine.IsPaused);
    }

    [Fact]
    public void MoveToWhileStoppedOnlyChangesThePosition()
    {
        var harness = new Harness();

        var moved = harness.Coordinator.MoveTo(0);

        Assert.True(moved);
        Assert.Equal(0, harness.Index);
        Assert.Equal(0, harness.Engine.StartCount);
        Assert.False(harness.Engine.IsPlaying);
    }

    [Fact]
    public void MoveToClampsTheIndexToTheBookBounds()
    {
        var harness = new Harness();

        harness.Coordinator.MoveTo(99);

        Assert.Equal(4, harness.Index);
    }

    [Fact]
    public void StartReturnsFalseWithoutParagraphs()
    {
        var harness = new Harness();
        harness.Paragraphs.Clear();

        var started = harness.Coordinator.Start();

        Assert.False(started);
        Assert.Equal(0, harness.Engine.StartCount);
    }

    [Fact]
    public void DialogPauseResumesWhenTheScopeIsDisposed()
    {
        var harness = new Harness();
        harness.Coordinator.Start();

        using (harness.Coordinator.PauseForDialog())
        {
            Assert.True(harness.Engine.IsPaused);
            Assert.Equal(1, harness.Engine.PauseCount);
        }

        Assert.False(harness.Engine.IsPaused);
        Assert.Equal(1, harness.Engine.ResumeCount);
    }

    [Fact]
    public void DialogPauseDoesNotResumePlaybackThatWasAlreadyPaused()
    {
        var harness = new Harness();
        harness.Coordinator.Start(paused: true);

        using (harness.Coordinator.PauseForDialog())
        {
            Assert.True(harness.Engine.IsPaused);
        }

        Assert.True(harness.Engine.IsPaused);
        Assert.Equal(0, harness.Engine.ResumeCount);
    }

    [Fact]
    public void DialogJumpRestartsAtTheNewIndexWithoutResumingTwice()
    {
        var harness = new Harness();
        harness.Coordinator.Start();

        using (var pause = harness.Coordinator.PauseForDialog())
        {
            Assert.True(harness.Engine.IsPaused);

            pause.Dismiss();
            harness.Coordinator.MoveTo(4);

            Assert.Equal(4, harness.Index);
            Assert.True(harness.Engine.IsPlaying);
            Assert.False(harness.Engine.IsPaused);
            Assert.Equal(2, harness.Engine.StartCount);
        }

        Assert.False(harness.Engine.IsPaused);
        Assert.Equal(0, harness.Engine.ResumeCount);
    }

    [Fact]
    public void DismissPreventsTheAutomaticResume()
    {
        var harness = new Harness();
        harness.Coordinator.Start();

        using (var pause = harness.Coordinator.PauseForDialog())
        {
            pause.Dismiss();
        }

        Assert.True(harness.Engine.IsPaused);
        Assert.Equal(0, harness.Engine.ResumeCount);
    }

    [Fact]
    public void StopClearsTheStateAndRaisesStateChanged()
    {
        var harness = new Harness();
        var changes = 0;
        harness.Coordinator.StateChanged += () => changes++;
        harness.Coordinator.Start();

        harness.Coordinator.Stop();

        Assert.False(harness.Engine.IsPlaying);
        Assert.False(harness.Engine.IsPaused);
        Assert.Equal(1, harness.Engine.StopCount);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void MoveToConsumesTheDialogSnapshotWithoutDismiss()
    {
        var harness = new Harness();
        harness.Coordinator.Start();

        using (harness.Coordinator.PauseForDialog())
        {
            harness.Coordinator.MoveTo(3);
        }

        Assert.Equal(3, harness.Index);
        Assert.Equal(2, harness.Engine.StartCount);
        Assert.Equal(3, harness.Engine.LastStartIndex);
        Assert.True(harness.Engine.IsPlaying);
        Assert.False(harness.Engine.IsPaused);
        Assert.Equal(0, harness.Engine.ResumeCount);
    }

    [Fact]
    public void StopDuringDialogPausePreventsTheAutomaticResume()
    {
        var harness = new Harness();
        harness.Coordinator.Start();

        using (harness.Coordinator.PauseForDialog())
        {
            harness.Coordinator.Stop();
        }

        Assert.False(harness.Engine.IsPlaying);
        Assert.False(harness.Engine.IsPaused);
        Assert.Equal(0, harness.Engine.ResumeCount);
    }

    [Fact]
    public void StartAfterDialogPauseClearsThePendingScope()
    {
        var harness = new Harness();
        harness.Coordinator.Start();

        using (var pause = harness.Coordinator.PauseForDialog())
        {
            harness.Coordinator.Start(pause.WasPaused);
        }

        Assert.True(harness.Engine.IsPlaying);
        Assert.False(harness.Engine.IsPaused);
        Assert.Equal(2, harness.Engine.StartCount);
        Assert.Equal(0, harness.Engine.ResumeCount);
    }

    [Fact]
    public void NestedDialogPausesResumeOnlyOnce()
    {
        var harness = new Harness();
        harness.Coordinator.Start();

        var outer = harness.Coordinator.PauseForDialog();
        var inner = harness.Coordinator.PauseForDialog();
        Assert.Equal(1, harness.Engine.PauseCount);

        outer.Dispose();
        Assert.True(harness.Engine.IsPaused);

        inner.Dispose();
        Assert.False(harness.Engine.IsPaused);
        Assert.Equal(1, harness.Engine.ResumeCount);

        outer.Dispose();
        Assert.Equal(1, harness.Engine.ResumeCount);
    }

    [Fact]
    public void DialogPauseRaisesStateChangedOnlyForRealTransitions()
    {
        var harness = new Harness();
        harness.Coordinator.Start();
        var changes = 0;
        harness.Coordinator.StateChanged += () => changes++;

        using (harness.Coordinator.PauseForDialog())
        {
            Assert.Equal(1, changes);
        }

        Assert.Equal(2, changes);

        harness.Coordinator.Toggle();
        Assert.Equal(3, changes);

        using (harness.Coordinator.PauseForDialog())
        {
        }

        // Já estava pausado pelo usuário: nada muda e nenhum evento extra.
        Assert.Equal(3, changes);
    }
}
