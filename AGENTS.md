Agents: `Docs/AgentGuide.md` says where things are, how to build and test, which calls to use and which document covers what. Read it
before a first change here. The rules below win over it.

# Components

- Pass components by `ref` or `in`. Read them from the world with `ref` or `ref readonly`, as in `ref var pose = ref world.Get<Pose>(id);`.
- Copy a component only when it is a reference type, or when the copy is the point, such as a snapshot handed to a worker.
- Keep components unmanaged where it makes sense: numbers, `Entity` handles, catalog indices and resource handles instead of object references.

# Shared features go in the engine

- While working on any game that uses this engine, always implement a game-agnostic feature here, in the engine, and
  have the game use it from here. That way every project gets it.
- A feature is game-agnostic when another game could use it without this game's rules, content or names: a renderer
  effect, a path search, an input or UI helper, an editor tool, a content importer. Only the game's own rules, data,
  tuning and content stay in the game.
- When a feature is part generic and part specific, split it: the mechanism goes in the engine, and the game passes in
  its numbers, assets and rules through components, services or data files.
- Before writing one, check whether the engine already has it, or has something close to extend.
- When a change needs a generic piece that already sits in a game's code, move it here and make the game use the
  engine's version; don't copy it. If the move is too big for the task, leave it and name it in the report.
- Engine code never names a game or depends on its code or content. A change to a public API or behaviour keeps the
  other games working, or the report says what they must change.

# Modularity

- Every new engine feature should be replaceable without editing game code. Before adding one, read section 1 of
  `Docs/Modularity.md` and build it with the three mechanisms the engine already has:
  - behaviour is a system listed in a pipeline asset, so a game swaps it by changing the list;
  - shared objects are services reached with `world.Service<T>()`, set by the game at setup;
  - a backend sits behind the engine's own public types, so another assembly can implement the same names.
- The contract of a feature is its components and its public types. Other features read those, never the feature's
  internals: a consumer must keep working when another system fills the same components.
- No type of a backend library (Jolt, Vulkan, SDL, OpenAL, Gum, BRUTAL) in a public signature outside the project
  that wraps it.
- Do not add an interface in front of a subsystem, or run-time plug-in loading, to get this: hot paths use concrete
  types (`Docs/Modularity.md`, section 8).
- Keep references one way: `CodexECS` <- `CodexNetworking`, `Runtime` <- `Rendering`, `Ui`, `Editor`. A simulation
  type never names a rendering or framework type. The editor holds no game code: what it knows of a game comes from
  the game's assemblies and data files.
- When a feature cannot be made replaceable at a reasonable cost, say so in its doc and name what stands in the way.

# ECS-first games

- Before porting a game to ECS-first, or writing systems, components or netcode in one, read `Docs/EcsFirstPlaybook.md`: where state goes, `ref` / `in`, cached reference types, parallel work, events, networking, the port procedure and the acceptance gates.
