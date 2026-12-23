using Avalonia.Input;

namespace Modal.UI.Controls;

/// <summary>The key that goes with a letter for a shortcut: ⌘ on a Mac, Ctrl everywhere else.</summary>
public static class CommandKey
{
    public static KeyModifiers Modifier { get; } = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    public static KeyGesture Copy { get; } = new(Key.C, Modifier);
    public static KeyGesture SelectAll { get; } = new(Key.A, Modifier);
    public static KeyGesture Save { get; } = new(Key.S, Modifier);

    public static bool IsHeld(KeyModifiers modifiers) => modifiers.HasFlag(Modifier);
}
