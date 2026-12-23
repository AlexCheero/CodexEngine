namespace CodexEngine.InputActions;

/// <summary>What a rebinding screen waits for.</summary>
public enum RebindState : byte
{
    /// <summary>For what is held to be let go of: the press that asked for it.</summary>
    Settling,
    /// <summary>For the player to press something.</summary>
    Listening,
    /// <summary>The control is used already (<see cref="InputRebind.Conflicts"/>): <see cref="InputRebind.Resolve"/> it.</summary>
    Conflict,
    Done,
    Cancelled
}

/// <summary>What to do with the others that use a control.</summary>
public enum RebindConflict : byte
{
    /// <summary>Ask: <see cref="RebindState.Conflict"/>.</summary>
    Ask,
    /// <summary>They get the control that was here.</summary>
    Swap,
    /// <summary>They are left without.</summary>
    Replace,
    /// <summary>Both keep it.</summary>
    Share
}

/// <summary>Another binding that uses a control.</summary>
public readonly record struct InputUse(InputAction Action, int Slot, InputPart Part);

/// <summary>
/// Changes one binding (or one part of it: the W of WASD) to the next thing the player presses. Make it, <see cref="Update"/> it
/// every frame in place of the player's own input until it <see cref="IsOver"/>, then save the set's changes.
/// </summary>
public sealed class InputRebind
{
    readonly InputActionSet set;
    readonly bool fromPad;
    readonly List<InputUse> conflicts = new();
    InputControl held;

    public InputAction Action { get; }
    public int Slot { get; }
    public InputPart Part { get; }
    /// <summary>Gives up. None: only <see cref="Cancel"/> does.</summary>
    public InputControl CancelWith { get; init; } = InputControl.Escape;
    /// <summary>Takes this binding's control away. None: nothing does.</summary>
    public InputControl ClearWith { get; init; }
    public RebindConflict WhenUsed { get; init; } = RebindConflict.Ask;
    /// <summary>Ctrl, Shift or Alt held with a key become part of the binding; let go of alone, they are the key itself.</summary>
    public bool Combinations { get; init; }
    /// <summary>The gamepad to listen to, below 0 any.</summary>
    public int Pad { get; init; } = -1;
    public RebindState State { get; private set; } = RebindState.Settling;
    public bool IsOver => State is RebindState.Done or RebindState.Cancelled;
    /// <summary>What was pressed.</summary>
    public InputBinding Chosen { get; private set; }
    /// <summary>The last thing pressed that cannot be bound here (a wheel's click to what must be held), to say so.</summary>
    public InputControl Refused { get; private set; }
    public IReadOnlyList<InputUse> Conflicts => conflicts;

    /// <param name="slot">The binding; the number of bindings adds one.</param>
    /// <param name="fromPad">Listens to gamepads rather than the keyboard and mouse. Left out: as the binding is now.</param>
    public InputRebind(InputActionSet set, InputAction action, int slot, InputPart part = InputPart.Control, bool? fromPad = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(slot, action.Now.Length);
        this.set = set; Action = action; Slot = slot; Part = part;
        this.fromPad = fromPad ?? (slot < action.Now.Length && action.Now[slot].Device == InputDevice.Gamepad);
    }

    InputBinding Was => Slot < Action.Now.Length ? Action.Now[Slot] : new InputBinding();

    public void Cancel() { if (!IsOver) State = RebindState.Cancelled; }

    public void Update(InputFrame frame)
    {
        if (State == RebindState.Settling) { if (!frame.AnyDown()) State = RebindState.Listening; return; }
        if (State != RebindState.Listening) return;
        if (CancelWith != 0 && frame.WentDown(CancelWith)) { State = RebindState.Cancelled; return; }
        if (ClearWith != 0 && frame.WentDown(ClearWith)) { Choose(Was.Put(Part, InputControl.None) with { With = 0, WithToo = 0 }); return; }
        // A modifier alone is known for one when it is let go of.
        if (held != 0 && !frame.Down(held)) { var alone = held; held = 0; Offer(alone, frame, false); return; }
        var pressed = Pressed(frame);
        if (pressed == 0) return;
        if (Combinations && Part == InputPart.Control && pressed.IsModifier()) { held = pressed; return; }
        Offer(pressed, frame, Combinations && Part == InputPart.Control);
    }

