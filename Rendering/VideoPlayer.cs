using CodexEngine.Audio;
using CodexEngine.Video;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Audio;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>
/// Plays a film (.mpg: MPEG-1 video, MP2 sound) into a <see cref="Texture"/>, which goes wherever a texture does: over the screen, on a
/// television in the world, in the interface. It decodes on a thread of its own; <see cref="Update"/> shows what is due by the sound's
/// clock, or by the frame's time where there is no sound or no device for it. Nothing is allocated once it is open.
/// <code>
/// film = new VideoPlayer(gpu, "Content/Films/intro.mpg"); film.Play();
/// film.Update(dt);                       // each frame, before anything is drawn: it draws into its own target
/// batch.Draw(film.Texture, film.Fit(screen), Color.White);
/// </code>
/// </summary>
public sealed class VideoPlayer : IDisposable
{
    /// <summary>The samples of one piece handed to the sound: 6 of them are a quarter of a second.</summary>
    const int Piece = 2048;

    readonly GraphicsDevice gpu;
    readonly VideoReader reader;
    readonly Effect effect;
    readonly Texture2D luma, blue, red;
    readonly RenderTarget2D target;
    readonly VertexPositionTexture[] triangle = [new(new(-1, 1, 0), new(0, 0)), new(new(3, 1, 0), new(2, 0)), new(new(-1, -3, 0), new(0, 2))];
    readonly SampleStream sound;
    readonly short[] samples = new short[Piece * 2];
    /// <summary>The clock, and where it was when the sound was last begun: both go on through the rounds of a loop.</summary>
    double clock, origin, shownAt;
    bool playing, fresh = true, aligned, disposed;
    float volume = 1;

    /// <summary>Opens a film; throws <see cref="InvalidDataException"/> when it is not one that can be played.</summary>
    public VideoPlayer(GraphicsDevice gpu, string path) : this(gpu, MpegFile.Open(path)) { }
    /// <summary>From a stream that can be sought in, which is the player's from here on.</summary>
    public VideoPlayer(GraphicsDevice gpu, Stream film) : this(gpu, new MpegFile(film)) { }

