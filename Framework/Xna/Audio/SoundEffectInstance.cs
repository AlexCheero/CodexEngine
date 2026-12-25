#region License
/* FNA - XNA4 Reimplementation for Desktop Platforms
 * Copyright 2009-2024 Ethan Lee and the MonoGame Team
 *
 * Released under the Microsoft Public License.
 * See LICENSE for details.
 *
 * CodexEngine: one OpenAL source per instance (see Framework/Audio/AudioDevice.cs).
 */
#endregion

#region Using Statements
using System;
using Brutal.OpenAlApi;
using CodexEngine.Framework.Audio;
using static Brutal.OpenAlApi.Al.Constants;
#endregion

namespace Microsoft.Xna.Framework.Audio
{
	public class SoundEffectInstance : IDisposable
	{
		#region Public Properties

		public bool IsDisposed { get; protected set; }

		private bool looped;
		public virtual bool IsLooped
		{
			get => looped;
			set
			{
				looped = value;
				if (source != 0) Al.PInvoke.Sourcei(source, AL_LOOPING, value ? AL_TRUE : AL_FALSE);
			}
		}

		private float pan;
		public float Pan
		{
			get => pan;
			set
			{
				if (value > 1.0f || value < -1.0f) throw new ArgumentOutOfRangeException("value");
				pan = value;
				if (source != 0 && !is3D) AudioDevice.SetPan(source, parent.channels, value);
			}
		}

		private float pitch;
		public float Pitch
		{
			get => pitch;
			set
			{
				pitch = MathHelper.Clamp(value, -1.0f, 1.0f);
				if (source != 0) Al.PInvoke.Sourcef(source, AL_PITCH, MathF.Pow(2f, pitch));
			}
		}

		public SoundState State
		{
			get
			{
				if (source == 0) return SoundState.Stopped;
				int state = AudioDevice.State(source);
				return state == AL_PLAYING ? SoundState.Playing : state == AL_PAUSED ? SoundState.Paused : SoundState.Stopped;
			}
		}

		private float volume = 1.0f;
		public float Volume
		{
			get => volume;
			set
			{
				if (value < 0.0f) throw new ArgumentOutOfRangeException("value");
				volume = value;
				if (source != 0) Al.PInvoke.Sourcef(source, AL_GAIN, value);
			}
		}

		#endregion

		#region Internal Variables

		/// <summary>The OpenAL source.</summary>
		internal uint source;
		internal uint filter;
		internal bool isFireAndForget;
		private readonly SoundEffect parent;
		private bool is3D;

		#endregion

		#region Protected Constructor

		protected SoundEffectInstance()
		{
		}

		#endregion

		#region Internal Constructor

		internal SoundEffectInstance(SoundEffect parent)
		{
			this.parent = parent;
			source = AudioDevice.GenSource();
			Al.PInvoke.Sourcei(source, AL_BUFFER, (int) parent.buffer);
			Al.PInvoke.Source3f(source, AL_POSITION, 0f, 0f, -1f);
			System.Threading.Interlocked.Increment(ref parent.sources);
			lock (parent.Instances) parent.Instances.Add(new WeakReference(this));
		}

		#endregion

		#region Destructor

		~SoundEffectInstance()
		{
			if (!IsDisposed && State == SoundState.Playing)
			{
				// Still audible: keep it alive until it stops.
				GC.ReRegisterForFinalize(this);
				return;
			}
			Release();
		}

		#endregion

		#region Public Methods

		public virtual void Dispose()
		{
			if (IsDisposed) return;
			Release();
			GC.SuppressFinalize(this);
		}

		private void Release()
		{
			if (IsDisposed) return;
			IsDisposed = true;
			if (source != 0)
			{
				AudioDevice.DeleteSource(source);
				AudioDevice.DeleteFilter(filter);
				source = 0;
				filter = 0;
				System.Threading.Interlocked.Decrement(ref parent.sources);
			}
			if (parent == null) return;
			// Off the effect's list, with those the collector took: it would grow with every Play().
			lock (parent.Instances)
			{
				for (int i = parent.Instances.Count - 1; i >= 0; i--)
				{
					object target = parent.Instances[i].Target;
					if (target == null || target == this) parent.Instances.RemoveAt(i);
				}
			}
		}

		/// <summary>
		/// Places the sound for a listener and emitter. Sounds are 2D: the emitter's direction from the listener
		/// becomes a pan.
		/// </summary>
		public void Apply3D(AudioListener listener, AudioEmitter emitter)
		{
			if (listener == null) throw new ArgumentNullException("listener");
			if (emitter == null) throw new ArgumentNullException("emitter");
			is3D = true;
			Vector3 offset = emitter.Position - listener.Position;
			Vector3 right = Vector3.Cross(listener.Forward, listener.Up);
			float length = offset.Length();
			float side = length > 1e-4f && right.LengthSquared() > 1e-8f ? Vector3.Dot(offset / length, Vector3.Normalize(right)) : 0f;
			if (source != 0) AudioDevice.SetPan(source, parent.channels, side);
		}

		public void Apply3D(AudioListener[] listeners, AudioEmitter emitter)
		{
			if (listeners == null) throw new ArgumentNullException("listeners");
			if (listeners.Length > 0) Apply3D(listeners[0], emitter);
		}

		public virtual void Play()
		{
			if (State == SoundState.Playing || source == 0) return;
			Al.PInvoke.Sourcef(source, AL_GAIN, volume);
			Al.PInvoke.Sourcef(source, AL_PITCH, MathF.Pow(2f, pitch));
			Al.PInvoke.Sourcei(source, AL_LOOPING, looped ? AL_TRUE : AL_FALSE);
			if (!is3D) AudioDevice.SetPan(source, parent.channels, pan);
			Al.PInvoke.SourcePlay(source);
		}

		public void Pause()
		{
			if (source != 0 && State == SoundState.Playing) Al.PInvoke.SourcePause(source);
		}

		public void Resume()
		{
			if (source != 0 && State == SoundState.Paused) Al.PInvoke.SourcePlay(source);
		}

		public void Stop()
		{
			if (source != 0) Al.PInvoke.SourceStop(source);
		}

		public void Stop(bool immediate) => Stop();

		#endregion

		#region Engine extensions

		/// <summary>Cuts the instance's highs above <paramref name="cutoffHz"/>.</summary>
		internal void SetLowPass(float cutoffHz)
		{
			if (source != 0) AudioDevice.SetLowPass(source, ref filter, cutoffHz, parent.sampleRate);
		}

		#endregion
	}
}
