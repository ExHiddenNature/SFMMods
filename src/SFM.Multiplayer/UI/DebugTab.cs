using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.Scripts.InGame;
using UnityEngine;
using UnityEngine.UI;
using UniverseLib.UI;
using UniverseLib.UI.Models;
using Color = UnityEngine.Color;

namespace SFM.Multiplayer.UI;

public class DebugTab
{
	public GameObject Root { get; }

	private bool IsInGame => PlayerController.Instance != null && InGameManager.Instance?.CurrentStageController != null;

	private GameObject _inGameWarningBox = null!;
	private ButtonRef _btnSpawnDefaultPlayer = null!;
	private ButtonRef _btnRemoveOldestPlayer = null!;
	private ButtonRef _btnApplyCurrent = null!;
	private ButtonRef _btnDumpCurrent = null!;

	private float _updateTimer;
	private bool? _lastInGame;

	public DebugTab(GameObject parent)
	{
		Root = UIFactory.CreateVerticalGroup(parent, "DebugTab", true, true, true, true, 8, new Vector4(10, 10, 10, 10), UIHelpers.PanelBgColor);
		UIFactory.SetLayoutElement(Root, flexibleWidth: 9999, flexibleHeight: 9999);

		Text header = UIFactory.CreateLabel(Root, "TestHeaderLabel", "Test Controls", TextAnchor.MiddleCenter, UIHelpers.AccentCyan, true, 15);
		UIFactory.SetLayoutElement(header.gameObject, minHeight: 25, flexibleWidth: 9999);

		// In-Game Warning Banner
		_inGameWarningBox = UIFactory.CreateVerticalGroup(Root, "InGameWarningBox", true, true, true, true, 4, new Vector4(8, 6, 8, 6), new Color(0.28f, 0.22f, 0.08f, 0.92f));
		UIFactory.SetLayoutElement(_inGameWarningBox, minHeight: 46, flexibleWidth: 9999);

		var warnLabel = UIFactory.CreateLabel(_inGameWarningBox, "WarnLabel",
			"<color=#F3CC4D><b>Debug actions unavailable in Main Menu.</b>\nPlease load or start a game save first.</color>",
			TextAnchor.MiddleCenter, Color.white, true, 12);
		UIFactory.SetLayoutElement(warnLabel.gameObject, flexibleWidth: 9999, flexibleHeight: 9999);

		_btnSpawnDefaultPlayer = UIFactory.CreateButton(Root, "SpawnPlayer", "Spawn Player", new Color(0.2f, 0.5f, 0.2f));
		UIFactory.SetLayoutElement(_btnSpawnDefaultPlayer.GameObject, minHeight: 30, flexibleWidth: 9999);
		_btnSpawnDefaultPlayer.OnClick += () =>
		{
			if (!IsInGame)
			{
				Plugin.Log.LogWarning("[DebugTab] Cannot spawn player outside of game.");
				return;
			}
			// TODO: Implement this, creates a new default player, no custom clothing, body settings, or anything
			Plugin.Log.LogInfo("[DebugTab] Spawn Player clicked");
		};

		_btnRemoveOldestPlayer = UIFactory.CreateButton(Root, "RemoveOldestPlayer", "Remove Oldest Player", new Color(0.5f, 0.2f, 0.2f));
		UIFactory.SetLayoutElement(_btnRemoveOldestPlayer.GameObject, minHeight: 30, flexibleWidth: 9999);
		_btnRemoveOldestPlayer.OnClick += () =>
		{
			if (!IsInGame)
			{
				Plugin.Log.LogWarning("[DebugTab] Cannot remove player outside of game.");
				return;
			}
			// TODO: Implement this, remove the oldest fake player we created
			Plugin.Log.LogInfo("[DebugTab] Remove Oldest Player clicked");
		};

		_btnApplyCurrent = UIFactory.CreateButton(Root, "ApplyCurrent", "Apply current to random player", new Color(0.2f, 0.3f, 0.6f));
		UIFactory.SetLayoutElement(_btnApplyCurrent.GameObject, minHeight: 30, flexibleWidth: 9999);
		_btnApplyCurrent.OnClick += () =>
		{
			if (!IsInGame)
			{
				Plugin.Log.LogWarning("[DebugTab] Cannot apply customization outside of game.");
				return;
			}
			// TODO: Implement this, takes our current clothes, body settings, etc the same way the networking system would and applies it to a random dummy player, the same way the networking system would
			Plugin.Log.LogInfo("[DebugTab] Apply current to random player clicked");
		};

		_btnDumpCurrent = UIFactory.CreateButton(Root, "DumpCurrent", "Dump your current body, cosplays, etc", new Color(0.2f, 0.3f, 0.6f));
		UIFactory.SetLayoutElement(_btnDumpCurrent.GameObject, minHeight: 30, flexibleWidth: 9999);
		_btnDumpCurrent.OnClick += () =>
		{
			if (!IsInGame)
			{
				Plugin.Log.LogWarning("[DebugTab] Cannot dump customization outside of game.");
				return;
			}
			// TODO: Implement this, simply log to the console
			Plugin.Log.LogInfo("[DebugTab] Dump current body/cosplay clicked");
		};

		Refresh();
	}

	public void Update()
	{
		_updateTimer += Time.deltaTime;
		if (_updateTimer < 0.25f)
			return;
		_updateTimer = 0f;

		Refresh();
	}

	public void Refresh()
	{
		bool inGame = IsInGame;
		if (_inGameWarningBox.activeSelf == inGame)
			_inGameWarningBox.SetActive(!inGame);

		if (_lastInGame != inGame)
		{
			_lastInGame = inGame;
			_btnSpawnDefaultPlayer.ButtonText.text = inGame ? "Spawn Player" : "[In Game Only] Spawn Player";
			_btnRemoveOldestPlayer.ButtonText.text = inGame ? "Remove Oldest Player" : "[In Game Only] Remove Oldest Player";
			_btnApplyCurrent.ButtonText.text = inGame ? "Apply current to random player" : "[In Game Only]";
			_btnDumpCurrent.ButtonText.text = inGame ? "Dump your current body, cosplays, etc" : "[In Game Only]";

			_btnSpawnDefaultPlayer.Component.interactable = inGame;
			_btnRemoveOldestPlayer.Component.interactable = inGame;
			_btnApplyCurrent.Component.interactable = inGame;
			_btnDumpCurrent.Component.interactable = inGame;
		}
	}
}
