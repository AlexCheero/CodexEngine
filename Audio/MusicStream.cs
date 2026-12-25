using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Brutal.OpenAlApi;
using CodexEngine.Framework.Audio;
using static Brutal.OpenAlApi.Al.Constants;

namespace CodexEngine.Audio
{
    /// <summary>
    /// A long sound played from disk through a second and a half of small buffers, which one worker thread fills for all
    /// streams: music, a layer of it, an ambience, a long speech. Made, it opens its file on the worker, so nothing waits for
    /// the disk; it may be told to play at once. Use it from the game's thread.
    /// </summary>
    public sealed class MusicStream : IDisposable
    {
        const int Buffers = 6, BufferFrames = 12000;

        // ---- the worker, one for all streams
        static readonly List<MusicStream> all = new List<MusicStream>();
        static readonly AutoResetEvent wake = new AutoResetEvent(false);
        static Thread worker;
        static readonly short[] samples = new short[BufferFrames * 2];

        readonly object sync = new object();
        readonly uint source;
        readonly uint[] buffers = new uint[Buffers];
        readonly Queue<uint> free = new Queue<uint>();
        readonly Queue<(int Frames, int Rate, long From, string Path)> queued = new Queue<(int, int, long, string)>();
        string path;
        AudioFile file, coming;
        bool playing, done, disposed;
        float volume = 1, pan, cutoff = AudioBus.Open;
        int rate;
        long seek = -1;

        /// <summary>Plays the file's loop round and round (<see cref="AudioFile.LoopStart"/>).</summary>
        public bool Loop { get; init; }
        /// <summary>
        /// Asked on the worker thread for the file to go on with when one ends, without a gap; null ends the stream. Files of
        /// another sample rate begin once the last has been heard out.
        /// </summary>
        public Func<string> Next { get; init; }
        /// <summary>The file that is read now; what is heard is up to a second and a half behind.</summary>
        public string Path { get { lock (sync) return path; } }
        /// <summary>It was heard to its end, or could not be read (<see cref="Error"/>).</summary>
        public bool Ended { get; private set; }
        /// <summary>Why a file could not be read, or null.</summary>
        public string Error { get; private set; }
        /// <summary>The seconds of the file that is read, once it is open; 0 before.</summary>
        public float Length { get; private set; }

        public MusicStream(string path)
        {
            AudioDevice.Ensure();
            this.path = path;
            source = AudioDevice.GenSource();
            unsafe { fixed (uint* b = buffers) Al.PInvoke.GenBuffers(Buffers, b); }
            foreach (uint b in buffers) free.Enqueue(b);
            lock (all)
            {
                all.Add(this);
                if (worker == null) { AudioDevice.Closing += Close; worker = new Thread(Work) { IsBackground = true, Name = "Music" }; worker.Start(); }
            }
            wake.Set();
        }

        public float Volume { get => volume; set { if (volume == value || disposed) return; volume = value; Al.PInvoke.Sourcef(source, AL_GAIN, Math.Clamp(value, 0f, 1f)); } }
        /// <summary>-1 left to 1 right.</summary>
        public float Pan { get => pan; set { if (pan == value || disposed) return; pan = value; AudioDevice.SetPan(source, 2, value); } }
        /// <summary>Highs above this many Hz are cut.</summary>
        public float LowPass { get => cutoff; set { if (Math.Abs(cutoff - value) <= cutoff * .01f || disposed) return; cutoff = value; AudioDevice.Shape(source, value, 0); } }

        /// <summary>Whether it plays, or will once its file is open. Setting it pauses and goes on from there.</summary>
        public bool Playing
        {
            get => playing;
            set
            {
                if (disposed) return;
                lock (sync)
                {
                    if (playing == value) return;
                    playing = value;
                    if (!value) Al.PInvoke.SourcePause(source);
                    else if (queued.Count > 0) Al.PInvoke.SourcePlay(source);
                }
                wake.Set();
            }
        }

        /// <summary>The second of its file that is heard.</summary>
        public float Position
        {
            get
            {
                lock (sync)
                {
                    return Playhead(out var at, out int into) ? (float)((at.From + into) / (double)at.Rate) : 0;
                }
            }
        }

        /// <summary>The file that is heard now; <see cref="Path"/> until the first of it is.</summary>
        public string Heard { get { lock (sync) return Playhead(out var at, out _) ? at.Path : path; } }

        // The buffer that is heard, and how many of its frames were.
        bool Playhead(out (int Frames, int Rate, long From, string Path) at, out int into)
        {
            at = default; into = 0;
            if (disposed || queued.Count == 0 || rate == 0) return false;
            int offset;
            unsafe { Al.PInvoke.GetSourcei(source, AL_SAMPLE_OFFSET, &offset); }
            into = offset;
            foreach (var buffer in queued)
            {
                if (into < buffer.Frames) { at = buffer; return true; }
                into -= buffer.Frames;
            }
            return false;
        }

