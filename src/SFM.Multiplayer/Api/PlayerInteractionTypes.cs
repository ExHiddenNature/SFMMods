using System;

namespace SFM.Multiplayer.Api;

/// <summary>
/// Context passed to registered player interaction providers when evaluating options for a nearby remote player.
/// Sealed so future versions can add read-only properties without breaking existing external mods.
/// </summary>
public sealed class PlayerInteractionContext
{
    public IMultiplayerPlayer Target { get; }
    public IMultiplayerPlayer LocalPlayer { get; }

    internal PlayerInteractionContext(IMultiplayerPlayer target, IMultiplayerPlayer localPlayer)
    {
        Target = target;
        LocalPlayer = localPlayer;
    }
}

/// <summary>
/// Option shown in the native interact menu (<c>InteractMenuPanelView</c>).
/// </summary>
public sealed class InteractMenuOption
{
    public string Label { get; }
    public Action OnSelect { get; }
    public int Priority { get; }

    public InteractMenuOption(string label, Action onSelect)
        : this(label, onSelect, 0)
    {
    }

    public InteractMenuOption(string label, Action onSelect, int priority)
    {
        if (string.IsNullOrWhiteSpace(label))
            throw new ArgumentException("Option label cannot be null or whitespace.", nameof(label));

        Label = label;
        OnSelect = onSelect ?? throw new ArgumentNullException(nameof(onSelect));
        Priority = priority;
    }
}
