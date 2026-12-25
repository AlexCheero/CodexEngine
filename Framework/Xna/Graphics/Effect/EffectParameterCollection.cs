#region License
/* FNA - XNA4 Reimplementation for Desktop Platforms
 * Copyright 2009-2024 Ethan Lee and the MonoGame Team
 *
 * Released under the Microsoft Public License.
 * See LICENSE for details.
 */
#endregion

#region Using Statements
using System.Collections;
using System.Collections.Generic;
#endregion

namespace Microsoft.Xna.Framework.Graphics
{
	public sealed class EffectParameterCollection : IEnumerable<EffectParameter>, IEnumerable
	{
		#region Public Properties

		public int Count
		{
			get
			{
				return elements.Count;
			}
		}

		public EffectParameter this[int index]
		{
			get
			{
				return unchecked((uint) index < (uint) elements.Count) ? elements[index] : null;
			}
		}

		public EffectParameter this[string name]
		{
			get
			{
				// CodexEngine: by a table, as passes look parameters up while they draw. The first of a name counts.
				if (name == null)
				{
					return null;
				}
				Dictionary<string, EffectParameter> names = byName;
				if (names == null)
				{
					names = new Dictionary<string, EffectParameter>(elements.Count);
					foreach (EffectParameter elem in elements)
					{
						if (elem.Name != null)
						{
							names.TryAdd(elem.Name, elem);
						}
					}
					byName = names;
				}
				return names.GetValueOrDefault(name);
			}
		}

		#endregion

		#region Private Variables

		private readonly List<EffectParameter> elements; // whole when it comes: nothing is added to it later
		private Dictionary<string, EffectParameter> byName;

		#endregion

		#region Internal Constructor

		internal EffectParameterCollection(List<EffectParameter> value)
		{
			elements = value;
		}

		#endregion

		#region Public Methods

		public List<EffectParameter>.Enumerator GetEnumerator()
		{
			return elements.GetEnumerator();
		}

		public EffectParameter GetParameterBySemantic(string semantic)
		{
			foreach (EffectParameter elem in elements)
			{
				if (semantic.Equals(elem.Semantic))
				{
					return elem;
				}
			}
			return null;
		}

		#endregion

		#region IEnumerator Methods

		IEnumerator System.Collections.IEnumerable.GetEnumerator()
		{
			return elements.GetEnumerator();
		}

		IEnumerator<EffectParameter> System.Collections.Generic.IEnumerable<EffectParameter>.GetEnumerator()
		{
			return elements.GetEnumerator();
		}

		#endregion
	}
}