    VideoPlayer(GraphicsDevice gpu, MpegFile file)
    {
        this.gpu = gpu;
        using (var code = typeof(VideoPlayer).Assembly.GetManifestResourceStream("CodexEngine.Rendering.Video.cfx"))
        {
            var bytes = new byte[code.Length];
            code.ReadExactly(bytes);
            effect = new Effect(gpu, bytes);
        }
        luma = new Texture2D(gpu, file.StoredWidth, file.StoredHeight, false, SurfaceFormat.Alpha8);
        blue = new Texture2D(gpu, file.StoredWidth / 2, file.StoredHeight / 2, false, SurfaceFormat.Alpha8);
        red = new Texture2D(gpu, file.StoredWidth / 2, file.StoredHeight / 2, false, SurfaceFormat.Alpha8);
        target = new RenderTarget2D(gpu, file.Width, file.Height, false, SurfaceFormat.Color, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
        if (file.HasSound) try { sound = new SampleStream(file.SampleRate); } catch (NoAudioHardwareException) { }
        reader = new VideoReader(file);
    }

    /// <summary>The picture seen now, with colours as a PNG has them; black until the first was drawn.</summary>
    public Texture2D Texture => target;
    public int Width => reader.Width;
    public int Height => reader.Height;
    /// <summary>How wide it is to be shown against its height.</summary>
    public float Aspect => reader.Width * reader.PixelAspect / reader.Height;
    public double Duration => reader.Duration;
    /// <summary>Where in the film the picture seen now is, in seconds.</summary>
    public double Position { get; private set; }
    public bool HasSound => reader.HasSound;
    /// <summary>A picture is there to be seen.</summary>
    public bool Ready { get; private set; }
    /// <summary>It played to its end. <see cref="Play"/> begins again.</summary>
    public bool Ended { get; private set; }
    public bool Playing => playing;
    /// <summary>Why it could not go on, or null; it has ended then.</summary>
    public Exception Failed => reader.Failed;
    /// <summary>Begins again at the end without a gap. Set it early: the end is read up to a second before it is seen.</summary>
    public bool Loop { get => reader.Loop; set => reader.Loop = value; }
    /// <summary>1 as recorded; for a mixer, its bus's gain.</summary>
    public float Volume { get => volume; set { volume = value; if (sound != null) sound.Volume = value; } }

    public void Play()
    {
        if (Ended) Seek(0);
        playing = true;
    }

    /// <summary>Holds it where it is; <see cref="Play"/> goes on.</summary>
    public void Pause() { playing = false; if (sound != null) sound.Playing = false; }

    /// <summary>Back to the beginning, and held there.</summary>
    public void Stop() { Pause(); Seek(0); }

    /// <summary>Goes to a second of the film, playing or held; the picture there is shown as soon as it is decoded.</summary>
    public void Seek(double seconds)
    {
        reader.Seek(seconds);
        if (sound != null) { sound.Playing = false; sound.Clear(); }
        fresh = true; aligned = false; Ended = false;
    }

    /// <summary>The largest place inside an area in the film's own shape.</summary>
    public Rectangle Fit(Rectangle area)
    {
        int width = Math.Min(area.Width, (int)MathF.Round(area.Height * Aspect)), height = Math.Min(area.Height, (int)MathF.Round(area.Width / Aspect));
        return new(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height);
    }

    /// <summary>
    /// Once a frame, before anything is drawn: goes on by <paramref name="dt"/> and draws the picture that is due, if it is another.
    /// True when one was; the back buffer is bound then, and blending, depth and culling are off.
    /// </summary>
    public bool Update(float dt)
    {
        if (disposed || Ended) return false;
        bool any = reader.Peek(out double time, out double filmTime);
        if (fresh)
        {
            // (the first after a beginning or a seek is shown at once, held or not; the clock begins with it)
            if (!any) { if (reader.Over) End(); return false; }
            Show(filmTime);
            clock = origin = shownAt = time;
            reader.Drop();
            fresh = false;
            return true;
        }
        if (!playing) return false;
        Tick(dt);
        any = reader.Peek(out time, out filmTime);
        if (any && time <= clock)
        {
            // Of several that are due only the last is drawn.
            while (reader.Waiting > 1 && time + 1 / reader.FrameRate <= clock) { reader.Drop(); reader.Peek(out time, out filmTime); }
            shownAt = time;
            Show(filmTime);
            reader.Drop();
            return true;
        }
        // (a quarter of a picture: the sound's length does not come out to the last bit)
        if (!any && reader.Over && (clock >= shownAt + .75 / reader.FrameRate || reader.Failed != null)) End();
        return false;
    }

    void Tick(float dt)
    {
        clock += dt;
        if (sound != null)
        {
            while (sound.Free > 0)
            {
                int got = reader.TakeSound(samples);
                if (got == 0) break;
                sound.Write(samples.AsSpan(0, got * 2));
            }
            sound.Playing = true;
            double heard = origin + sound.Heard / (double)reader.SampleRate, off = heard - clock;
            // The sound's own count goes in steps of the device's; the frame's time smooths it, and gives way where they part.
            if (!aligned || Math.Abs(off) > .1) { clock = heard; aligned = true; } else clock += off * .1;
        }
        // (a decoder that lags holds the time up, rather than having it run away)
        else if (!reader.Over && reader.Waiting == 0) clock = Math.Min(clock, shownAt + 1 / reader.FrameRate);
    }

    void End() { Ended = true; playing = false; if (sound != null) sound.Playing = false; }

    void Show(double filmTime)
    {
        reader.Planes(out var y, out var cb, out var cr);
        luma.SetData(y); blue.SetData(cb); red.SetData(cr);
        gpu.SetRenderTarget(target);
        gpu.BlendState = BlendState.Opaque; gpu.DepthStencilState = DepthStencilState.None; gpu.RasterizerState = RasterizerState.CullNone;
        gpu.SetVertexBuffer(null);
        effect.Parameters["Used"].SetValue(new Vector2(reader.Width / (float)luma.Width, reader.Height / (float)luma.Height));
        effect.Parameters["Half"].SetValue(new Vector2(.5f / blue.Width, .5f / blue.Height));
        effect.Parameters["Luma"].SetValue(luma); effect.Parameters["Blue"].SetValue(blue); effect.Parameters["Red"].SetValue(red);
        effect.CurrentTechnique.Passes[0].Apply();
        gpu.DrawUserPrimitives(PrimitiveType.TriangleList, triangle, 0, 1);
        gpu.SetRenderTarget(null);
        Position = filmTime;
        Ready = true;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        reader.Dispose();
        sound?.Dispose();
        effect.Dispose(); target.Dispose(); luma.Dispose(); blue.Dispose(); red.Dispose();
    }
}
