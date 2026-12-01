using System;

namespace Gdterm.Core.Recording
{
    /// <summary>Local output timeline. Deliberately has no terminal session or input sender.</summary>
    public sealed class SessionPlayback
    {
        private readonly SessionRecording recording;
        private readonly Action<byte[]> output;
        private readonly Action reset;
        private int next;
        private double position, speed = 1;
        public bool IsPlaying { get; private set; }
        public long PositionMs { get { return (long)position; } }
        public long DurationMs { get { return recording.DurationMs; } }
        public double Speed
        {
            get { return speed; }
            set
            {
                if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0 || value > 16)
                    throw new ArgumentOutOfRangeException(nameof(value));
                speed = value;
            }
        }
        public SessionPlayback(SessionRecording recording, Action<byte[]> output, Action reset)
        {
            this.recording = recording ?? throw new ArgumentNullException(nameof(recording));
            this.output = output ?? throw new ArgumentNullException(nameof(output));
            this.reset = reset ?? throw new ArgumentNullException(nameof(reset));
        }
        public void Play(bool restart = false)
        {
            if (restart || PositionMs >= DurationMs) Seek(0);
            IsPlaying = true;
            Emit();
        }
        public void Pause() { IsPlaying = false; }
        public void Seek(long milliseconds)
        {
            position = Math.Max(0, Math.Min(DurationMs, milliseconds)); next = 0;
            reset(); Emit();
        }
        public void Advance(double elapsedMilliseconds)
        {
            if (double.IsNaN(elapsedMilliseconds) || double.IsInfinity(elapsedMilliseconds) || elapsedMilliseconds < 0)
                throw new ArgumentOutOfRangeException(nameof(elapsedMilliseconds));
            if (!IsPlaying) return;
            position = Math.Min(DurationMs, position + elapsedMilliseconds * speed);
            Emit();
            if (position >= DurationMs) IsPlaying = false;
        }
        private void Emit()
        {
            while (next < recording.Frames.Count && recording.Frames[next].OffsetMs <= position)
            {
                var frame = recording.Frames[next++];
                if (frame.Kind == SessionFrameKind.Output) output(frame.Data);
            }
        }
    }
}
