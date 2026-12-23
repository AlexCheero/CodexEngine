using CodexECS;
using CodexEngine.Accessibility;
using CodexEngine.Cameras;
using CodexEngine.Runtime.Entities;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

namespace CodexEngine.Timelines;

/// <summary>
/// One playing of a <see cref="TimelineAsset"/> in a world: what its targets are, and what they were before, so that
/// <see cref="End"/> can put it back. <see cref="TimelineSystem"/> keeps one for each player; a tool that shows a moment uses
/// one itself (<see cref="Begin"/>, <see cref="Evaluate"/>, <see cref="End"/>). Values depend on the time alone, not on how
/// it was reached. Nothing is allocated while it plays; beginning may, for the names it looks up.
/// </summary>
public sealed class TimelineRun
{
    /// <summary>What a track's target had before.</summary>
    struct Saved
    {
        public FieldValue Value;
        public LocalTransform Place;
        /// <summary>Where it stood, for one without a <see cref="LocalTransform"/> that did.</summary>
        public WorldTransform World;
        public float FieldOfView;
        public bool Had, Stood;
        public object Component;
    }

    EcsWorld world;
    TimelineLibrary library;
    Entity player, rig;
    bool pictureOnly;
    /// <summary>What each track acts on; and for each clip the camera of a shot, or the entity that stands for a sound or a line while it lasts.</summary>
    Entity[] targets = [], clips = [];
    Saved[] saved = [];

    public TimelineAsset Asset { get; private set; }
    public Entity Player => player;

    /// <summary>
    /// Finds the targets and notes what they hold. With <paramref name="pictureOnly"/> it only ever writes fields, places
    /// and components of the targets: no sounds, signals, subtitles, animations or camera (<see cref="TryShot"/> tells
    /// that). <paramref name="library"/>: for animator parameters and messages; may be null.
    /// </summary>
    public void Begin(EcsWorld world, int player, TimelineAsset asset, TimelineLibrary library = null, bool pictureOnly = false)
    {
        this.world = world; this.library = library; this.pictureOnly = pictureOnly;
        this.player = world.GetById(player);
        Asset = asset;
        rig = default;
        int tracks = asset.Tracks.Count;
        if (targets.Length < tracks) { targets = new Entity[Math.Max(8, tracks * 2)]; saved = new Saved[targets.Length]; }
        if (clips.Length < asset.ClipCount) clips = new Entity[Math.Max(16, asset.ClipCount * 2)];
        Array.Clear(clips);
        for (int i = 0; i < tracks; i++)
        {
            var track = asset.Tracks[i];
            saved[i] = default;
            targets[i] = default;
            if (track.Muted) continue;
            if (track.Kind == TimelineTrackKind.Shots)
            {
                for (int c = 0; c < track.Clips.Count; c++)
                    if (track.Clips[c].Name.Length > 0) clips[track.FirstClip + c] = Find(track.Clips[c].Name, camera: true);
                continue;
            }
            targets[i] = Find(track.Target, camera: false);
            if (world.IsEntityValid(targets[i])) Save(track, targets[i].GetId(), ref saved[i]);
        }
    }

    Entity Find(string name, bool camera)
    {
        int id = Timeline.Find(world, player.GetId(), name);
        if (id != 0 && (!camera || world.Have<Camera>(id))) return world.GetById(id);
        library?.Say?.Invoke($"timeline: no {(camera ? "camera" : "entity")} {name}");
        return default;
    }

    void Save(TimelineTrack track, int id, ref Saved to)
    {
        switch (track.Kind)
        {
            case TimelineTrackKind.Transform:
                to.Had = world.Have<LocalTransform>(id);
                if (to.Had) to.Place = world.Get<LocalTransform>(id);
                // (one placed in the world only: the channels it has no keys for leave it there)
                else if (to.Stood = world.Have<WorldTransform>(id))
                {
                    to.World = world.Get<WorldTransform>(id);
                    to.Place = Transforms.Relative(world, world.ParentOf(id), in to.World);
                }
                else to.Place = new LocalTransform { Rotation = Quaternion.Identity, Scale = 1 };
                if (world.Have<Camera>(id)) to.FieldOfView = world.Get<Camera>(id).FieldOfView;
                break;
            case TimelineTrackKind.Field:
                if (track.Bound == null) break;
                to.Had = track.Bound.Have(world, id);
                if (to.Had) track.Bound.Read(world, id, out to.Value);
                else library?.Say?.Invoke($"timeline: {track.Target} has no {track.Bound.Component.Name}");
                break;
            case TimelineTrackKind.Active:
                if (track.BoundComponent == null) break;
                to.Had = track.BoundComponent.Have(world, id);
                if (to.Had) to.Component = track.BoundComponent.Get(world, id);
                break;
        }
    }

