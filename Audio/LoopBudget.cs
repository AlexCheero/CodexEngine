using System;

namespace CodexEngine.Audio
{
    /// <summary>
    /// The real voices a <see cref="LoopBudget"/> plays its emitters on (<see cref="LoopBank"/> on OpenAL; a fake in checks).
    /// A clip is an index below the clip count the budget was made with; a voice is an index below <see cref="Voices"/>.
    /// </summary>
    public interface ILoopVoices
    {
        /// <summary>Real voices the clip has (how many of its emitters can sound at once).</summary>
        int Voices(int clip);
        /// <summary>The clip's length in seconds at speed 1.</summary>
        float Length(int clip);
        /// <summary>Starts the clip looping on the voice from <paramref name="offset"/> seconds into it.</summary>
        void Start(int clip, int voice, float offset, float volume, float speed, float pan);
        /// <summary>Changes a started voice's volume (0..1), speed (frequency ratio) and pan (-1..1).</summary>
        void Set(int clip, int voice, float volume, float speed, float pan);
        /// <summary>Stops the voice at once.</summary>
        void Stop(int clip, int voice);
        /// <summary>Cuts a voice's highs above a frequency and puts it in the listener's room or out of it. Voices that cannot leave it out.</summary>
        void Shape(int clip, int voice, float cutoffHz, bool inRoom) { }
    }

    /// <summary>A looped sound's handle in a <see cref="LoopBudget"/> (a freed emitter's old handles do nothing).</summary>
    public readonly struct LoopEmitter
    {
        internal readonly int Index, Generation;
        internal LoopEmitter(int index, int generation) { Index = index; Generation = generation; }
        /// <summary>False for the default handle (a silent cue's, or no device).</summary>
        public bool IsValid => Generation != 0;
    }

    /// <summary>
    /// Voice virtualization for looped sounds (engines, horns, sirens, wind): any number of emitters, only the most audible
    /// of them on real voices. Every emitter, real or virtual, keeps its playback position (advanced by its speed each
    /// <see cref="Tick"/>), so one that becomes real again starts where it would have been, not at the clip's start.
    /// <para>Each tick the emitters loud enough to hear (at least <see cref="MinAudible"/>) are ranked: a lower priority number
    /// first, then the louder (a real one counted <see cref="Hysteresis"/> times louder, so two close emitters do not swap
    /// every frame). They take real voices in that order while their clip has a voice and the budget has room
    /// (<see cref="MaxReal"/>). A newly real emitter fades in over <see cref="FadeIn"/> s; one that loses its place, falls
    /// silent or is released fades out over <see cref="FadeOut"/> s and then gives its voice back. Nothing allocates after
    /// construction unless more emitters are made than <c>capacity</c> (the store doubles).</para>
    /// </summary>
    public sealed class LoopBudget
    {
        private struct Emitter
        {
            public int Clip, Priority, Generation, Voice;
            public float Volume, Speed, Pan, Phase, Fade;
            public float Cutoff;
            public bool Live, Released, Chosen, Paused, Room, Reshape;
        }

        /// <summary>Real voices the budget lets sound at once, over every clip.</summary>
        public int MaxReal { get; set; } = 24;
        /// <summary>Below this volume an emitter is not worth a voice.</summary>
        public float MinAudible { get; set; } = .004f;
        /// <summary>How much louder a real emitter counts when ranked (keeps voices from flapping).</summary>
        public float Hysteresis { get; set; } = 1.25f;
        public float FadeIn { get; set; } = .05f;
        public float FadeOut { get; set; } = .08f;

        /// <summary>Emitters live now; those on real voices; those virtual (live, wanting to sound, without a voice).</summary>
        public int Live { get; private set; }
        public int Real { get; private set; }
        public int Virtual { get; private set; }
        /// <summary>Since the budget was made: emitters given a real voice, and real ones that lost it to another.</summary>
        public int Promotions { get; private set; }
        public int Demotions { get; private set; }

        private readonly ILoopVoices voices;
        private int clipCount;
        private float[] lengths;
        /// <summary>Per clip, per voice: the emitter index holding it, or -1.</summary>
        private int[][] holders;
        private int[] chosenPerClip;
        private Emitter[] emitters;
        private int[] order;
        private int count;
        private int generation;
        private bool shapes;

        public LoopBudget(ILoopVoices voices, int clips, int capacity = 64)
        {
            this.voices = voices ?? throw new ArgumentNullException(nameof(voices));
            clipCount = clips;
            lengths = new float[clips];
            holders = new int[clips][];
            chosenPerClip = new int[clips];
            for (int c = 0; c < clips; c++)
            {
                lengths[c] = Math.Max(1e-3f, voices.Length(c));
                holders[c] = new int[Math.Max(0, voices.Voices(c))];
                Array.Fill(holders[c], -1);
            }
            emitters = new Emitter[Math.Max(4, capacity)];
            order = new int[emitters.Length];
        }

