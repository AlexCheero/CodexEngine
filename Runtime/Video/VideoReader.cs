namespace CodexEngine.Video;

/// <summary>
/// Decodes a film ahead of time on a thread of its own: a few pictures and up to a second of sound wait here for whoever shows
/// them (<c>VideoPlayer</c> in Rendering). Its time goes on from where it was begun or sought to, through every round of a loop, so one
/// clock serves pictures and sound; what sound the film lacks is filled with silence. Once it is open nothing is allocated.
/// </summary>
public sealed class VideoReader : IDisposable
{
    const int Pictures = 4;

    sealed class Slot { public byte[] Y, Cb, Cr; public double Time, FilmTime; }

    readonly MpegFile file;
    readonly object sync = new();
    readonly Slot[] slots = new Slot[Pictures];
    readonly short[] ring;
    readonly Thread thread;
    // ---- shared, under the lock
    int firstPicture, pictureCount, firstSound, soundCount, epoch;
    double seek = -1;
    bool disposed, over, loop;
    Exception failed;
    // ---- the worker's
    /// <summary>The time at which this round of the film began.</summary>
    double round;
    double origin, picturesTo, roundEnd;
    long soundWritten;
    bool picturesOver, soundOver;

    public int Width => file.Width;
    public int Height => file.Height;
    public int StoredWidth => file.StoredWidth;
    public int StoredHeight => file.StoredHeight;
    public double FrameRate => file.FrameRate;
    public float PixelAspect => file.PixelAspect;
    public double Duration => file.Duration;
    public bool HasSound => file.HasSound;
    public int SampleRate => file.SampleRate;

    /// <summary>Goes on from the beginning at the end, without a gap. Takes effect when the end is read, up to a second before it is seen.</summary>
    public bool Loop { get { lock (sync) return loop; } set { lock (sync) { loop = value; Monitor.Pulse(sync); } } }
    /// <summary>All was read: after what waits here nothing more comes.</summary>
    public bool Over { get { lock (sync) return over; } }
    /// <summary>What went wrong while reading, or null; it is over then.</summary>
    public Exception Failed { get { lock (sync) return failed; } }
    /// <summary>Pictures that wait here.</summary>
    public int Waiting { get { lock (sync) return pictureCount; } }

    /// <summary>Owns the film from here on.</summary>
    public VideoReader(MpegFile file)
    {
        this.file = file;
        int luma = file.StoredWidth * file.StoredHeight;
        for (int i = 0; i < Pictures; i++) slots[i] = new Slot { Y = new byte[luma], Cb = new byte[luma / 4], Cr = new byte[luma / 4] };
        ring = new short[Math.Max(file.SampleRate, MpegFile.SoundFrames * 2) * 2];
        thread = new Thread(Work) { IsBackground = true, Name = "Video" };
        thread.Start();
    }

    /// <summary>The next picture: when it is to be seen, and where in the film it is. It stays until <see cref="Drop"/>.</summary>
    public bool Peek(out double time, out double filmTime)
    {
        lock (sync)
        {
            if (pictureCount == 0) { time = filmTime = 0; return false; }
            time = slots[firstPicture].Time; filmTime = slots[firstPicture].FilmTime;
            return true;
        }
    }

    /// <summary>The planes of the next picture (<see cref="MpegFile.Picture"/>).</summary>
    public void Planes(out byte[] y, out byte[] cb, out byte[] cr) { var s = slots[firstPicture]; (y, cb, cr) = (s.Y, s.Cb, s.Cr); }

    /// <summary>Done with the next picture.</summary>
    public void Drop()
    {
        lock (sync)
        {
            if (pictureCount == 0) return;
            firstPicture = (firstPicture + 1) % Pictures; pictureCount--;
            Monitor.Pulse(sync);
        }
    }

    /// <summary>Takes sound, left and right in turn, and returns how many samples of each.</summary>
    public int TakeSound(Span<short> into)
    {
        lock (sync)
        {
            int count = Math.Min(into.Length / 2, soundCount), size = ring.Length / 2, one = Math.Min(count, size - firstSound);
            ring.AsSpan(firstSound * 2, one * 2).CopyTo(into);
            ring.AsSpan(0, (count - one) * 2).CopyTo(into[(one * 2)..]);
            firstSound = (firstSound + count) % size; soundCount -= count;
            if (count > 0) Monitor.Pulse(sync);
            return count;
        }
    }

    /// <summary>Goes to a second of the film and throws away what waits here. Time goes on from that second.</summary>
    public void Seek(double seconds)
    {
        lock (sync)
        {
            seek = Math.Max(0, seconds);
            epoch++;
            pictureCount = soundCount = 0; over = false; failed = null;
            Monitor.Pulse(sync);
        }
    }