    /// <summary>Makes everything what it is at a time.</summary>
    /// <param name="playing">Whether sounds go on or are held.</param>
    /// <param name="speed">The player's pace, for the sounds.</param>
    public void Evaluate(double time, bool playing = true, float speed = 1)
    {
        for (int i = 0; i < Asset.Tracks.Count; i++)
        {
            var track = Asset.Tracks[i];
            if (track.Muted) continue;
            if (track.Kind == TimelineTrackKind.Shots) { if (!pictureOnly) Shoot(track, time); continue; }
            // (a target that died meanwhile: the rest goes on)
            if (!world.IsEntityValid(targets[i])) { if (!pictureOnly && clips.Length > 0) Silence(track); continue; }
            int id = targets[i].GetId();
            switch (track.Kind)
            {
                case TimelineTrackKind.Transform: Place(track, id, time, in saved[i]); break;
                case TimelineTrackKind.Field:
                    if (track.Bound == null || track.Keys.Count == 0 || !track.Bound.Have(world, id)) break;
                    TimelineCurves.Sample(track.Keys, time, track.Bound, out var value);
                    track.Bound.Write(world, id, in value);
                    break;
                case TimelineTrackKind.Active: Activate(track, id, time, in saved[i]); break;
                case TimelineTrackKind.Animation: if (!pictureOnly) Animate(track, id, time); break;
                case TimelineTrackKind.Parameter:
                    if (!pictureOnly && track.Keys.Count > 0) library?.Parameter?.Invoke(world, id, track.FieldSymbol, TimelineCurves.Sample(track.Keys, time).X);
                    break;
                case TimelineTrackKind.Sound: if (!pictureOnly) Sound(track, targets[i], time, playing, speed); break;
                case TimelineTrackKind.Subtitle: if (!pictureOnly) Speak(track, targets[i], time); break;
            }
        }
    }

    void Place(TimelineTrack track, int id, double time, in Saved was)
    {
        if (track.Moves)
        {
            // From the place before, never from what was written last tick: a channel without keys does not drift.
            var place = was.Place;
            if (track.Position.Count > 0) { var p = TimelineCurves.Sample(track.Position, time); place.Position = new Vector3(p.X, p.Y, p.Z); }
            if (track.Rotation.Count > 0) place.Rotation = TimelineCurves.SampleRotation(track.Rotation, time);
            if (track.Scale.Count > 0) place.Scale = TimelineCurves.Sample(track.Scale, time).X;
            Put(id, in place);
        }
        if (track.FieldOfView.Count > 0 && world.Have<Camera>(id)) world.Get<Camera>(id).FieldOfView = TimelineCurves.Sample(track.FieldOfView, time).X;
    }

    void Put(int id, in LocalTransform place)
    {
        if (world.Have<LocalTransform>(id))
        {
            // (one that stands still does not have its tree worked out each tick)
            ref readonly var now = ref world.Get<LocalTransform>(id);
            if (now.Position == place.Position && now.Rotation == place.Rotation && now.Scale == place.Scale) return;
        }
        Transforms.Set(world, id, in place);
    }

    void Activate(TimelineTrack track, int id, double time, in Saved was)
    {
        if (track.BoundComponent is not { } type) return;
        bool within = false;
        foreach (var clip in track.Clips) if (clip.Covers(time)) { within = true; break; }
        if (within == track.Absent) type.Remove(world, id);
        else if (!type.Have(world, id)) { if (was.Component != null) type.Set(world, id, was.Component); else type.Ensure(world, id); }
    }

    void Animate(TimelineTrack track, int id, double time)
    {
        // The clip begun last, and the one before it while it still goes: the two are blended over what they share.
        TimelineClip clip = null, before = null;
        foreach (var c in track.Clips) if (c.Covers(time)) { before = clip; clip = c; }
        if (clip == null) { world.TryRemove<TimelineAnimation>(id); return; }
        ref var to = ref world.GetOrAddComponent<TimelineAnimation>(id);
        to = new TimelineAnimation { Clip = clip.NameSymbol, Time = TimeIn(clip, time), Loop = clip.Loop, Blend = 1, Weight = clip.Value * Fade(clip, time, before == null) };
        if (before == null) return;
        to.From = before.NameSymbol; to.FromTime = TimeIn(before, time); to.FromLoop = before.Loop;
        to.Blend = Easings.Apply(clip.Easing, Share(time - clip.At, Math.Min(before.End, clip.End) - clip.At));
    }