        /// <summary>Takes in clips the voices were given since, up to <paramref name="clips"/> of them. Allocates.</summary>
        public void Grow(int clips)
        {
            if (clips <= clipCount) return;
            Array.Resize(ref lengths, clips);
            Array.Resize(ref holders, clips);
            Array.Resize(ref chosenPerClip, clips);
            for (int c = clipCount; c < clips; c++)
            {
                lengths[c] = Math.Max(1e-3f, voices.Length(c));
                holders[c] = new int[Math.Max(0, voices.Voices(c))];
                Array.Fill(holders[c], -1);
            }
            clipCount = clips;
        }

        /// <summary>Holds an emitter where it is in its clip (it fades out and gives its voice back), or lets it go on from there.</summary>
        public void Pause(in LoopEmitter emitter, bool value) { if (Owns(emitter)) emitters[emitter.Index].Paused = value; }

        /// <summary>The highest frequency the emitter lets through, and whether the listener's room is heard with it.</summary>
        public void Shape(in LoopEmitter emitter, float cutoffHz, bool inRoom)
        {
            if (!Owns(emitter)) return;
            ref var e = ref emitters[emitter.Index];
            if (e.Room == inRoom && Math.Abs(e.Cutoff - cutoffHz) <= e.Cutoff * .01f) return;
            e.Cutoff = cutoffHz; e.Room = inRoom; e.Reshape = true;
        }

        /// <summary>A new emitter of <paramref name="clip"/>, silent until <see cref="Set"/> gives it a volume.</summary>
        public LoopEmitter Create(int clip, int priority = 128)
        {
            if ((uint)clip >= (uint)clipCount) throw new ArgumentOutOfRangeException(nameof(clip));
            int index = -1;
            for (int i = 0; i < count; i++) if (!emitters[i].Live) { index = i; break; }
            if (index < 0)
            {
                if (count == emitters.Length)
                {
                    Array.Resize(ref emitters, emitters.Length * 2);
                    Array.Resize(ref order, emitters.Length);
                }
                index = count++;
            }
            if (++generation == 0) generation = 1;
            emitters[index] = new Emitter { Clip = clip, Priority = priority, Generation = generation, Voice = -1, Speed = 1, Cutoff = 22000, Live = true };
            Live++;
            return new LoopEmitter(index, generation);
        }

        /// <summary>What the emitter should sound like now (volume 0..1 with its attenuation, speed as a frequency ratio,
        /// pan -1..1); a <paramref name="priority"/> of 0 or more replaces its priority. Applied at the next <see cref="Tick"/>.</summary>
        public void Set(in LoopEmitter emitter, float volume, float speed, float pan, int priority = -1)
        {
            if (!Owns(emitter)) return;
            ref var e = ref emitters[emitter.Index];
            if (e.Released) return;
            e.Volume = Math.Clamp(volume, 0, 1);
            e.Speed = Math.Clamp(speed, .01f, 4);
            e.Pan = Math.Clamp(pan, -1, 1);
            if (priority >= 0) e.Priority = priority;
        }

        /// <summary>The emitter is done: a real one fades out first, a virtual one is freed at once.</summary>
        public void Release(in LoopEmitter emitter)
        {
            if (!Owns(emitter)) return;
            ref var e = ref emitters[emitter.Index];
            if (e.Voice < 0) Free(emitter.Index);
            else e.Released = true;
        }

        /// <summary>Whether the emitter is on a real voice now.</summary>
        public bool IsReal(in LoopEmitter emitter) => Owns(emitter) && emitters[emitter.Index].Voice >= 0;

        /// <summary>Where the emitter is in its clip, in seconds.</summary>
        public float Phase(in LoopEmitter emitter) => Owns(emitter) ? emitters[emitter.Index].Phase : 0;

        /// <summary>
        /// Stops every real voice now (a pause: no more ticks will fade them). The emitters stay, virtual, and the next
        /// <see cref="Tick"/> gives voices back to those still loud enough.
        /// </summary>
        public void Suspend()
        {
            for (int i = 0; i < count; i++)
            {
                ref var e = ref emitters[i];
                if (!e.Live || e.Voice < 0) continue;
                Unvoice(i);
                if (e.Released) Free(i);
            }
            Real = 0;
        }

        /// <summary>Stops every voice and frees every emitter.</summary>
        public void Clear()
        {
            for (int i = 0; i < count; i++)
            {
                if (!emitters[i].Live) continue;
                if (emitters[i].Voice >= 0) Unvoice(i);
                Free(i);
            }
            count = 0;
            Real = Virtual = 0;
        }

