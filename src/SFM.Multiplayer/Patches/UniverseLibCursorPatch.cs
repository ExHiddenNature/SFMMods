using HarmonyLib;
using UniverseLib.Input;

namespace SFM.Multiplayer.Patches;

/// <summary>
/// Disables UniverseLib's CursorUnlocker loop which overrides Cursor.visible and Cursor.lockState
/// at WaitForEndOfFrame() even when Force_Unlock_Mouse is false.
/// </summary>
[HarmonyPatch(typeof(CursorUnlocker), "UpdateCursorControl")]
public static class UniverseLibCursorPatch
{
	[HarmonyPrefix]
	public static bool Prefix()
	{
		// Completely skip UniverseLib's UpdateCursorControl.
		// UniverseLib must not touch Cursor.lockState, Cursor.visible, or EventSystem.
		return false;
	}
}

[HarmonyPatch(typeof(CursorUnlocker), "Prefix_set_lockState")]
public static class UniverseLibCursorLockStatePatch
{
	[HarmonyPrefix]
	public static bool Prefix()
	{
		// Bypass UniverseLib's setter prefix
		return false;
	}
}

[HarmonyPatch(typeof(CursorUnlocker), "Prefix_set_visible")]
public static class UniverseLibCursorVisiblePatch
{
	[HarmonyPrefix]
	public static bool Prefix()
	{
		// Bypass UniverseLib's setter prefix
		return false;
	}
}
