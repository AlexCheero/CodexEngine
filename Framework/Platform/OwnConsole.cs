using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Microsoft.Xna.Framework
{
	/// <summary>
	/// CodexEngine: closes the console window that Windows opened for nobody but this game. A program built as <c>Exe</c> gets one when it is
	/// started by a double click; <c>WinExe</c> never does and is the better choice for a game, as no window flashes by.
	/// A console the game was started from (a shell, a script, a debugger) stays and is written to as before.
	/// The runtime option <c>CodexEngine.KeepConsole</c> (true) keeps it in any case.
	/// </summary>
	internal static class OwnConsole
	{
		public const string KeepSwitch = "CodexEngine.KeepConsole";

		[DllImport("kernel32", ExactSpelling = true)]
		private static extern unsafe uint GetConsoleProcessList(uint* processes, uint count);

		[DllImport("kernel32", ExactSpelling = true)]
		private static extern int FreeConsole();

		/// <returns>Whether there was one and it is gone.</returns>
		public static unsafe bool Close()
		{
			if (!OperatingSystem.IsWindows()) return false;
			if (AppContext.TryGetSwitch(KeepSwitch, out bool keep) && keep) return false;
			// (how many programs share the console: 0 when there is none)
			uint* processes = stackalloc uint[2];
			if (GetConsoleProcessList(processes, 2) != 1) return false;
			bool output = Console.IsOutputRedirected, error = Console.IsErrorRedirected;
			if (FreeConsole() == 0) return false;
			// Writers that were already open would fail from now on; those into a file or a pipe go on.
			if (!output) Console.SetOut(TextWriter.Null);
			if (!error) Console.SetError(TextWriter.Null);
			return true;
		}
	}
}
