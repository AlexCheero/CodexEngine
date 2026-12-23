#region License
/* FNA - XNA4 Reimplementation for Desktop Platforms
 * Copyright 2009-2024 Ethan Lee and the MonoGame Team
 *
 * Released under the Microsoft Public License.
 * See LICENSE for details.
 */
#endregion

#region Using Statements
using System;
using System.Collections.Generic;
#endregion

namespace Microsoft.Xna.Framework.Input
{
	/// <summary>
	/// Allows getting keystrokes from keyboard.
	/// </summary>
	public static class Keyboard
	{
		#region Public Static Methods

		/// <summary>
		/// Returns the current keyboard state.
		/// </summary>
		/// <returns>Current keyboard state.</returns>
		public static KeyboardState GetState()
		{
			return INTERNAL_Focused ? keys : default(KeyboardState);
		}

		/// <summary>
		/// Returns the current keyboard state for a given player.
		/// </summary>
		/// <param name="playerIndex">Player index of the keyboard.</param>
		/// <returns>Current keyboard state.</returns>
		public static KeyboardState GetState(PlayerIndex playerIndex)
		{
			return GetState();
		}

		#endregion

		#region Public Static FNA Extensions

		public static Keys GetKeyFromScancodeEXT(Keys scancode)
		{
			return FNAPlatform.GetKeyFromScancode(scancode);
		}

		/// <summary>
		/// The keys held, each named by what is at its place on a US keyboard, whatever the layout prints on it: what is bound
		/// to W, A, S and D stays one hand's on every keyboard. <see cref="GetState()"/> has them by what is printed.
		/// </summary>
		public static KeyboardState GetPlacesEXT()
		{
			return INTERNAL_Focused ? places : default(KeyboardState);
		}

		/// <summary>What the present layout prints on the key at that place of a US keyboard, or an empty text.</summary>
		public static string GetKeyNameEXT(Keys place)
		{
			return FNAPlatform.GetKeyName(place);
		}

		#endregion

		#region Internal Static Variables

		internal static KeyboardState keys = default(KeyboardState);
		internal static KeyboardState places = default(KeyboardState);

		// Set by Game.IsActive: an unfocused game reads no keys.
		internal static bool INTERNAL_Focused = true;

		#endregion
	}
}
