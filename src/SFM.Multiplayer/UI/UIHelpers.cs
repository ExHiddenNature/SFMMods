using UniverseLib;
using UniverseLib.UI.Models;
using Color = UnityEngine.Color;

namespace SFM.Multiplayer.UI;

public static class UIHelpers
{
	public static readonly Color PanelBgColor = new(0.11f, 0.11f, 0.13f, 0.96f);
	public static readonly Color HeaderBgColor = new(0.16f, 0.16f, 0.19f);
	public static readonly Color ElementBgColor = new(0.18f, 0.18f, 0.22f);
	public static readonly Color ElementActiveBgColor = new(0.25f, 0.25f, 0.32f);
	public static readonly Color ButtonNormalColor = new(0.22f, 0.22f, 0.27f);
	public static readonly Color ButtonHighlightColor = new(0.32f, 0.32f, 0.38f);
	public static readonly Color ButtonPressedColor = new(0.15f, 0.15f, 0.18f);

	public static readonly Color SuccessGreen = new(0.25f, 0.85f, 0.45f);
	public static readonly Color WarningYellow = new(0.95f, 0.8f, 0.3f);
	public static readonly Color DangerRed = new(0.9f, 0.3f, 0.3f);
	public static readonly Color AccentBlue = new(0.38f, 0.65f, 0.98f);
	public static readonly Color AccentCyan = new(0.25f, 0.85f, 0.85f);
	public static readonly Color TextMuted = new(0.65f, 0.65f, 0.7f);

	public static void SetButtonState(ButtonRef btn, bool isActive)
	{
		var color = isActive ? ButtonHighlightColor : ButtonNormalColor;
		RuntimeHelper.SetColorBlock(btn.Component, color, color * 1.2f, color * 0.8f);
	}
}