        /// <summary>Advances every emitter's position, picks the real ones and updates the voices.</summary>
        public void Tick(float dt)
        {
            dt = Math.Max(0, dt);
            // Positions move on for every emitter: a virtual one is still playing, just unheard.
            int candidates = 0;
            for (int i = 0; i < count; i++)
            {
                ref var e = ref emitters[i];
                if (!e.Live) continue;
                float length = lengths[e.Clip];
                if (!e.Paused) e.Phase += dt * e.Speed;
                if (e.Phase >= length) e.Phase %= length;
                e.Chosen = false;
                if (!e.Released && !e.Paused && e.Volume >= MinAudible && holders[e.Clip].Length > 0) order[candidates++] = i;
            }
            // Rank (insertion sort: a few dozen emitters, nothing allocated) and choose.
            for (int a = 1; a < candidates; a++)
            {
                int x = order[a], b = a - 1;
                while (b >= 0 && Before(x, order[b])) { order[b + 1] = order[b]; b--; }
                order[b + 1] = x;
            }
            Array.Clear(chosenPerClip, 0, clipCount);
            int chosen = 0, wanting = 0;
            for (int k = 0; k < candidates; k++)
            {
                ref var e = ref emitters[order[k]];
                if (chosen < MaxReal && chosenPerClip[e.Clip] < holders[e.Clip].Length)
                {
                    e.Chosen = true;
                    chosen++;
                    chosenPerClip[e.Clip]++;
                }
                else wanting++;
            }
            // Losers fade out and give their voices back; winners take free voices (one held by a fading loser frees soon).
            int real = 0;
            for (int i = 0; i < count; i++)
            {
                ref var e = ref emitters[i];
                if (!e.Live || e.Voice < 0 || e.Chosen) continue;
                e.Fade -= FadeOut > 0 ? dt / FadeOut : 1;
                if (e.Fade <= 0)
                {
                    bool lost = !e.Released && !e.Paused && e.Volume >= MinAudible;
                    Unvoice(i);
                    if (lost) Demotions++;
                    if (e.Released) Free(i);
                    continue;
                }
                voices.Set(e.Clip, e.Voice, e.Volume * e.Fade, e.Speed, e.Pan);
                real++;
            }
            for (int k = 0; k < candidates; k++)
            {
                int i = order[k];
                ref var e = ref emitters[i];
                if (!e.Chosen) continue;
                if (e.Voice < 0)
                {
                    int voice = Array.IndexOf(holders[e.Clip], -1);
                    if (voice < 0) { wanting++; continue; }
                    holders[e.Clip][voice] = i;
                    e.Voice = voice;
                    Promotions++;
                    e.Fade = FadeIn > 0 ? Math.Min(1, dt / FadeIn) : 1;
                    // (a voice keeps the last emitter's shape: a plain one says so only where any was shaped)
                    if (e.Reshape || shapes) { voices.Shape(e.Clip, voice, e.Cutoff, e.Room); e.Reshape = false; shapes = true; }
                    voices.Start(e.Clip, voice, e.Phase, e.Volume * e.Fade, e.Speed, e.Pan);
                }
                else
                {
                    e.Fade = FadeIn > 0 ? Math.Min(1, e.Fade + dt / FadeIn) : 1;
                    if (e.Reshape) { voices.Shape(e.Clip, e.Voice, e.Cutoff, e.Room); e.Reshape = false; shapes = true; }
                    voices.Set(e.Clip, e.Voice, e.Volume * e.Fade, e.Speed, e.Pan);
                }
                real++;
            }
            Real = real;
            Virtual = wanting;
        }

        /// <summary>Whether emitter <paramref name="x"/> ranks before <paramref name="y"/>.</summary>
        private bool Before(int x, int y)
        {
            ref var a = ref emitters[x];
            ref var b = ref emitters[y];
            if (a.Priority != b.Priority) return a.Priority < b.Priority;
            float va = a.Voice >= 0 ? a.Volume * Hysteresis : a.Volume, vb = b.Voice >= 0 ? b.Volume * Hysteresis : b.Volume;
            return va > vb;
        }

        private bool Owns(in LoopEmitter emitter) =>
            emitter.IsValid && (uint)emitter.Index < (uint)count && emitters[emitter.Index].Live && emitters[emitter.Index].Generation == emitter.Generation;

        private void Unvoice(int index)
        {
            ref var e = ref emitters[index];
            voices.Stop(e.Clip, e.Voice);
            holders[e.Clip][e.Voice] = -1;
            e.Voice = -1;
            e.Fade = 0;
        }

        private void Free(int index)
        {
            emitters[index].Live = false;
            emitters[index].Generation = 0;
            Live--;
        }
    }
}
