using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UniverseLib;
using UniverseLib.Runtime;
using UniverseLib.UI;
using UniverseLib.UI.Models;

namespace SFM.Multiplayer.UI;

public class SettingsTab
{
	private static readonly List<string> DefaultHotkeyOptions = new()
	{
		"F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12",
		"BackQuote", "Tab", "CapsLock", "Insert", "Delete", "Home", "End",
		"PageUp", "PageDown", "Pause", "ScrollLock",
		"Minus", "Equals", "Backslash", "LeftBracket", "RightBracket", "Semicolon", "Quote"
	};

	private readonly List<string> _hotkeyOptions = [.. DefaultHotkeyOptions];
	private ButtonRef _rebindBtn = null!;
	private Dropdown _hotkeyDropdown = null!;
	private Text _infoDescLabel = null!;

	public GameObject Root { get; }

	public SettingsTab(GameObject parent)
	{
		Root = UIFactory.CreateVerticalGroup(parent, "SettingsTab", true, true, true, true, 8, new Vector4(10, 10, 10, 10), UIHelpers.PanelBgColor);
		UIFactory.SetLayoutElement(Root, flexibleWidth: 9999, flexibleHeight: 9999);

		// Header
		var header = UIFactory.CreateLabel(Root, "SettingsHeader", "<b>Settings</b>", TextAnchor.MiddleLeft, Color.white, true, 14);
		UIFactory.SetLayoutElement(header.gameObject, minHeight: 24, flexibleWidth: 9999);

		// Toggle Hotkey Row
		var hotkeyRow = UIFactory.CreateHorizontalGroup(Root, "HotkeyRow", false, false, true, true, 8, new Vector4(8, 6, 8, 6), UIHelpers.HeaderBgColor);
		UIFactory.SetLayoutElement(hotkeyRow, minHeight: 36, flexibleWidth: 9999);

		var hotkeyLabel = UIFactory.CreateLabel(hotkeyRow, "HotkeyLabel", "Toggle Hotkey:", TextAnchor.MiddleLeft, Color.white, true, 13);
		UIFactory.SetLayoutElement(hotkeyLabel.gameObject, minWidth: 105, flexibleWidth: 0);

		// Rebind button
		_rebindBtn = UIFactory.CreateButton(hotkeyRow, "RebindBtn", $"[ {Plugin.Hotkey} ]  Click to Rebind", UIHelpers.ButtonNormalColor);
		UIFactory.SetLayoutElement(_rebindBtn.Component.gameObject, minWidth: 180, minHeight: 28, flexibleWidth: 0);
		_rebindBtn.OnClick += OnRebindBtnClicked;

		// Dropdown
		EnsureHotkeyInOptions(Plugin.Hotkey.ToString());
		var dropdownObj = UIFactory.CreateDropdown(hotkeyRow, "HotkeyDropdown", out _hotkeyDropdown, Plugin.Hotkey.ToString(), 12, OnDropdownChanged, _hotkeyOptions.ToArray());
		UIFactory.SetLayoutElement(dropdownObj, minWidth: 110, minHeight: 28, flexibleWidth: 0);
		int initialIdx = _hotkeyOptions.IndexOf(Plugin.Hotkey.ToString());
		if (initialIdx >= 0)
		{
			_hotkeyDropdown.SetValueWithoutNotify(initialIdx);
			_hotkeyDropdown.RefreshShownValue();
		}

		// Reset Button
		var resetBtn = UIFactory.CreateButton(hotkeyRow, "ResetHotkeyBtn", "Reset (F8)", UIHelpers.ButtonNormalColor);
		UIFactory.SetLayoutElement(resetBtn.Component.gameObject, minWidth: 80, minHeight: 28, flexibleWidth: 0);
		resetBtn.OnClick += () =>
		{
			if (UniverseLib.Input.InputManager.Rebinding)
				CancelRebind();
			ApplyHotkey(KeyCode.F8);
		};

		var hintRow = UIFactory.CreateHorizontalGroup(Root, "HintRow", false, false, true, true, 4, new Vector4(8, 2, 8, 2), Color.clear);
		UIFactory.SetLayoutElement(hintRow, minHeight: 20, flexibleWidth: 9999);

		var hotkeyHint = UIFactory.CreateLabel(hintRow, "HotkeyHint", "Click the rebind button and press any key (Esc cancels), or pick from the dropdown.", TextAnchor.MiddleLeft, UIHelpers.TextMuted, true, 11);
		UIFactory.SetLayoutElement(hotkeyHint.gameObject, flexibleWidth: 9999);

		// Info / Instructions Box
		var infoBox = UIFactory.CreateVerticalGroup(Root, "InfoBox", false, false, true, true, 4, new Vector4(8, 8, 8, 8), UIHelpers.ElementBgColor);
		UIFactory.SetLayoutElement(infoBox, minHeight: 90, flexibleWidth: 9999);

		var infoTitle = UIFactory.CreateLabel(infoBox, "InfoTitle", "<b>Information</b>", TextAnchor.MiddleLeft, Color.white, true, 13);
		UIFactory.SetLayoutElement(infoTitle.gameObject, minHeight: 20);

		_infoDescLabel = UIFactory.CreateLabel(infoBox, "InfoDesc", "", TextAnchor.UpperLeft, UIHelpers.TextMuted, true, 12);
		UIFactory.SetLayoutElement(_infoDescLabel.gameObject, flexibleWidth: 9999, flexibleHeight: 9999);
		UpdateInfoDesc();
	}