    public void Dispose()
    {
        lock (sync) { if (disposed) return; disposed = true; Monitor.Pulse(sync); }
        thread.Join();
        file.Dispose();
    }

    // ---------------------------------------------------------------- the worker
    double SoundTo => origin + soundWritten / (double)file.SampleRate;
    /// <summary>How far sound is wanted: a little ahead of the pictures, and to the end of a round exactly.</summary>
    double SoundGoal => picturesOver ? roundEnd : soundOver ? picturesTo : Math.Min(picturesTo + .5, file.Duration > 0 ? round + file.Duration : double.PositiveInfinity);
    bool WantsSound => file.HasSound && SoundTo + .5 / file.SampleRate < SoundGoal && ring.Length / 2 - soundCount >= MpegFile.SoundFrames;
    bool WantsPicture => !picturesOver && pictureCount < Pictures;
    bool SoundDone => !file.HasSound || SoundTo + .5 / file.SampleRate >= roundEnd;

    void Work()
    {
        while (true)
        {
            int mine; double to;
            bool sound, turn;
            lock (sync)
            {
                while (!disposed && seek < 0 && (over || !WantsSound && !WantsPicture && !(picturesOver && SoundDone))) Monitor.Wait(sync);
                if (disposed) return;
                mine = epoch; to = seek; seek = -1;
                sound = WantsSound;
                turn = picturesOver && SoundDone;
                if (to < 0 && turn && !loop) { over = true; continue; }
            }
            try
            {
                if (to >= 0) Go(to, mine);
                else if (turn) { round = roundEnd; picturesOver = soundOver = false; file.Rewind(); }
                else if (sound) Hear(mine);
                else See(mine, file.ReadPicture());
            }
            catch (Exception e) { lock (sync) if (mine == epoch) { failed = e; over = true; } }
        }
    }

    void Go(double to, int mine)
    {
        soundWritten = 0; picturesOver = soundOver = false; round = 0;
        bool there = file.Seek(to);
        origin = picturesTo = there ? file.PictureTime : 0;
        See(mine, there);
    }

    void See(int mine, bool there)
    {
        if (!there)
        {
            picturesOver = true;
            // (a film without one picture that can be read would go round for ever)
            if (picturesTo <= round) throw new InvalidDataException("no picture in the film can be read");
            roundEnd = picturesTo;
            return;
        }
        file.Picture(out var y, out var cb, out var cr);
        Slot slot;
        lock (sync) slot = slots[(firstPicture + pictureCount) % Pictures];
        y.CopyTo(slot.Y); cb.CopyTo(slot.Cb); cr.CopyTo(slot.Cr);
        slot.FilmTime = file.PictureTime; slot.Time = round + slot.FilmTime;
        picturesTo = round + file.NextPictureTime;
        // (sought meanwhile: this one is of no use)
        lock (sync) if (mine == epoch) pictureCount++;
    }

    void Hear(int mine)
    {
        if (!soundOver && !file.ReadSound()) soundOver = true;
        double end = picturesOver ? roundEnd : double.PositiveInfinity;
        if (soundOver) { Put(default, Frames(Math.Min(end, picturesTo) - SoundTo), mine); return; }
        // Silence up to where it begins, in pieces that are sure to fit, then the piece itself up to the end of the round.
        long gap = (long)Math.Round((round + file.SoundTime - SoundTo) * file.SampleRate);
        // (one frame more or less is only rounding)
        if (gap > 1) Put(default, (int)Math.Min(gap, ring.Length / 2 - MpegFile.SoundFrames), mine);
        int late = gap < -1 ? (int)Math.Min(-gap, MpegFile.SoundFrames) : 0;
        Put(file.Sound[(late * 2)..], Math.Min(Frames(end - SoundTo), MpegFile.SoundFrames - late), mine);
    }

    int Frames(double seconds) => (int)Math.Clamp(Math.Round(seconds * file.SampleRate), 0, MpegFile.SoundFrames);

    /// <summary>Writes samples, or silence, once there is room for them.</summary>
    void Put(ReadOnlySpan<short> samples, int count, int mine)
    {
        soundWritten += count;
        lock (sync)
        {
            int size = ring.Length / 2;
            while (!disposed && mine == epoch && size - soundCount < count) Monitor.Wait(sync);
            if (disposed || mine != epoch) return;
            int at = (firstSound + soundCount) % size, one = Math.Min(count, size - at);
            if (samples.IsEmpty) { Array.Clear(ring, at * 2, one * 2); Array.Clear(ring, 0, (count - one) * 2); }
            else { samples[..(one * 2)].CopyTo(ring.AsSpan(at * 2)); samples.Slice(one * 2, (count - one) * 2).CopyTo(ring); }
            soundCount += count;
        }
    }
}