    InputControl Pressed(InputFrame frame)
    {
        int from = fromPad ? 512 : 1, until = fromPad ? 550 : 272;
        for (int c = from; c < until; c++)
        {
            var control = (InputControl)c;
            if (!frame.WentDown(control, Pad)) continue;
            // A stick pushed is the stick, for an action that is one; for a part of one it can only be pushed the part's way.
            if (control is InputControl.PadLeftStickX or InputControl.PadLeftStickY && Action.Kind == InputKind.Stick && Part == InputPart.Control) return InputControl.PadLeftStick;
            if (control is InputControl.PadRightStickX or InputControl.PadRightStickY && Action.Kind == InputKind.Stick && Part == InputPart.Control) return InputControl.PadRightStick;
            return control;
        }
        return 0;
    }

    void Offer(InputControl control, InputFrame frame, bool combined)
    {
        bool twoWay = control is >= InputControl.PadLeftStickX and <= InputControl.PadRightStickY;
        // (a stick's axis goes both ways, so it is neither a button nor one part)
        if (Action.Steady && control.IsPulse() || twoWay && (Action.Kind == InputKind.Button || Part != InputPart.Control)) { Refused = control; return; }
        Refused = 0;
        held = 0;
        var chosen = Was.Put(Part, control);
        if (Part == InputPart.Control)
        {
            chosen = chosen with { Up = 0, Down = 0, Left = 0, Right = 0, With = 0, WithToo = 0 };
            if (combined)
                for (var m = InputControl.LeftShift; m <= InputControl.RightAlt; m++)
                    if (frame.Down(m)) { if (chosen.With == 0) chosen.With = m; else if (chosen.WithToo == 0) chosen.WithToo = m; }
        }
        else chosen.Control = 0;
        Choose(chosen);
    }

    void Choose(InputBinding chosen)
    {
        Chosen = chosen;
        FindUses(set, Action, Slot, chosen[Part], chosen.With, chosen.WithToo, conflicts);
        // (its own other parts: W for both up and down)
        for (var p = InputPart.Up; p <= InputPart.Right; p++) if (p != Part && Part != InputPart.Control && chosen[p] != 0 && chosen[p] == chosen[Part]) conflicts.Add(new(Action, Slot, p));
        if (conflicts.Count > 0 && WhenUsed == RebindConflict.Ask) { State = RebindState.Conflict; return; }
        Finish(WhenUsed);
    }

    /// <summary>Answers a <see cref="RebindState.Conflict"/>; Ask goes back to listening.</summary>
    public void Resolve(RebindConflict how)
    {
        if (State != RebindState.Conflict) return;
        if (how == RebindConflict.Ask) { conflicts.Clear(); State = RebindState.Settling; return; }
        Finish(how);
    }

    void Finish(RebindConflict how)
    {
        var was = Was;
        set.Bind(Action, Slot, Chosen);
        if (how is RebindConflict.Swap or RebindConflict.Replace)
            foreach (var use in conflicts)
            {
                var other = use.Action.Now[use.Slot];
                var given = how == RebindConflict.Swap ? was[Part] : InputControl.None;
                // (what must be held cannot be given a wheel's click)
                if (use.Action.Steady && given.IsPulse() || use.Action.Kind != InputKind.Stick && given.IsStick()) given = 0;
                other = other.Put(use.Part, given);
                if (use.Part == InputPart.Control) other = how == RebindConflict.Swap && given != 0 ? other with { With = was.With, WithToo = was.WithToo } : other with { With = 0, WithToo = 0 };
                set.Bind(use.Action, use.Slot, other);
            }
        State = RebindState.Done;
    }

    /// <summary>
    /// The other bindings that have a control, with the same held keys, in the action's own map and in those that may be on
    /// with it: of the same order, or when neither covers the other.
    /// </summary>
    public static void FindUses(InputActionSet set, InputAction action, int slot, InputControl control, InputControl with, InputControl withToo, List<InputUse> uses)
    {
        uses.Clear();
        if (control == 0) return;
        foreach (var other in set.Actions)
        {
            InputMap a = action.Map, b = other.Map;
            if (a != b && (a.Covers && a.Order > b.Order || b.Covers && b.Order > a.Order)) continue;
            for (int i = 0; i < other.Now.Length; i++)
            {
                if (other == action && i == slot) continue;
                ref readonly var binding = ref other.Now[i];
                if (!(binding.With == with && binding.WithToo == withToo || binding.With == withToo && binding.WithToo == with)) continue;
                for (var p = InputPart.Control; p <= InputPart.Right; p++) if (binding[p] == control) uses.Add(new(other, i, p));
            }
        }
    }
}