	private void OnRebindBtnClicked()
	{
		if (UniverseLib.Input.InputManager.Rebinding)
		{
			CancelRebind();
			return;
		}

		_rebindBtn.ButtonText.text = "Press any key... (Esc cancels)";
		RuntimeHelper.SetColorBlock(_rebindBtn.Component, new Color(0.18f, 0.38f, 0.65f), new Color(0.25f, 0.45f, 0.75f), new Color(0.15f, 0.30f, 0.55f));

		UniverseLib.Input.InputManager.BeginRebind((KeyCode kc) =>
		{
			UniverseLib.Input.InputManager.EndRebind();
			if (kc == KeyCode.Escape)
				CancelRebind();
			else
				ApplyHotkey(kc);
		}, null);
	}

	private void CancelRebind()
	{
		if (UniverseLib.Input.InputManager.Rebinding)
			UniverseLib.Input.InputManager.EndRebind();

		_rebindBtn.ButtonText.text = $"[ {Plugin.Hotkey} ]  Click to Rebind";
		RuntimeHelper.SetColorBlock(_rebindBtn.Component, UIHelpers.ButtonNormalColor, UIHelpers.ButtonNormalColor * 1.2f, UIHelpers.ButtonNormalColor * 0.8f);
	}

	private void OnDropdownChanged(int index)
	{
		if (index >= 0 && index < _hotkeyOptions.Count && Enum.TryParse<KeyCode>(_hotkeyOptions[index], true, out var parsedKey) && parsedKey != Plugin.Hotkey)
			ApplyHotkey(parsedKey);
	}

	private void ApplyHotkey(KeyCode newKey)
	{
		CancelRebind();

		Plugin.Hotkey = newKey;
		Plugin.ConfigService.Config.ToggleHotkey = newKey.ToString();
		Plugin.ConfigService.SaveConfig();

		_rebindBtn.ButtonText.text = $"[ {newKey} ]  Click to Rebind";

		EnsureHotkeyInOptions(newKey.ToString());
		int idx = _hotkeyOptions.IndexOf(newKey.ToString());
		if (idx >= 0 && _hotkeyDropdown != null)
		{
			_hotkeyDropdown.SetValueWithoutNotify(idx);
			_hotkeyDropdown.RefreshShownValue();
		}

		UpdateInfoDesc();
		Plugin.Log.LogInfo($"[SettingsTab] Toggle hotkey updated to: {newKey}");
	}

	private void EnsureHotkeyInOptions(string keyName)
	{
		if (!_hotkeyOptions.Contains(keyName))
		{
			_hotkeyOptions.Add(keyName);
			if (_hotkeyDropdown != null)
				_hotkeyDropdown.options.Add(new Dropdown.OptionData(keyName));
		}
	}

	private void UpdateInfoDesc()
	{
		if (_infoDescLabel != null)
		{
			_infoDescLabel.text =
				$"• Press <color=#60A5FA><b>{Plugin.Hotkey}</b></color> at any time to open/close this multiplayer window.\n" +
				"• Keybindings are automatically saved to your configuration file (<i>BepInEx/config/SFM.Multiplayer.json</i>).\n" +
				"• Default hotkey is <b>F8</b>.";
		}
	}

	public void Update()
	{
	}
}
