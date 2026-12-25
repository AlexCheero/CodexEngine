#region License
/* FNA - XNA4 Reimplementation for Desktop Platforms
 * Copyright 2009-2024 Ethan Lee and the MonoGame Team
 *
 * Released under the Microsoft Public License.
 * See LICENSE for details.
 *
 * CodexEngine: played through OpenAL (see Framework/Audio/AudioDevice.cs) instead of FAudio.
 */
#endregion

#region Using Statements
using System;
using System.Collections.Generic;
using System.IO;
using Brutal.OpenAlApi;
using CodexEngine.Framework.Audio;
using static Brutal.OpenAlApi.Al.Constants;
#endregion

namespace Microsoft.Xna.Framework.Audio
{
	public sealed unsafe class SoundEffect : IDisposable
	{
		#region Public Properties

		public TimeSpan Duration => TimeSpan.FromSeconds(sampleRate == 0 ? 0 : (double) frames / sampleRate);

		public bool IsDisposed { get; private set; }

		public string Name { get; set; }

		#endregion

		#region Public Static Properties

		public static float MasterVolume
		{
			get => AudioDevice.MasterVolume;
			set
			{
				if (value < 0.0f || value > 1.0f) throw new ArgumentOutOfRangeException();
				AudioDevice.MasterVolume = value;
			}
		}

		public static float DistanceScale { get; set; } = 1f;
		public static float DopplerScale { get; set; } = 1f;
		public static float SpeedOfSound { get; set; } = 343.5f;

		#endregion

		#region Internal Variables

		internal readonly List<WeakReference> Instances = new List<WeakReference>();
		/// <summary>Sources that hold the buffer: it cannot be deleted before them.</summary>
		internal int sources;
		/// <summary>The OpenAL buffer with the samples.</summary>
		internal uint buffer;
		internal ushort channels;
		internal uint sampleRate;
		/// <summary>Sample frames in the clip.</summary>
		internal uint frames;
		internal uint loopStart, loopLength;
		/// <summary>Whether the samples are plain PCM, so playback can start at any frame.</summary>
		internal bool pcm;

		#endregion

		#region Public Constructors

		public SoundEffect(byte[] buffer, int sampleRate, AudioChannels channels)
			: this(null, buffer, 0, buffer.Length, null, 1, (ushort) channels, (uint) sampleRate,
				(uint) (sampleRate * (ushort) channels * 2), (ushort) ((ushort) channels * 2), 16, 0, 0)
		{
		}

		public SoundEffect(byte[] buffer, int offset, int count, int sampleRate, AudioChannels channels, int loopStart, int loopLength)
			: this(null, buffer, offset, count, null, 1, (ushort) channels, (uint) sampleRate,
				(uint) (sampleRate * (ushort) channels * 2), (ushort) ((ushort) channels * 2), 16, loopStart, loopLength)
		{
		}

		#endregion

		#region Internal Constructor

