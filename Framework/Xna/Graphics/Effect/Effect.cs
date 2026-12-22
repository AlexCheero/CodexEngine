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
using System.Runtime.InteropServices;
using CodexEngine.Framework.Vulkan;
#endregion

namespace Microsoft.Xna.Framework.Graphics
{
	/// <summary>
	/// An effect compiled by Tools/ShaderCompiler from Slang (.cfx). Parameter values live in FNA's register layout
	/// (16 bytes a row or element, matrices by columns), which is the column-major uniform layout of the effect's
	/// <c>cbuffer Parameters</c>; applying a pass copies them into the frame's uniform ring and binds the textures to
	/// their slots, as an FNA effect bound its sampler registers.
	/// </summary>
	public class Effect : GraphicsResource
	{
		#region Public Properties

		private EffectTechnique INTERNAL_currentTechnique;
		public EffectTechnique CurrentTechnique
		{
			get
			{
				return INTERNAL_currentTechnique;
			}
			set
			{
				if (program == null)
				{
					throw new ObjectDisposedException(GetType().Name);
				}
				if (value == null)
				{
					throw new ArgumentNullException("value", "This method does not accept null for this parameter.");
				}
				if (value._parent != this)
				{
					throw new InvalidOperationException();
				}
				INTERNAL_currentTechnique = value;
			}
		}

		public EffectParameterCollection Parameters
		{
			get;
			private set;
		}

		public EffectTechniqueCollection Techniques
		{
			get;
			private set;
		}

		#endregion

		#region Internal Variables

		internal EffectProgram program;

		#endregion

		#region Private Variables

		private IntPtr storage;
		private int storageSize;
		// The values last copied into the ring (the second half of storage's block), where, and in which recording: a pass
		// applied again with the same values (a mesh's next surface) uses the same copy.
		private IntPtr applied;
		private UniformSlice appliedUniforms;
		private long appliedSerial;
		// Per program parameter, in program order: the parameter, and for textures the slot.
		private EffectParameter[] byIndex;

		#endregion

		#region Public Constructor

		public Effect(GraphicsDevice graphicsDevice, byte[] effectCode)
		{
			if (effectCode == null || effectCode.Length == 0)
			{
				throw new ArgumentNullException("effectCode", "This method does not accept null for this parameter.");
			}
			if (graphicsDevice == null)
			{
				throw new ArgumentNullException("graphicsDevice", "The GraphicsDevice must not be null when creating new resources.");
			}
			GraphicsDevice = graphicsDevice;
			program = Gpu.Device(graphicsDevice.GLDevice).LoadProgram(effectCode);
			Build();
			CurrentTechnique = Techniques[0];
		}

		#endregion

		#region Protected Constructor

		protected Effect(Effect cloneSource)
		{
			if (cloneSource == null)
			{
				throw new ArgumentNullException("cloneSource", "This method does not accept null for this parameter.");
			}
			if (cloneSource.program == null)
			{
				throw new ObjectDisposedException(cloneSource.GetType().Name);
			}
			GraphicsDevice = cloneSource.GraphicsDevice;
			program = cloneSource.program;
			Build();
			unsafe
			{
				Buffer.MemoryCopy((void*) cloneSource.storage, (void*) storage, storageSize, storageSize);
			}
			for (int i = 0; i < byIndex.Length; i += 1)
			{
				byIndex[i].texture = cloneSource.byIndex[i].texture;
			}
			for (int i = 0; i < cloneSource.Techniques.Count; i += 1)
			{
				if (cloneSource.Techniques[i] == cloneSource.CurrentTechnique)
				{
					CurrentTechnique = Techniques[i];
				}
			}
		}

		#endregion

		#region Public Methods

		public virtual Effect Clone()
		{
			return new Effect(this);
		}

		#endregion

		#region Protected Methods

		protected override void Dispose(bool disposing)
		{
			if (!IsDisposed)
			{
				program = null;
				IntPtr toFree = storage;
				storage = applied = IntPtr.Zero;
				if (toFree != IntPtr.Zero)
				{
					Marshal.FreeHGlobal(toFree);
				}
			}
			base.Dispose(disposing);
		}