        /// <summary>Seconds of the file left to hear, or infinity while it loops or is not open yet.</summary>
        public float Remaining => Loop || Length <= 0 ? float.PositiveInfinity : Math.Max(0, Length - Position);

        /// <summary>Goes to a second of the file; what was read ahead is thrown away.</summary>
        public void Seek(float seconds)
        {
            lock (sync) { seek = Math.Max(0, (long)(seconds * 1000)); Ended = false; done = false; }
            wake.Set();
        }

        static void Close()
        {
            lock (all)
            {
                foreach (var stream in all) lock (stream.sync) stream.disposed = true;
                all.Clear();
            }
        }

        static void Work()
        {
            var turn = new List<MusicStream>();
            while (true)
            {
                turn.Clear();
                lock (all) turn.AddRange(all);
                bool behind = false;
                foreach (var stream in turn)
                    lock (stream.sync)
                    {
                        if (stream.disposed) continue;
                        try { behind |= stream.Fill(); }
                        catch (Exception e) { stream.Fail(e.Message); }
                    }
                if (!behind) wake.WaitOne(turn.Count == 0 ? Timeout.Infinite : 60);
            }
        }

        void Fail(string why) { Error = $"{path}: {why}"; done = true; Ended = true; file?.Dispose(); file = null; }

        /// <summary>One buffer at a time, so that a stream that opens does not hold up another that runs dry. True when more is wanted.</summary>
        bool Fill()
        {
            Collect();
            if (seek >= 0) Rewind();
            // (a source that has stopped calls whatever is queued on it next already heard, until it is played or rewound)
            if (queued.Count == 0) Al.PInvoke.SourceRewind(source);
            if (done && file == null && coming == null)
            {
                if (queued.Count == 0) Ended = true;
                return false;
            }
            if (file == null && coming == null) file = Take(path);
            if (coming != null)
            {
                // Another rate cannot follow in the same queue.
                if (queued.Count > 0 && coming.Rate != rate) return false;
                file = coming; coming = null;
            }
            Length = file.Seconds;
            if (free.Count == 0) return false;
            long from = file.Position;
            int got = file.Read(samples, Loop);
            if (got > 0)
            {
                rate = file.Rate;
                uint buffer = free.Dequeue();
                unsafe
                {
                    fixed (short* s = samples) Al.PInvoke.BufferData(buffer, AL_FORMAT_STEREO16, s, got * 4, rate);
                    Al.PInvoke.SourceQueueBuffers(source, 1, &buffer);
                }
                queued.Enqueue((got, rate, from, path));
                if (playing && !AudioDevice.IsPlaying(source)) Al.PInvoke.SourcePlay(source);
            }
            if (got < BufferFrames)
            {
                file.Dispose(); file = null;
                if (Next?.Invoke() is { } next) { path = next; coming = Take(next); }
                else done = true;
            }
            return free.Count > 0;
        }

        static AudioFile Take(string path)
        {
            var file = AudioFile.Open(path);
            if (file.Frames > 0) return file;
            file.Dispose();
            throw new InvalidDataException("It is empty.");
        }

        void Collect()
        {
            int heard;
            unsafe { Al.PInvoke.GetSourcei(source, AL_BUFFERS_PROCESSED, &heard); }
            for (; heard > 0; heard--)
            {
                uint buffer;
                unsafe { Al.PInvoke.SourceUnqueueBuffers(source, 1, &buffer); }
                free.Enqueue(buffer);
                queued.Dequeue();
            }
        }

        void Rewind()
        {
            long to = seek;
            seek = -1;
            Al.PInvoke.SourceStop(source);
            // All of the queue goes, not only what was heard: one that never played has heard none of it.
            Al.PInvoke.Sourcei(source, AL_BUFFER, 0);
            queued.Clear(); free.Clear();
            foreach (uint b in buffers) free.Enqueue(b);
            coming?.Dispose(); coming = null;
            file ??= Take(path);
            file.Seek(to * file.Rate / 1000);
        }

        public void Dispose()
        {
            lock (all) all.Remove(this);
            lock (sync)
            {
                if (disposed) return;
                disposed = true;
                AudioDevice.DeleteSource(source);
                unsafe { fixed (uint* b = buffers) AudioDevice.DeleteBuffers(b, Buffers); }
                file?.Dispose(); coming?.Dispose();
                file = coming = null;
            }
        }
    }

    /// <summary>The order in which a list of music is played: as it is or mixed, once or for ever, never the same one twice running.</summary>
    public sealed class MusicPlaylist
    {
        readonly string[] tracks;
        readonly int[] order;
        readonly Random random;
        readonly bool again;
        int at;
        int last = -1;