		internal SoundEffect(
			string name,
			byte[] buffer,
			int offset,
			int count,
			byte[] extraData,
			ushort wFormatTag,
			ushort nChannels,
			uint nSamplesPerSec,
			uint nAvgBytesPerSec,
			ushort nBlockAlign,
			ushort wBitsPerSample,
			int loopStart,
			int loopLength
		) {
			AudioDevice.Ensure();
			Name = name;
			channels = nChannels;
			sampleRate = nSamplesPerSec;
			if (nChannels < 1 || nChannels > 2) throw new NotSupportedException(nChannels + " channels (sounds are mono or stereo)");

			int format;
			byte[] samples = buffer;
			int sampleOffset = offset, sampleCount = count;
			switch (wFormatTag)
			{
				case 1 when wBitsPerSample == 8:
					format = nChannels == 1 ? AL_FORMAT_MONO8 : AL_FORMAT_STEREO8;
					frames = (uint) (count / nChannels);
					pcm = true;
					break;
				case 1 when wBitsPerSample == 16:
					format = nChannels == 1 ? AL_FORMAT_MONO16 : AL_FORMAT_STEREO16;
					frames = (uint) (count / (2 * nChannels));
					pcm = true;
					break;
				case 3 when wBitsPerSample == 32:
				{
					// IEEE float: converted to 16-bit, which every OpenAL plays.
					int values = count / 4;
					samples = new byte[values * 2];
					fixed (byte* src = &buffer[offset])
					fixed (byte* dst = samples)
						for (int i = 0; i < values; i++)
							((short*) dst)[i] = (short) Math.Clamp(((float*) src)[i] * 32767f, -32768f, 32767f);
					sampleOffset = 0;
					sampleCount = samples.Length;
					format = nChannels == 1 ? AL_FORMAT_MONO16 : AL_FORMAT_STEREO16;
					frames = (uint) (values / nChannels);
					pcm = true;
					break;
				}
				case 2:
				{
					format = nChannels == 1 ? AudioDevice.MonoMsAdpcm : AudioDevice.StereoMsAdpcm;
					int framesPerBlock = (nBlockAlign / nChannels - 7) * 2 + 2;
					frames = (uint) (count / nBlockAlign * framesPerBlock);
					break;
				}
				default:
					throw new NotSupportedException($"Wave format 0x{wFormatTag:X} / {wBitsPerSample} bits is not supported.");
			}

			uint b;
			Al.PInvoke.GenBuffers(1, &b);
			this.buffer = b;
			if (wFormatTag == 2) Al.PInvoke.Bufferi(b, AudioDevice.UnpackBlockAlignment, (nBlockAlign / nChannels - 7) * 2 + 2);
			fixed (byte* data = &samples[sampleOffset])
				Al.PInvoke.BufferData(b, format, data, sampleCount, (int) nSamplesPerSec);

			this.loopStart = (uint) Math.Max(0, loopStart);
			this.loopLength = (uint) Math.Max(0, loopLength);
			// (some programs name the frame after the loop's last as its end)
			if (this.loopLength > 0 && this.loopStart + this.loopLength == frames + 1) this.loopLength--;
			if (this.loopLength > 0 && this.loopStart + this.loopLength <= frames && AudioDevice.HasLoopPoints)
			{
				var points = stackalloc int[2] { (int) this.loopStart, (int) (this.loopStart + this.loopLength) };
				Al.PInvoke.Bufferiv(b, AL_LOOP_POINTS_SOFT, points);
			}
		}

		#endregion

		#region Destructor

		~SoundEffect()
		{
			if (IsDisposed || buffer == 0) return;
			if (System.Threading.Volatile.Read(ref sources) > 0)
			{
				// A sound playing with no reference to its effect would lose its samples mid-play.
				GC.ReRegisterForFinalize(this);
				return;
			}
			uint b = buffer;
			buffer = 0;
			AudioDevice.DeleteBuffers(&b, 1);
		}

		#endregion

		#region Public Methods

		public void Dispose()
		{
			if (IsDisposed) return;
			lock (Instances)
			{
				// (each takes itself off the list)
				foreach (WeakReference reference in Instances.ToArray())
				{
					if (reference.Target is IDisposable instance) instance.Dispose();
				}
				Instances.Clear();
			}
			uint b = buffer;
			if (b != 0) Al.PInvoke.DeleteBuffers(1, &b);
			buffer = 0;
			IsDisposed = true;
		}

		public bool Play() => Play(1.0f, 0.0f, 0.0f);

		public bool Play(float volume, float pitch, float pan)
		{
			SoundEffectInstance instance = new SoundEffectInstance(this);
			instance.Volume = volume;
			instance.Pitch = pitch;
			instance.Pan = pan;
			instance.Play();
			if (instance.State != SoundState.Playing)
			{
				instance.Dispose();
				return false;
			}
			instance.isFireAndForget = true;
			lock (fireAndForget) fireAndForget.Add(instance);
			return true;
		}

		public SoundEffectInstance CreateInstance() => new SoundEffectInstance(this);

		#endregion

		#region Fire-and-forget instances

		static readonly List<SoundEffectInstance> fireAndForget = new List<SoundEffectInstance>();

		/// <summary>Frees the sources of finished <see cref="Play()"/> sounds.</summary>
		internal static void Update()
		{
			lock (fireAndForget)
			{
				for (int i = fireAndForget.Count - 1; i >= 0; i--)
				{
					if (fireAndForget[i].State == SoundState.Stopped)
					{
						fireAndForget[i].Dispose();
						fireAndForget.RemoveAt(i);
					}
				}
			}
		}

