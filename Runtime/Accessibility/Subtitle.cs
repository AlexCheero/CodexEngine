using CodexECS;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Accessibility;

/// <summary>
/// A line being spoken: on an entity of its own for as long as it should show. Whoever speaks makes it (a timeline, a game's
/// voices), <see cref="SubtitleSystem"/> takes up those that are there, and nothing else has to be told when one goes.
/// </summary>
[NotAuthored]
public struct Subtitle : IComponent
{
    /// <summary>The line's key in the game's text table (or the text itself), and the speaker's; empty: nobody is named.</summary>
    public Symbol Text, Speaker;
    /// <summary>Seconds it stays in all, and how far into it is; <see cref="Length"/> 0: until whoever made it deletes it.</summary>
    public float Length, Time;
    /// <summary>Who speaks in the world, or null.</summary>
    public Entity Source;
    /// <summary>It is a sound told in words (a door, a siren), shown only with captions on.</summary>
    public bool Caption;
}