		protected internal virtual void OnApply()
		{
		}

		#endregion

		#region Internal Methods

		internal unsafe void INTERNAL_applyEffect(uint pass)
		{
			EffectProgram p = program;
			if (p == null)
			{
				throw new ObjectDisposedException(GetType().Name);
			}
			VulkanDevice device = Gpu.Device(GraphicsDevice.GLDevice);

			// Uniforms: one copy per numeric parameter into the frame's ring.
			UniformSlice uniforms = default;
			if (p.UniformSize > 0 && appliedSerial == device.recordingSerial
				&& new ReadOnlySpan<byte>((void*) storage, storageSize).SequenceEqual(new ReadOnlySpan<byte>((void*) applied, storageSize)))
			{
				uniforms = appliedUniforms;
			}
			else if (p.UniformSize > 0)
			{
				uniforms = device.AllocateUniforms(p.UniformSize);
				byte* dst = (byte*) uniforms.Pointer;
				EffectProgram.Parameter[] parameters = p.Parameters;
				for (int i = 0; i < parameters.Length; i += 1)
				{
					ref EffectProgram.Parameter info = ref parameters[i];
					if (info.Offset < 0)
					{
						continue;
					}
					int bytes = Math.Min(info.Size, info.StorageSize);
					Buffer.MemoryCopy(
						(void*) (storage + info.StorageOffset),
						dst + info.Offset,
						bytes,
						bytes
					);
				}
				Buffer.MemoryCopy((void*) storage, (void*) applied, storageSize, storageSize);
				appliedUniforms = uniforms;
				appliedSerial = device.recordingSerial;
			}

			// Textures go to their slots, as FNA bound an effect's sampler registers (a parameter left null keeps
			// whatever the slot holds).
			// A parameter this pass does not sample may still hold the target it draws into: no mistake, so not checked.
			EffectProgram.Parameter[] all = p.Parameters;
			GraphicsDevice.Textures.ignoreTargets = true;
			GraphicsDevice.VertexTextures.ignoreTargets = true;
			int[] textured = p.TextureParameters;
			for (int k = 0; k < textured.Length; k += 1)
			{
				int i = textured[k];
				int slot = all[i].Slot;
				{
					Texture texture = byIndex[i].texture;
					// A target made anew at another size leaves the old one in whatever effect read it last: often in a parameter
					// this pass does not sample, or one set again before the pass that does. Dropped, its slot emptied.
					bool gone = texture != null && texture.texture == IntPtr.Zero;
					if (gone)
					{
						byIndex[i].texture = texture = null;
					}
					if (texture != null || gone)
					{
						// Slots past the pixel ones are the vertex stage's.
						if (slot < GraphicsDevice.MAX_TEXTURE_SAMPLERS)
						{
							GraphicsDevice.Textures[slot] = texture;
						}
						else
						{
							GraphicsDevice.VertexTextures[slot - GraphicsDevice.MAX_TEXTURE_SAMPLERS] = texture;
						}
					}
				}
			}

			GraphicsDevice.Textures.ignoreTargets = false;
			GraphicsDevice.VertexTextures.ignoreTargets = false;

			// Sampler states the effect names override those fields of the slot's state.
			EffectProgram.SamplerOverride[] overrides = p.Samplers;
			if (overrides.Length > 0)
			{
				PipelineCache cache = GraphicsDevice.PipelineCache;
				for (int i = 0; i < overrides.Length; i += 1)
				{
					ref EffectProgram.SamplerOverride o = ref overrides[i];
					bool vertex = o.Slot >= GraphicsDevice.MAX_TEXTURE_SAMPLERS;
					SamplerStateCollection samplers = vertex ? GraphicsDevice.VertexSamplerStates : GraphicsDevice.SamplerStates;
					int index = vertex ? o.Slot - GraphicsDevice.MAX_TEXTURE_SAMPLERS : o.Slot;
					// (already so, as after the first pass applied: nothing to look up or set)
					SamplerState now = samplers[index];
					if (	(o.Filter < 0 || now.Filter == (TextureFilter) o.Filter)
						&& (o.Address < 0 || now.AddressU == (TextureAddressMode) o.Address && now.AddressV == (TextureAddressMode) o.Address && now.AddressW == (TextureAddressMode) o.Address)
						&& (o.Anisotropy <= 0 || now.MaxAnisotropy == o.Anisotropy)
						&& (o.LodBias == 0 || now.MipMapLevelOfDetailBias == o.LodBias)	)
					{
						continue;
					}
					cache.BeginApplySampler(samplers, index);
					if (o.Filter >= 0)
					{
						cache.Filter = (TextureFilter) o.Filter;
					}
					if (o.Address >= 0)
					{
						cache.AddressU = cache.AddressV = cache.AddressW = (TextureAddressMode) o.Address;
					}
					if (o.Anisotropy > 0)
					{
						cache.MaxAnisotropy = o.Anisotropy;
					}
					if (o.LodBias != 0)
					{
						cache.MipMapLODBias = o.LodBias;
					}
					cache.EndApplySampler(samplers, index);
				}
			}

			int technique = (int) INTERNAL_currentTechnique.TechniquePointer - 1;
			device.ApplyEffect(p, technique, (int) pass, uniforms);
		}