    static float TimeIn(TimelineClip clip, double time) => (float)(clip.Offset + (time - clip.At) * clip.Speed);
    static float Share(double passed, float of) => of <= 0 ? 1 : (float)Math.Clamp(passed / of, 0, 1);
    static float Fade(TimelineClip clip, double time, bool comesIn = true)
    {
        float weight = 1;
        if (comesIn && clip.BlendIn > 0) weight = Easings.Apply(clip.Easing, Share(time - clip.At, clip.BlendIn));
        if (clip.BlendOut > 0 && clip.Length > 0) weight = Math.Min(weight, Easings.Apply(clip.Easing, Share(clip.End - time, clip.BlendOut)));
        return weight;
    }

    // ---------------------------------------------------------------- what lasts as long as its clip
    void Sound(TimelineTrack track, Entity target, double time, bool playing, float speed)
    {
        for (int c = 0; c < track.Clips.Count; c++)
        {
            var clip = track.Clips[c];
            // (one without a length lasts as long as the sound does, or the timeline)
            if (!Lasting<TimelineSound>(track.FirstClip + c, clip.Length > 0 ? clip.Covers(time) : time >= clip.At, out int id)) continue;
            world.Get<TimelineSound>(id) = new TimelineSound
            {
                Player = player, Target = target, Cue = clip.NameSymbol, Time = TimeIn(clip, time), Volume = clip.Value * Fade(clip, time),
                Speed = clip.Speed * speed, Playing = playing, Loop = clip.Loop,
            };
        }
    }

    void Speak(TimelineTrack track, Entity target, double time)
    {
        for (int c = 0; c < track.Clips.Count; c++)
        {
            var clip = track.Clips[c];
            if (!Lasting<Subtitle>(track.FirstClip + c, clip.Covers(time), out int id)) continue;
            world.Get<Subtitle>(id) = new Subtitle { Text = clip.NameSymbol, Speaker = clip.SpeakerSymbol, Length = clip.Length, Time = (float)(time - clip.At), Source = target };
        }
    }

    /// <summary>The entity that stands for a clip while it is on: made when it begins, deleted when it ends. False: it is off.</summary>
    bool Lasting<T>(int clip, bool on, out int id) where T : struct, IComponent
    {
        ref var entity = ref clips[clip];
        bool there = world.IsEntityValid(entity);
        id = entity.GetId();
        if (on == there) return on;
        if (!on) { world.Delete(id); entity = default; return false; }
        id = world.Create();
        world.Add<T>(id);
        entity = world.GetById(id);
        return true;
    }

    /// <summary>Deletes what stands for a track's sounds and lines.</summary>
    void Silence(TimelineTrack track)
    {
        if (track.Kind is not (TimelineTrackKind.Sound or TimelineTrackKind.Subtitle)) return;
        for (int c = track.FirstClip; c < track.FirstClip + track.Clips.Count; c++)
        {
            if (world.IsEntityValid(clips[c])) world.Delete(clips[c].GetId());
            clips[c] = default;
        }
    }

    /// <summary>Makes the signals of [<paramref name="from"/>, <paramref name="to"/>), with <paramref name="withEnd"/> the one at <paramref name="to"/> too.</summary>
    public void Signal(double from, double to, bool withEnd = false)
    {
        if (pictureOnly) return;
        for (int i = 0; i < Asset.Tracks.Count; i++)
        {
            var track = Asset.Tracks[i];
            if (track.Kind != TimelineTrackKind.Signal || track.Muted) continue;
            foreach (var clip in track.Clips)
            {
                if (clip.At < from || clip.At > to || clip.At == to && !withEnd) continue;
                int id = world.Create();
                world.Add(id, new TimelineSignal { Player = player, Target = world.IsEntityValid(targets[i]) ? targets[i] : default, Name = clip.NameSymbol, Value = clip.Value });
            }
        }
    }

    // ---------------------------------------------------------------- the camera
    /// <summary>
    /// What is seen at a time: from <paramref name="from"/> to <paramref name="to"/>, <paramref name="blend"/> of the way. A
    /// null one is the game's own camera. False: no shot is on.
    /// </summary>
    public bool TryShot(double time, out Entity from, out Entity to, out float blend, out int priority)
    {
        foreach (var track in Asset.Tracks)
            if (track.Kind == TimelineTrackKind.Shots && !track.Muted && ShotOf(track, time, out from, out to, out blend)) { priority = track.Priority; return true; }
        from = to = default; blend = 1; priority = 0;
        return false;
    }

