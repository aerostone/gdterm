using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Gdterm.Core;

namespace Gdterm.Terminal
{
    /// <summary>Records successfully sent terminal input and its timing. The shared application workflow owns consent.</summary>
    public class MacroRecorder : IDisposable
    {
        private readonly object sync = new object();
        private readonly List<MacroStep> steps = new List<MacroStep>();
        private Stopwatch timer;
        private bool recording;
        private long lastTimestamp;
        private TimeSpan duration;

        public bool IsRecording { get { lock (sync) return recording; } }
        public int StepCount { get { lock (sync) return steps.Count; } }
        public TimeSpan Duration { get { lock (sync) return recording ? timer.Elapsed : duration; } }

        public IReadOnlyList<MacroStep> SnapshotSteps()
        {
            lock (sync)
            {
                var copy = new List<MacroStep>(steps.Count);
                foreach (var step in steps)
                    copy.Add(new MacroStep { DelayMs = step.DelayMs, Input = step.Input, StepType = step.StepType });
                return copy.AsReadOnly();
            }
        }

        public void StartRecording()
        {
            lock (sync)
            {
                steps.Clear();
                duration = TimeSpan.Zero;
                timer = Stopwatch.StartNew();
                lastTimestamp = 0;
                recording = true;
            }
        }

        public void RecordInput(string input)
        {
            lock (sync)
            {
                if (!recording || string.IsNullOrEmpty(input)) return;
                long now = timer.ElapsedMilliseconds;
                steps.Add(new MacroStep { DelayMs = now - lastTimestamp, Input = input, StepType = MacroStepType.Input });
                lastTimestamp = now;
            }
        }

        public void StopRecording()
        {
            lock (sync)
            {
                if (!recording) return;
                timer.Stop(); duration = timer.Elapsed; recording = false;
            }
        }

        /// <summary>Reassembles fragmented keystrokes before command inspection.</summary>
        public string GetReplayText()
        {
            var text = new StringBuilder();
            foreach (var step in SnapshotSteps())
                if (step.StepType == MacroStepType.Input) text.Append(step.Input);
            return text.ToString();
        }

        // Low-level replay remains for existing consumers; UI entry points use MacroWorkflow.
        public async Task ReplayAsync(ITerminalSession session, double speed = 1.0, CancellationToken ct = default(CancellationToken))
        {
            if (session == null) throw new ArgumentNullException("session");
            ValidateSpeed(speed);
            var snapshot = SnapshotSteps(); ValidateSteps(snapshot);
            foreach (var step in snapshot)
            {
                ct.ThrowIfCancellationRequested();
                await DelayAsync(step.DelayMs, speed, ct);
                ct.ThrowIfCancellationRequested();
                if (!session.IsConnected || session.IsZmodemReceiving) throw new OperationCanceledException();
                if (step.StepType == MacroStepType.Input) session.SendInput(step.Input);
            }
        }

        public void SaveToFile(string filePath)
        {
            var snapshot = SnapshotSteps(); ValidateSteps(snapshot);
            var text = new StringBuilder("{\"version\":1,\"duration\":").Append((long)Duration.TotalMilliseconds).Append(",\"steps\":[");
            for (int i = 0; i < snapshot.Count; i++)
            {
                if (i > 0) text.Append(',');
                var step = snapshot[i];
                text.Append("{\"delay\":").Append(step.DelayMs).Append(",\"type\":").Append((int)step.StepType)
                    .Append(",\"input\":\"").Append(JsonText.Escape(step.Input)).Append("\"}");
            }
            text.Append("]}");
            string full = Path.GetFullPath(filePath);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            string temporary = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, text.ToString(), new UTF8Encoding(false));
                if (File.Exists(full)) File.Replace(temporary, full, null);
                else File.Move(temporary, full);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        public void LoadFromFile(string filePath)
        {
            if (!File.Exists(filePath)) throw new FileNotFoundException(L10n.T("宏文件不存在"), filePath);
            try
            {
                string json = File.ReadAllText(filePath, Encoding.UTF8);
                JsonText.TransformStringProperties(json, (property, value) => value);
                Recording loaded;
                using (var input = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                    loaded = (Recording)new DataContractJsonSerializer(typeof(Recording)).ReadObject(input);
                if (loaded == null || loaded.Version != 1 || loaded.Steps == null) throw new SerializationException();
                ValidateSteps(loaded.Steps);
                long total = 0;
                foreach (var step in loaded.Steps) total = checked(total + step.DelayMs);
                if (loaded.Duration < 0) throw new SerializationException();
                var loadedDuration = TimeSpan.FromMilliseconds(Math.Max(total, loaded.Duration ?? total));
                lock (sync)
                {
                    timer?.Stop(); recording = false;
                    steps.Clear(); steps.AddRange(loaded.Steps); duration = loadedDuration;
                }
            }
            catch (Exception ex) when (ex is FormatException || ex is SerializationException || ex is OverflowException || ex is ArgumentException)
            { throw new InvalidDataException(L10n.T("宏文件已损坏或格式不受支持。"), ex); }
        }

        public static MacroRecorder FromFile(string filePath)
        {
            var recorder = new MacroRecorder();
            try { recorder.LoadFromFile(filePath); return recorder; }
            catch { recorder.Dispose(); throw; }
        }

        public static void ValidateSteps(IReadOnlyList<MacroStep> snapshot)
        {
            if (snapshot == null) throw new ArgumentNullException("snapshot");
            foreach (var step in snapshot)
                if (step == null || step.DelayMs < 0 || !Enum.IsDefined(typeof(MacroStepType), step.StepType) ||
                    (step.StepType == MacroStepType.Input && step.Input == null))
                    throw new InvalidDataException(L10n.T("宏文件已损坏或格式不受支持。"));
        }

        public static void ValidateSpeed(double speed)
        {
            if (speed <= 0 || double.IsNaN(speed) || double.IsInfinity(speed)) throw new ArgumentOutOfRangeException("speed");
        }

        public static async Task DelayAsync(long milliseconds, double speed, CancellationToken token)
        {
            // Task.Delay only accepts Int32 milliseconds on the classic runtime. Preserve long recordings in chunks.
            double remaining = milliseconds / speed;
            while (remaining >= 1)
            {
                int chunk = (int)Math.Min(int.MaxValue, remaining);
                await Task.Delay(chunk, token);
                remaining -= chunk;
            }
        }

        public void Dispose()
        {
            lock (sync) { timer?.Stop(); recording = false; steps.Clear(); duration = TimeSpan.Zero; }
        }

        [DataContract]
        private sealed class Recording
        {
            [DataMember(Name = "version", IsRequired = true)] public int Version { get; set; }
            [DataMember(Name = "duration")] public long? Duration { get; set; }
            [DataMember(Name = "steps", IsRequired = true)] public List<MacroStep> Steps { get; set; }
        }
    }

    public enum MacroStepType { Input = 0, Delay = 1 }

    [DataContract]
    public class MacroStep
    {
        [DataMember(Name = "delay", IsRequired = true)] public long DelayMs { get; set; }
        [DataMember(Name = "input")] public string Input { get; set; }
        [DataMember(Name = "type", IsRequired = true)] public MacroStepType StepType { get; set; }
    }
}