		#endregion

		#region Private Methods

		private void Build()
		{
			EffectProgram.Parameter[] info = program.Parameters;
			storageSize = program.StorageSize;
			storage = Marshal.AllocHGlobal(Math.Max(storageSize, 16) * 2);
			applied = storage + Math.Max(storageSize, 16);
			unsafe
			{
				new Span<byte>((void*) storage, Math.Max(storageSize, 16)).Clear();
				// The effect's own defaults (top-level initializers), in the first register of each parameter.
				foreach (EffectProgram.Default d in program.Defaults)
				{
					ref EffectProgram.Parameter p = ref info[d.Parameter];
					int count = Math.Min(d.Values.Length, Math.Max(1, p.Columns) * Math.Max(1, p.Rows));
					for (int k = 0; k < count; k += 1)
					{
						byte* at = (byte*) storage + p.StorageOffset + (k / Math.Max(1, p.Columns)) * 16 + (k % Math.Max(1, p.Columns)) * 4;
						if (p.Type == EffectParameterType.Single) *(float*) at = d.Values[k];
						else *(int*) at = (int) d.Values[k];
					}
				}
			}

			byIndex = new EffectParameter[info.Length];
			List<EffectParameter> parameters = new List<EffectParameter>(info.Length);
			for (int i = 0; i < info.Length; i += 1)
			{
				ref EffectProgram.Parameter p = ref info[i];
				EffectParameter parameter = new EffectParameter(
					p.Name,
					null,
					p.Rows,
					p.Columns,
					p.Elements,
					p.Class,
					p.Type,
					IntPtr.Zero,
					new EffectAnnotationCollection(new List<EffectAnnotation>()),
					storage + p.StorageOffset,
					(uint) p.StorageSize,
					this
				);
				parameter.TextureSlot = p.Slot;
				byIndex[i] = parameter;
				parameters.Add(parameter);
			}
			Parameters = new EffectParameterCollection(parameters);

			List<EffectTechnique> techniques = new List<EffectTechnique>(program.Techniques.Length);
			for (int t = 0; t < program.Techniques.Length; t += 1)
			{
				ref EffectProgram.Technique source = ref program.Techniques[t];
				IntPtr pointer = new IntPtr(t + 1);
				List<EffectPass> passes = new List<EffectPass>(source.Passes.Length);
				for (int p = 0; p < source.Passes.Length; p += 1)
				{
					passes.Add(new EffectPass(
						source.Passes[p].Name,
						new EffectAnnotationCollection(new List<EffectAnnotation>()),
						this,
						pointer,
						(uint) p
					));
				}
				techniques.Add(new EffectTechnique(
					this,
					source.Name,
					pointer,
					new EffectPassCollection(passes),
					new EffectAnnotationCollection(new List<EffectAnnotation>())
				));
			}
			Techniques = new EffectTechniqueCollection(techniques);
		}

		#endregion
	}
}
