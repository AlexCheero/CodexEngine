# Artists

An artist gets one program, `CodexHub`: GET THE LATEST, OPEN THE EDITOR, PLAY, SEND. No compiler, no engine checkout, no command line.

## For the artist

Once:

1. Open the shared folder, then `CodexHub`, and start `CodexHub.exe`.
2. Choose the game, `SET UP AND OPEN THE EDITOR`. It gets all that is missing. Windows asks for permission to install Git and Microsoft's runtime, and a browser opens to sign in to GitHub.
3. Only if you import `.fbx` or `.blend`: install Blender.

Every day:

1. `GET THE LATEST`.
2. Save models, textures and sounds into the game's `Art` folder (`SHOW THE ART FOLDER`).
3. `OPEN THE EDITOR`: import them, place them, make prefabs, materials, particles. Save.
4. `PLAY` to see it in the game.
5. Write a few words about what you did, `SEND`. Then `OPEN THE PAGE FOR THE TEAM`, and press the green button there.

| It says | Do |
| --- | --- |
| somebody is working on it: ask them first | two people cannot change one texture or model at the same time. Yours is not lost; talk to them |
| You and somebody else both changed ... | nothing was lost. Ask a programmer |
| CodexEditor.exe is running: close it first | save, close the editor, and get the latest again |
| The team has newer code than this bundle | go on working; ask a programmer to publish |

## For the developer

Once:

1. A folder the artists see: a network drive, or one synchronised by OneDrive, Dropbox or the like.
2. `"Bundles": "<that folder>"` in `codex.workspace.json`, or `--to <folder>` each time.
3. `codex hub --to <folder>` puts `CodexHub` there. Do it again when `Tools/Hub` or `Tools/Codex` changed.
4. Each artist needs write access to the game's repository on GitHub.

When artists should get new programs (code, components, an engine update):

```
codex publish Kite --note "Doors open now"
```

It builds the pushed commit with the engine it **pins**, whatever this PC is linked to, and puts a zip into the shared folder. The three newest are kept.
Changes of art alone need no new bundle: artists get them from the repository.

When an artist sent something: it is a branch `art/<name>`. Look at it, merge its pull request, any way you like (squash too). Their next
GET THE LATEST brings it back to them.

An artist who works in the repository itself, with the engine and without bundles, double-clicks `Edit.cmd` in the game's folder: it gets the engine and .NET, builds, and
opens the editor (`Docs/Editor.md`, "What is got by itself"). `PLAY` there builds the game.

## How it works

- **The repository** brings what is in git. The artist's copy has no `Engine` folder.
- **The bundle** brings what git ignores: the game's build, the editor, imported content and baked scenes. It never writes over a file that is in git.
- **Only art is sent**: `Content` and the folders in `Sources`. A change to code stays on the artist's PC.
- **Their work is committed before anything is merged into it.** A merge that fails is undone.
- **Newer code than the bundle** is not taken, for the programs would not fit it: art is taken up to the first commit that changed code.
- **Locks.** A changed file that is in Git LFS is locked for the artist on the server, and freed once the team has merged it. A server without locks is said so, and the work goes on.
  Developers' own git does not look at these locks unless `git config lfs.locksverify true` is set.
- `codex artist latest|status|submit <game> --to <folder>` does the same without the window.

## Limits

- Windows only, as the editor. The window is `Tools/Hub`; what it does is `Tools/Codex/ArtistGame.cs`, so another window can be put in front of it.
- Two people changing one scene file or prefab: git merges them when the places are apart, else a programmer has to. Split a large scene into layers.
- Everyone in the shared folder can replace a program that others then start: give write access to those only who publish.
- GitHub counts LFS storage and traffic against the account's quota; each version of a file counts whole.
- A bundle has the content the build makes, whole. A game whose program copies its content beside itself sends it twice: read `Content` from the project's
  folder in a development build, as the template does.
