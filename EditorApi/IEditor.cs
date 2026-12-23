using CodexECS;
using CodexEngine.Diagnostics;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.EditorApi;

/// <summary>What an extension reaches of the editor. All of it on the thread that calls the extension.</summary>
public interface IEditor
{
    string ProjectName { get; }
    /// <summary>The folder of codex.project.json, and the content folder; full paths.</summary>
    string Root { get; }
    string Content { get; }
    ComponentCatalog Components { get; }
    PrefabLibrary Prefabs { get; }
    /// <summary>The prefab or scene that is open and shown last, or null.</summary>
    IEditorDocument Document { get; }
    /// <summary>A line at the bottom of the window.</summary>
    void Say(string line, bool bad = false);
    /// <summary>Shows a prefab by its key.</summary>
    void OpenPrefab(string key);
    /// <summary>Something of the extension's own kept for this project between runs, outside the game's files; a new one when there is none.</summary>
    T Kept<T>(string name) where T : new();
    void Keep<T>(string name, T value);
}

/// <summary>An open prefab or scene. Changes go through it, so that they are undone, saved and marked like those made by hand.</summary>
public interface IEditorDocument
{
    string Key { get; }
    bool IsScene { get; }
    /// <summary>The entities as edited. For reading: what is written into it directly is not saved.</summary>
    EcsWorld World { get; }
    int Root { get; }
    /// <summary>The entity picked last, and all that are.</summary>
    int Selected { get; }
    IReadOnlyList<int> Picked { get; }
    /// <summary>All entities that are loaded, the root first.</summary>
    IEnumerable<int> All();
    string TitleOf(int entity);
    void Select(int entity);
    /// <summary>Adds the component or writes over it. Where the entity lies on a locked layer nothing is done, and the editor says so.</summary>
    void Set<T>(int entity, in T value) where T : struct, IComponent;
    void Remove<T>(int entity) where T : struct, IComponent;
    /// <summary>Makes an entity under another, empty or a prefab, and returns it. It is then the selected one. 0: the layer is locked.</summary>
    int Add(int parent, string prefab = null);
}

/// <summary>
/// The controls of a panel, each a call a frame that draws it and returns what was done to it. They stand below each other; after
/// <see cref="Columns"/> the next ones stand side by side.
/// </summary>
public interface IEditorControls
{
    /// <summary>A key is typed into a control: the panel's own keys should wait.</summary>
    bool Typing { get; }
    void Label(string text, DebugColor? color = null);
    /// <summary>Text over as many rows as it takes.</summary>
    void Paragraph(string text, DebugColor? color = null);
    void Space();
    void Columns(int count);
    /// <summary>A title that folds what follows; true while it is open.</summary>
    bool Section(string title, string help = null);
    /// <summary>The same, smaller and closed at first.</summary>
    bool Fold(string label);
    bool Button(string label, string help = null, bool on = false, bool enabled = true);
    /// <summary>A row of a list; true when it was clicked.</summary>
    bool Item(string text, bool selected = false, string help = null);
    /// <summary>True when it changed.</summary>
    bool Toggle(string label, ref bool value, string help = null);
    /// <param name="hint">Shown while it is empty. Also what tells it from the panel's other text boxes.</param>
    bool Text(string hint, ref string value);
    /// <summary>A number, dragged or typed.</summary>
    /// <param name="label">Also what tells it from the panel's other numbers.</param>
    bool Number(string label, ref float value, float min = -1e6f, float max = 1e6f, float step = .01f, string help = null);
}
