namespace CodexEngine.Rendering.Frame;

// What the systems of a frame state about their order (EcsSystem.Order).

/// <summary>The <see cref="FrameContext"/>'s lists hold what this frame draws.</summary>
public struct DrawListsFilled { }

/// <summary>The context has this frame's view and its targets.</summary>
public struct FrameOpen { }
/// <summary><see cref="FrameContext.Motion"/> has begun and knows how the listed meshes moved.</summary>
public struct ObjectsTracked { }
/// <summary>The frame's local lights are sorted into the view's clusters.</summary>
public struct ClustersBuilt { }
/// <summary>The sun's shadow map holds this frame's casters.</summary>
public struct SunShadowsDrawn { }
/// <summary>The local lights' atlas is up to date and the clusters know which light has a row in it.</summary>
public struct LocalShadowsDrawn { }
/// <summary>The scene target is bound with its depth cleared and the sky in it: opaque surfaces can be drawn.</summary>
public struct SceneOpen { }
/// <summary>The opaque meshes are in the scene, which is still bound with the surface target beside it.</summary>
public struct OpaqueDrawn { }
/// <summary>The surface target can be read (<see cref="ScreenSpaceAmbientOcclusion.Surfaces"/>) and the scene alone is bound.</summary>
public struct SurfaceDepthReady { }
/// <summary>The frame's particles are made, moved and in order: their cards can be drawn.</summary>
public struct ParticlesMoved { }
/// <summary>The water is in the scene and in <see cref="ScreenSpaceAmbientOcclusion.Surfaces"/>.</summary>
public struct WaterDrawn { }
/// <summary>All of the scene is drawn.</summary>
public struct SceneDrawn { }
/// <summary><see cref="FrameContext.Shown"/> is the scene smoothed over time.</summary>
public struct SceneResolved { }
/// <summary>The picture is in <see cref="FrameContext.Output"/>, which is bound.</summary>
public struct FrameShown { }
