#region License
/* FNA - XNA4 Reimplementation for Desktop Platforms
 * Copyright 2009-2024 Ethan Lee and the MonoGame Team
 *
 * Released under the Microsoft Public License.
 * See LICENSE for details.
 */
#endregion

namespace Microsoft.Xna.Framework.Audio
{
	/// <summary>Where a sound is heard or comes from, for <see cref="SoundEffectInstance.Apply3D(AudioListener, AudioEmitter)"/>.</summary>
	public class AudioEmitter
	{
		public Vector3 Forward { get; set; } = Vector3.Forward;
		public Vector3 Position { get; set; } = Vector3.Zero;
		public Vector3 Up { get; set; } = Vector3.Up;
		public Vector3 Velocity { get; set; } = Vector3.Zero;
		public float DopplerScale { get; set; } = 1.0f;
	}
}