		#endregion

		#region Public Static Methods

		public static TimeSpan GetSampleDuration(int sizeInBytes, int sampleRate, AudioChannels channels)
		{
			sizeInBytes /= 2; // 16-bit PCM!
			int ms = (int) ((sizeInBytes / (int) channels) / (sampleRate / 1000.0f));
			return new TimeSpan(0, 0, 0, 0, ms);
		}

		public static int GetSampleSizeInBytes(TimeSpan duration, int sampleRate, AudioChannels channels) =>
			(int) (duration.TotalSeconds * sampleRate * (int) channels * 2);

		// A chunk of an odd size has a byte of padding after it.
		static void Skip(BinaryReader reader, int size) => reader.ReadBytes(size + (size & 1));

		public static SoundEffect FromStream(Stream stream)
		{
			if (stream == null) throw new ArgumentNullException("stream");

			byte[] data;
			ushort wFormatTag, nChannels, nBlockAlign, wBitsPerSample;
			uint nSamplesPerSec, nAvgBytesPerSec;
			int samplerLoopStart = 0, samplerLoopEnd = 0;

			using (BinaryReader reader = new BinaryReader(stream))
			{
				if (new string(reader.ReadChars(4)) != "RIFF") throw new NotSupportedException("Specified stream is not a wave file.");
				reader.ReadUInt32();
				if (new string(reader.ReadChars(4)) != "WAVE") throw new NotSupportedException("Specified stream is not a wave file.");

				string signature = new string(reader.ReadChars(4));
				while (signature != "fmt ")
				{
					Skip(reader, reader.ReadInt32());
					signature = new string(reader.ReadChars(4));
				}
				int formatSize = reader.ReadInt32();
				wFormatTag = reader.ReadUInt16();
				nChannels = reader.ReadUInt16();
				nSamplesPerSec = reader.ReadUInt32();
				nAvgBytesPerSec = reader.ReadUInt32();
				nBlockAlign = reader.ReadUInt16();
				wBitsPerSample = reader.ReadUInt16();
				if (formatSize > 16)
				{
					byte[] extra = reader.ReadBytes(formatSize - 16);
					// WAVE_FORMAT_EXTENSIBLE: the real tag is the first two bytes of the subformat GUID.
					if (wFormatTag == 0xFFFE && extra.Length >= 10) wFormatTag = BitConverter.ToUInt16(extra, 8);
				}

				signature = new string(reader.ReadChars(4));
				while (signature.ToLowerInvariant() != "data")
				{
					Skip(reader, reader.ReadInt32());
					signature = new string(reader.ReadChars(4));
				}
				data = reader.ReadBytes(reader.ReadInt32());
				if ((data.Length & 1) != 0) reader.ReadBytes(1);

				// Other chunks: a sampler chunk gives the loop region.
				while (reader.BaseStream.Position + 8 <= reader.BaseStream.Length)
				{
					string chunk = new string(reader.ReadChars(4));
					int size = reader.ReadInt32();
					if (chunk == "smpl" && size >= 36)
					{
						reader.ReadBytes(28);
						uint loops = reader.ReadUInt32();
						int samplerData = reader.ReadInt32();
						for (int i = 0; i < loops; i += 1)
						{
							reader.ReadUInt32();
							reader.ReadUInt32();
							int start = reader.ReadInt32();
							int end = reader.ReadInt32();
							reader.ReadUInt32();
							reader.ReadUInt32();
							if (i == 0)
							{
								samplerLoopStart = start;
								samplerLoopEnd = end;
							}
						}
						if (samplerData != 0) reader.ReadBytes(samplerData);
					}
					else
					{
						Skip(reader, size);
					}
				}
			}

			return new SoundEffect(string.Empty, data, 0, data.Length, null, wFormatTag, nChannels, nSamplesPerSec,
				nAvgBytesPerSec, nBlockAlign, wBitsPerSample, samplerLoopStart,
				// The chunk's end is the last frame that is heard.
				samplerLoopEnd > samplerLoopStart ? samplerLoopEnd - samplerLoopStart + 1 : 0);
		}

		#endregion
	}
}