        /// <param name="seed">Mixes the list anew every round, the same way for the same seed; null plays it as it is.</param>
        public MusicPlaylist(IReadOnlyList<string> tracks, int? seed = null, bool again = true)
        {
            if (tracks.Count == 0) throw new ArgumentException("A playlist has music.", nameof(tracks));
            this.tracks = new string[tracks.Count];
            order = new int[tracks.Count];
            for (int i = 0; i < order.Length; i++) { this.tracks[i] = tracks[i]; order[i] = i; }
            random = seed is { } s ? new Random(s) : null;
            this.again = again;
            Mix();
        }

        void Mix()
        {
            if (random == null) return;
            for (int i = order.Length - 1; i > 0; i--) { int k = random.Next(i + 1); (order[i], order[k]) = (order[k], order[i]); }
            if (order.Length > 1 && order[0] == last) (order[0], order[^1]) = (order[^1], order[0]);
        }

        /// <summary>The next piece, or null after the last.</summary>
        public string Next()
        {
            if (at == order.Length) { if (!again) return null; at = 0; Mix(); }
            last = order[at++];
            return tracks[last];
        }
    }

    /// <summary>
    /// The game's music on a bus: one piece at a time, each fading into the next. <see cref="Update"/> it once a frame, after the
    /// mixer. For layers that sound together, use a <see cref="MusicStream"/> each.
    /// </summary>
    public sealed class MusicPlayer : IDisposable
    {
        sealed class Deck { public MusicStream Stream; public float Level, Speed; }

        readonly AudioBus bus;
        readonly List<Deck> decks = new List<Deck>();
        Deck now;
        MusicPlaylist list;
        float between;

        public MusicPlayer(AudioBus bus) => this.bus = bus;

        public float Volume { get; set; } = 1;
        /// <summary>The file that is heard, or null.</summary>
        public string Playing => now?.Stream.Heard;
        /// <summary>The stream that plays, to seek in or to read its place; null for none.</summary>
        public MusicStream Current => now?.Stream;
        /// <summary>The last file that could not be read, and why; null for none.</summary>
        public string Error { get; private set; }

        /// <summary>Fades to a piece of music in some seconds. The one that plays already goes on.</summary>
        public void Play(string path, float fade = 1, bool loop = true)
        {
            list = null;
            if (now != null && now.Stream.Path == path && !now.Stream.Ended) return;
            Start(path, fade, loop);
        }

        /// <summary>Plays a list, each piece fading into the next over <paramref name="crossfade"/> seconds; 0: one after the other without a gap.</summary>
        public void Play(MusicPlaylist list, float crossfade = 2, float fade = 1)
        {
            this.list = list;
            between = Math.Max(0, crossfade);
            Start(list.Next(), fade, false);
        }

        public void Stop(float fade = 1) { list = null; Leave(fade); }

        void Leave(float fade) { if (now != null) now.Speed = fade > 0 ? -1 / fade : float.NegativeInfinity; now = null; }

        void Start(string path, float fade, bool loop)
        {
            Leave(fade);
            if (path == null || !AudioOutput.IsThere) return;
            var from = list;
            now = new Deck
            {
                Stream = new MusicStream(path) { Loop = loop, Next = from != null && between == 0 ? from.Next : null }, Level = fade > 0 ? 0 : 1, Speed = fade > 0 ? 1 / fade : 0
            };
            now.Stream.Volume = 0;
            decks.Add(now);
        }

        public void Update(float dt)
        {
            if (now != null)
            {
                bool over = now.Stream.Ended;
                if (over && now.Stream.Error != null) Error = now.Stream.Error;
                // (a list of which nothing can be read does not go round in one frame: each tries for a frame)
                if (list != null && (over || between > 0 && now.Stream.Remaining <= between)) { var next = list.Next(); if (next == null) { list = null; if (over) now = null; } else Start(next, between, false); }
                else if (over) now = null;
            }
            for (int i = decks.Count - 1; i >= 0; i--)
            {
                var d = decks[i];
                if (bus.IsPaused) { d.Stream.Playing = false; continue; }
                d.Level = d.Speed == 0 ? d.Level : Math.Clamp(d.Level + d.Speed * dt, 0, 1);
                if (float.IsNaN(d.Level)) d.Level = 0;
                if (d.Stream.Ended || d.Level <= 0 && d.Speed < 0) { d.Stream.Dispose(); decks.RemoveAt(i); continue; }
                // Two that cross sound as loud as one: their squares add up to one.
                float level = MathF.Sin(d.Level * MathF.PI / 2) * Volume;
                bus.Sounding(level);
                d.Stream.Volume = level * bus.Gain;
                d.Stream.LowPass = bus.Cutoff;
                d.Stream.Playing = true;
            }
        }

        public void Dispose() { foreach (var d in decks) d.Stream.Dispose(); decks.Clear(); now = null; }
    }
}
