#region License
/* FNA - XNA4 Reimplementation for Desktop Platforms
 * Copyright 2009-2024 Ethan Lee and the MonoGame Team
 *
 * Released under the Microsoft Public License.
 * See LICENSE for details.
 */
#endregion

using System.IO;

namespace Microsoft.Xna.Framework.Graphics
{
	/// <summary>The framework's built-in effects, compiled from Framework/Shaders/*.slang into embedded .cfx files.</summary>
	internal static class Resources
	{
		internal static byte[] GetResource(string name)
		{
			using Stream stream = typeof(Resources).Assembly.GetManifestResourceStream(
				"CodexEngine.Framework." + name + ".cfx"
			) ?? throw new FileNotFoundException("Built-in effect " + name + " is missing from the framework assembly.");
			using MemoryStream ms = new MemoryStream();
			stream.CopyTo(ms);
			return ms.ToArray();
		}
	}

	internal static class BasicEffectCode
	{
		public static readonly byte[] Code = Resources.GetResource("BasicEffect");
	}

	internal static class SpriteEffectCode
	{
		public static readonly byte[] Code = Resources.GetResource("SpriteEffect");
	}
}