    /// <summary>The same as one camera, for a tool that draws the moment itself. An end that is the game's own camera is left out: the other is seen alone.</summary>
    public bool TryView(double time, out Camera camera, out WorldTransform at)
    {
        camera = default; at = default;
        if (!TryShot(time, out var from, out var to, out float blend, out _)) return false;
        if (to.IsNull()) { to = from; blend = 1; }
        if (to.IsNull()) return false;
        int id = to.GetId();
        if (blend < 1 && !from.IsNull())
            Timeline.Blend(in world.Get<Camera>(from.GetId()), in world.Get<WorldTransform>(from.GetId()), in world.Get<Camera>(id), in world.Get<WorldTransform>(id), blend, out camera, out at);
        else (camera, at) = (world.Get<Camera>(id), world.Get<WorldTransform>(id));
        return true;
    }

    bool ShotOf(TimelineTrack track, double time, out Entity from, out Entity to, out float blend)
    {
        from = to = default; blend = 1;
        int last = -1;
        for (int c = 0; c < track.Clips.Count && track.Clips[c].At <= time; c++) last = c;
        if (last < 0) return false;
        var clip = track.Clips[last];
        if (clip.Length > 0 && !clip.Covers(time)) return false;
        to = CameraOf(track.FirstClip + last);
        if (clip.BlendIn > 0) blend = Easings.Apply(clip.Easing, Share(time - clip.At, clip.BlendIn));
        if (blend >= 1 || last == 0) return true;
        // (one that had ended before this began was followed by the game's camera)
        var before = track.Clips[last - 1];
        if (before.Length <= 0 || before.End >= clip.At) from = CameraOf(track.FirstClip + last - 1);
        return true;
    }

    Entity CameraOf(int clip) => world.IsEntityValid(clips[clip]) && world.Have<Camera>(clips[clip].GetId()) ? clips[clip] : default;

    void Shoot(TimelineTrack track, double time)
    {
        // (the first of several tracks that has a shot on is the one seen)
        if (!TryShot(time, out var from, out var to, out float blend, out int priority) || to.IsNull() && (blend >= 1 || from.IsNull()))
        {
            if (world.IsEntityValid(rig)) world.Delete(rig.GetId());
            rig = default;
            return;
        }
        if (!world.IsEntityValid(rig))
        {
            int id = world.Create();
            world.Add<Camera>(id); world.Add<WorldTransform>(id); world.Add<TimelineCamera>(id); world.Add<ActiveCamera>(id);
            rig = world.GetById(id);
        }
        world.Get<TimelineCamera>(rig.GetId()) = new TimelineCamera { From = from, To = to, Blend = blend, Priority = priority };
    }

    // ---------------------------------------------------------------- the end
    /// <summary>Ends it: what it made is deleted and, with <paramref name="restore"/>, what it drove is as it was before.</summary>
    public void End(bool restore = true)
    {
        if (Asset == null) return;
        // (last to first: of two tracks on one thing the first knew it untouched)
        for (int i = Asset.Tracks.Count - 1; i >= 0; i--)
        {
            var track = Asset.Tracks[i];
            if (track.Muted) continue;
            Silence(track);
            if (world.IsEntityValid(targets[i])) Finish(track, targets[i].GetId(), in saved[i], restore);
            saved[i].Component = null;
        }
        if (world.IsEntityValid(rig)) world.Delete(rig.GetId());
        world = null; Asset = null; library = null;
    }

    void Finish(TimelineTrack track, int id, in Saved was, bool restore)
    {
        if (track.Kind == TimelineTrackKind.Animation) { if (!pictureOnly) world.TryRemove<TimelineAnimation>(id); return; }
        if (!restore) return;
        switch (track.Kind)
        {
            case TimelineTrackKind.Transform:
                if (track.Moves && world.Have<LocalTransform>(id))
                {
                    if (was.Had) Put(id, in was.Place);
                    else
                    {
                        // (it stood in the world only: there again, to the bit)
                        world.Remove<LocalTransform>(id);
                        if (was.Stood) { world.Get<WorldTransform>(id) = was.World; Transforms.Touch(world, id); Transforms.UpdateBelow(world, id); }
                    }
                }
                if (track.FieldOfView.Count > 0 && world.Have<Camera>(id)) world.Get<Camera>(id).FieldOfView = was.FieldOfView;
                break;
            case TimelineTrackKind.Field:
                if (track.Bound != null && was.Had && track.Bound.Have(world, id)) track.Bound.Write(world, id, in was.Value);
                break;
            case TimelineTrackKind.Active:
                if (track.BoundComponent == null) break;
                if (!was.Had) track.BoundComponent.Remove(world, id);
                else if (!track.BoundComponent.Have(world, id)) track.BoundComponent.Set(world, id, was.Component);
                break;
        }
    }
}
