using Gum.DataTypes;
using Gum.DataTypes.Serialization;
using Gum.GueDeriving;
using Gum.Managers;
using Gum.Wireframe;
using GumRuntime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using RenderingLibrary;
using RenderingLibrary.Graphics;

namespace CodexEngine.Ui;

/// <summary>Where an element of a screen lies, in canvas units.</summary>
public record struct UiPlace(float Left, float Top, float Width, float Height, bool Visible, bool Turned)
{
    public readonly bool Holds(float x, float y) => x >= Left && x < Left + Width && y >= Top && y < Top + Height;
}

/// <summary>
/// One screen or component of a Gum project as the game would draw it, for a tool that edits it: it takes the element's text
/// instead of its file, tells where each instance came to lie, and draws into a target at any scale. It has no input and shows
/// no other screens. Like <see cref="UiHost"/> it owns Gum for the process: a program has one or the other.
/// </summary>
public sealed class UiStage : IDisposable
{
    readonly Game game;
    readonly GumProjectSave project;
    readonly List<(string Name, GraphicalUiElement Visual)> parts = new();
    GraphicalUiElement root;
    bool stale;

    static global::Gum.GumService Service => UiHost.Service;

    /// <param name="project">The absolute path of the <c>.gumx</c>.</param>
    public UiStage(Game game, string project)
    {
        this.game = game;
        this.project = Service.Initialize(game, project) ?? throw new InvalidDataException($"{project} is no Gum project");
        Renderer.TextureFilter = TextureFilter.Linear;
    }

    /// <summary>
    /// Puts an element's text in the place of what the project has, for it and for every element that uses it. What is shown
    /// changes with <see cref="Show"/>.
    /// </summary>
    public void Take(bool screen, string name, string text)
    {
        if (screen)
        {
            var read = GumFileSerializer.DeserializeElementSave<ScreenSave>(text, project.Version);
            project.Screens.RemoveAll(s => s.Name == name);
            project.Screens.Add(read);
        }
        else
        {
            var read = GumFileSerializer.DeserializeElementSave<ComponentSave>(text, project.Version);
            project.Components.RemoveAll(c => c.Name == name);
            project.Components.Add(read);
        }
        stale = true;
    }

    /// <summary>Builds an element and shows it in place of the last one, in one of its states (no category: as it is by default).</summary>
    public void Show(bool screen, string name, float width, float height, string category = null, string state = null)
    {
        Clear();
        if (stale)
        {
            project.Initialize(tolerateMissingDefaultStates: true);
            project.ApplyAllVariableReferences();
            stale = false;
        }
        ElementSave save = screen ? project.Screens.Find(s => s.Name == name) : project.Components.Find(c => c.Name == name);
        if (save == null) throw new InvalidDataException($"the project has no {(screen ? "screen" : "component")} {name}");
        SystemManagers.Default.Renderer.Camera.Zoom = 1;
        Service.CanvasWidth = width; Service.CanvasHeight = height;
        Service.Root.UpdateLayout();
        root = save.ToGraphicalUiElement(SystemManagers.Default, false);
        if (category is { Length: > 0 }) root.ApplyState(category, state);
        root.AddToRoot();
        root.UpdateLayout();
        foreach (var part in root.ContainedElements)
            if (part.Tag is InstanceSave instance) parts.Add((instance.Name, part));
    }

    public void Clear()
    {
        parts.Clear();
        if (root == null) return;
        root.RemoveFromRoot();
        root.RemoveFromManagers();
        root = null;
    }

    GraphicalUiElement Visual(string name)
    {
        if (string.IsNullOrEmpty(name)) return root;
        foreach (var part in parts) if (part.Name == name) return part.Visual;
        return null;
    }

    static UiPlace PlaceOf(GraphicalUiElement e)
    {
        bool visible = true, turned = false;
        for (var at = e; at != null; at = at.Parent as GraphicalUiElement) { visible &= at.Visible; turned |= at.Rotation != 0; }
        return new(e.AbsoluteLeft, e.AbsoluteTop, e.GetAbsoluteWidth(), e.GetAbsoluteHeight(), visible, turned);
    }

    /// <summary>Where an instance of the shown element lies; no name: the element itself.</summary>
    public bool Place(string name, out UiPlace place)
    {
        place = default;
        if (Visual(name) is not { } it) return false;
        place = PlaceOf(it);
        return true;
    }

    /// <summary>The place an instance's own numbers count from: its parent's, or the canvas.</summary>
    public UiPlace Around(string name) => Visual(name)?.Parent is GraphicalUiElement parent && parent != Service.Root ? PlaceOf(parent)
        : new(0, 0, Service.CanvasWidth, Service.CanvasHeight, true, false);

    /// <summary>The instances under a point, the one drawn last first.</summary>
    public void Pick(float x, float y, List<string> into)
    {
        into.Clear();
        for (int i = parts.Count - 1; i >= 0; i--)
        {
            // (what is inside another is drawn over it, wherever it stands in the file)
            if (PlaceOf(parts[i].Visual) is not { Visible: true } place || !place.Holds(x, y)) continue;
            int at = 0, depth = Depth(parts[i].Visual);
            while (at < into.Count && Depth(Visual(into[at])) >= depth) at++;
            into.Insert(at, parts[i].Name);
        }
    }

    static int Depth(GraphicalUiElement e) { int depth = 0; while ((e = e.Parent as GraphicalUiElement) != null) depth++; return depth; }

    /// <summary>Changes a number, a text or a yes or no of what is shown only, until it is built again: for a drag.</summary>
    public void Set(string name, string variable, object value)
    {
        if (Visual(name) is not { } it) return;
        it.SetProperty(variable, value);
        root.UpdateLayout();
    }

    /// <summary>A text has no font of its size and style in the project's font cache: the Gum tool bakes it, or the game has <see cref="UiFonts"/>.</summary>
    public bool LacksFont(string name) => Visual(name) is TextRuntime text && (text.BitmapFont == null || text.BitmapFont == RenderingLibrary.Graphics.Text.DefaultBitmapFont);

    /// <summary>Draws into the target, with a point of the canvas at its corner and <paramref name="zoom"/> pixels to a canvas unit.</summary>
    public void Draw(RenderTarget2D target, float left, float top, float zoom, Color back)
    {
        var device = game.GraphicsDevice;
        var before = device.GetRenderTargets();
        device.SetRenderTarget(target);
        device.Clear(back);
        var camera = SystemManagers.Default.Renderer.Camera;
        camera.X = left; camera.Y = top; camera.Zoom = zoom;
        if (root != null) UiHost.DrawService(device);
        device.SetRenderTargets(before);
    }

    public void Dispose()
    {
        Clear();
        Service.Uninitialize();
    }
}
