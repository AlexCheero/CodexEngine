using System;

namespace Microsoft.Xna.Framework.Graphics
{
	/// <summary>
	/// What the device grows and keeps, counted per thread (GraphicsDevice.KeptGrowths, KeptGrowthBytes): the pipeline
	/// cache's render states and the uniform ring's chunks. Each grows the first time a combination or a frame's size is
	/// met and is kept from then on; an allocation check counting a thread's bytes allows these by name.
	/// </summary>
	internal static class KeptGrowth
	{
		[ThreadStatic] internal static int Count;
		[ThreadStatic] internal static long Bytes;

		internal static long Begin() => GC.GetAllocatedBytesForCurrentThread();

		internal static void End(long from)
		{
			Count += 1;
			Bytes += GC.GetAllocatedBytesForCurrentThread() - from;
		}

		/// <summary>As <see cref="End"/>, for a list that grows only now and then: counted only when it allocated.</summary>
		internal static void EndIfAny(long from)
		{
			long bytes = GC.GetAllocatedBytesForCurrentThread() - from;
			if (bytes == 0) return;
			Count += 1;
			Bytes += bytes;
		}
	}
}
