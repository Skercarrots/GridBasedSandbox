// GameState.cs
// Global flag store for cross-cutting state that multiple systems need to
// read without being wired to each other in the Inspector.

using UnityEngine;

public static class GameState
{
    /// <summary>
    /// True while the in-game IDE panel is open.
    /// </summary>
    public static bool IsIDEOpen { get; set; } = false;

    /// <summary>
    /// True while the in-game Dev Menu is open.
    /// </summary>
    public static bool IsDevMenuOpen { get; set; } = false;

    /// <summary>
    /// True while the Escape Quick Menu is open.
    /// </summary>
    public static bool IsQuickMenuOpen { get; set; } = false;

    /// <summary>
    /// Frame number when a gameplay-blocking UI window was closed, preventing
    /// click/Space/Enter input from leaking into gameplay on the same frame.
    /// </summary>
    public static int LastUICloseFrame { get; set; } = -1;

    /// <summary>
    /// True if any gameplay-blocking UI is currently open or just closed this frame.
    /// </summary>
    public static bool IsAnyUIOpen => IsIDEOpen || IsDevMenuOpen || IsQuickMenuOpen || Time.frameCount == LastUICloseFrame;
}
