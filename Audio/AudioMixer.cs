using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CodexEngine.Audio
{
    /// <summary>
    /// A group of sounds that are turned down, muted, muffled or paused as one: music, voices, the world. What it does goes
    /// for every bus under it. Set it at any time; <see cref="AudioMixer.Update"/> works out what is heard.
    /// </summary>
    public sealed class AudioBus
    {
        public string Name { get; }
        public AudioBus Parent { get; }
        internal readonly int Index;
        internal AudioBus(string name, AudioBus parent, int index) { Name = name; Parent = parent; Index = index; }

        /// <summary>As the game's author set it, 0 and up.</summary>
        public float Volume { get; set; } = 1;
        /// <summary>The player's slider, 0 to 1, and switch: what <see cref="AudioMixer.SaveUser()"/> keeps.</summary>
        public float UserVolume { get; set; } = 1;
        public bool UserMute { get; set; }
        /// <summary>For finding out what sounds: silent, or the only one that is not (with others that have it).</summary>
        public bool Mute { get; set; }
        public bool Solo { get; set; }
        /// <summary>Highs above this many Hz are cut.</summary>
        public float LowPass { get; set; } = Open;
        /// <summary>Its sounds stop where they are and go on from there. A pause of everything at once: <see cref="AudioOutput.Paused"/>.</summary>
        public bool Paused { get; set; }
        /// <summary>Whether its sounds are in the room the listener is in; not for music or a menu.</summary>
        public bool Reverb { get; set; } = true;

        /// <summary>A <see cref="LowPass"/> that cuts nothing.</summary>
        public const float Open = 22000;

        // ---- worked out by the mixer's last Update, everything above it included
        /// <summary>What a sound's volume is multiplied by.</summary>
        public float Gain { get; internal set; } = 1;
        public float Cutoff { get; internal set; } = Open;
        public bool IsPaused { get; internal set; }
        public bool HasReverb { get; internal set; } = true;
        /// <summary>The loudest sound on it or under it in the last frame, 0 to 1.</summary>
        public float Level { get; internal set; }

        internal float Heard, Ducked = 1, SnapGain = 1, SnapCut = Open, FromGain = 1, FromCut = Open, ToGain = 1, ToCut = Open;

        /// <summary>Whoever plays a sound on it says so each frame, with the volume before the bus's own: what ducks others.</summary>
        public void Sounding(float level) { if (level > Heard) Heard = level; }

        /// <summary>It is <paramref name="other"/> or under it.</summary>
        public bool IsUnder(AudioBus other) { for (var b = this; b != null; b = b.Parent) if (b == other) return true; return false; }
    }

    /// <summary>One bus made quieter while another sounds: music under speech.</summary>
    public sealed class AudioDuck
    {
        public AudioBus Bus { get; init; }
        public AudioBus By { get; init; }
        /// <summary>What is left of its volume.</summary>
        public float To { get; init; } = .35f;
        /// <summary>The other's level from which on it counts.</summary>
        public float Threshold { get; init; } = .02f;
        /// <summary>Seconds to go down, to wait once the other is silent, and to come back.</summary>
        public float Attack { get; init; } = .15f;
        public float Hold { get; init; } = .3f;
        public float Release { get; init; } = .8f;
        internal float Left, Gain = 1;
    }

    /// <summary>
    /// The buses of a game, from a JSON file (Docs/InputPhysicsAudio.md has its form) or made in code: a tree under one master,
    /// ducks, and snapshots: named settings of several buses to fade to (a menu, under water, the round's end). It knows no
    /// sound device. <see cref="Update"/> it once a frame, before what plays on it.
    /// </summary>
    public sealed class AudioMixer
    {
        readonly record struct Setting(AudioBus Bus, float Gain, float Cut);
        readonly List<AudioBus> buses = new List<AudioBus>();
        readonly List<AudioDuck> ducks = new List<AudioDuck>();
        readonly Dictionary<string, Setting[]> snapshots = new Dictionary<string, Setting[]>(StringComparer.Ordinal);
        float fade, faded;

        public AudioBus Master { get; }
        /// <summary>Every bus, a parent before what is under it.</summary>
        public IReadOnlyList<AudioBus> Buses => buses;
        public IReadOnlyList<AudioDuck> Ducks => ducks;
        /// <summary>The snapshot that is on or faded to; null for none.</summary>
        public string Snapshot { get; private set; }

        public AudioMixer(string master = "Master") { Master = new AudioBus(master, null, 0); buses.Add(Master); }

        public AudioBus Add(string name, AudioBus under = null)
        {
            if (Find(name) != null) throw new ArgumentException($"There is a bus {name} already.");
            var bus = new AudioBus(name, under ?? Master, buses.Count);
            buses.Add(bus);
            return bus;
        }

        public void Add(AudioDuck duck)
        {
            if (duck.Bus == null || duck.By == null || duck.By.IsUnder(duck.Bus)) throw new ArgumentException("A duck needs two buses, and none makes way for itself.");
            ducks.Add(duck);
        }

        /// <summary>A named set of volumes (times the buses' own) and low-passes. Buses it does not name are as ever.</summary>
        public void AddSnapshot(string name, params (AudioBus Bus, float Volume, float LowPass)[] settings) =>
            snapshots[name] = Array.ConvertAll(settings, s => new Setting(s.Bus, s.Volume, Math.Max(20, s.LowPass)));

        public AudioBus Find(string name)
        {
            foreach (var b in buses) if (string.Equals(b.Name, name, StringComparison.Ordinal)) return b;
            return null;
        }

        /// <summary>The bus of a name, or the master for an unknown one: a wrong name is heard rather than lost.</summary>
        public AudioBus FindOrMaster(string name) => Find(name) ?? Master;

        /// <summary>Goes over to a snapshot in some seconds, from wherever the last fade has got to; null goes back to none.</summary>
        public void FadeTo(string snapshot, float seconds)
        {
            Setting[] to = null;
            if (snapshot != null && !snapshots.TryGetValue(snapshot, out to)) throw new KeyNotFoundException($"There is no snapshot {snapshot}.");
            Snapshot = snapshot;
            foreach (var b in buses) { b.FromGain = b.SnapGain; b.FromCut = b.SnapCut; b.ToGain = 1; b.ToCut = AudioBus.Open; }
            if (to != null) foreach (var s in to) { s.Bus.ToGain = s.Gain; s.Bus.ToCut = s.Cut; }
            fade = Math.Max(0, seconds);
            faded = 0;
            if (fade == 0) foreach (var b in buses) { b.SnapGain = b.ToGain; b.SnapCut = b.ToCut; }
        }

        /// <summary>Works out what every bus lets through. Allocates nothing.</summary>
        public void Update(float dt)
        {
            dt = Math.Max(0, dt);
            for (int i = buses.Count - 1; i >= 0; i--)
            {
                var b = buses[i];
                b.Level = Math.Min(1, b.Heard);
                b.Heard = 0;
                if (b.Parent != null && b.Level > b.Parent.Heard) b.Parent.Heard = b.Level;
            }
            if (fade > 0)
            {
                faded += dt;
                float t = Math.Min(1, faded / fade);
                foreach (var b in buses)
                {
                    b.SnapGain = b.FromGain + (b.ToGain - b.FromGain) * t;
                    // (an ear hears frequencies by their ratios)
                    b.SnapCut = b.FromCut * MathF.Pow(b.ToCut / b.FromCut, t);
                }
                if (t >= 1) fade = 0;
            }
            foreach (var b in buses) b.Ducked = 1;
            foreach (var d in ducks)
            {
                if (d.By.Level >= d.Threshold) d.Left = d.Hold; else d.Left -= dt;
                bool down = d.Left > 0 || d.By.Level >= d.Threshold;
                float step = (1 - d.To) * dt / Math.Max(1e-4f, down ? d.Attack : d.Release);
                d.Gain = down ? Math.Max(Math.Min(d.Gain, 1) - step, d.To) : Math.Min(1, d.Gain + step);
                d.Bus.Ducked = Math.Min(d.Bus.Ducked, d.Gain);
            }
            bool solo = false;
            foreach (var b in buses) solo |= b.Solo;
            foreach (var b in buses)
            {
                float own = b.Mute || b.UserMute ? 0 : Math.Max(0, b.Volume) * Math.Clamp(b.UserVolume, 0, 1) * b.SnapGain * b.Ducked;
                if (solo && !HeardAlone(b)) own = 0;
                float cut = Math.Clamp(Math.Min(b.LowPass, b.SnapCut), 20, AudioBus.Open);
                b.Gain = b.Parent == null ? own : own * b.Parent.Gain;
                b.Cutoff = b.Parent == null ? cut : Math.Min(cut, b.Parent.Cutoff);
                b.IsPaused = b.Paused || b.Parent != null && b.Parent.IsPaused;
                b.HasReverb = b.Reverb && (b.Parent == null || b.Parent.HasReverb);
            }
        }

        // A solo bus is heard with all that is under it, through all that is above it.
        bool HeardAlone(AudioBus bus)
        {
            foreach (var b in buses) if (b.Solo && (bus.IsUnder(b) || b.IsUnder(bus))) return true;
            return false;
        }

        // ---------------------------------------------------------------- the file

        static readonly JsonDocumentOptions Loose = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

        public static AudioMixer Load(string path)
        {
            try { return Parse(File.ReadAllText(path)); }
            catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException) { throw new FormatException($"{path}: {e.Message}", e); }
        }

        public static AudioMixer Parse(string json)
        {
            var root = JsonNode.Parse(json, documentOptions: Loose) as JsonObject ?? throw new FormatException("It is not an object.");
            if (root["buses"] is not JsonObject { Count: 1 } top) throw new FormatException("\"buses\" has one bus, the master, with the others under it.");
            AudioMixer mixer = null;
            foreach (var (name, value) in top) { mixer = new AudioMixer(name); mixer.Read(mixer.Master, value as JsonObject); }
            if (root["ducks"] is JsonArray ducks)
                foreach (var d in ducks)
                    mixer.Add(new AudioDuck
                    {
                        Bus = mixer.Need((string)d["bus"]), By = mixer.Need((string)d["by"]), To = (float?)d["to"] ?? .35f, Threshold = (float?)d["threshold"] ?? .02f,
                        Attack = (float?)d["attack"] ?? .15f, Hold = (float?)d["hold"] ?? .3f, Release = (float?)d["release"] ?? .8f
                    });
            if (root["snapshots"] is JsonObject snapshots)
                foreach (var (name, value) in snapshots)
                {
                    var settings = new List<(AudioBus, float, float)>();
                    foreach (var (bus, s) in value.AsObject())
                        settings.Add(s is JsonObject o ? (mixer.Need(bus), (float?)o["volume"] ?? 1, (float?)o["lowPass"] ?? AudioBus.Open) : (mixer.Need(bus), (float)s, AudioBus.Open));
                    mixer.AddSnapshot(name, settings.ToArray());
                }
            return mixer;
        }

        AudioBus Need(string name) => Find(name) ?? throw new FormatException($"There is no bus \"{name}\".");

        void Read(AudioBus bus, JsonObject from)
        {
            if (from == null) return;
            foreach (var (key, value) in from)
                switch (key)
                {
                    case "volume": bus.Volume = (float)value; break;
                    case "lowPass": bus.LowPass = (float)value; break;
                    case "reverb": bus.Reverb = (bool)value; break;
                    case "buses": foreach (var (name, child) in value.AsObject()) Read(Add(name, bus), child as JsonObject); break;
                    default: throw new FormatException($"{bus.Name}: a bus has no \"{key}\".");
                }
        }

        // ---------------------------------------------------------------- the player's volumes

        /// <summary>The player's volumes that are not as they were at first, for the game's settings file.</summary>
        public JsonObject SaveUser()
        {
            var all = new JsonObject();
            foreach (var b in buses)
            {
                if (b.UserVolume == 1 && !b.UserMute) continue;
                var one = new JsonObject { ["volume"] = b.UserVolume };
                if (b.UserMute) one["mute"] = true;
                all[b.Name] = one;
            }
            return all;
        }

        /// <summary>Takes a player's volumes back; buses the game no longer has are passed over.</summary>
        public void LoadUser(JsonObject from)
        {
            foreach (var b in buses)
            {
                var one = from?[b.Name] as JsonObject;
                b.UserVolume = Math.Clamp((float?)one?["volume"] ?? 1, 0, 1);
                b.UserMute = (bool?)one?["mute"] ?? false;
            }
        }
    }
}
