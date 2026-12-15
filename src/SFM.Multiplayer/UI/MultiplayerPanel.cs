using System;
using ExposureUnnoticed2.Object3D.IngameManager;
using ExposureUnnoticed2.Scripts.Base;
using ExposureUnnoticed2.Scripts.InGame;
using UnityEngine;
using UnityEngine.UI;
using UniverseLib.UI;
using UniverseLib.UI.Models;
using UniverseLib.UI.Panels;

namespace SFM.Multiplayer.UI;

public class MultiplayerPanel : PanelBase
{
	public override string Name => "Secret Flasher Manaka Multiplayer";
	public override int MinWidth => 460;
	public override int MinHeight => 520;
	public override Vector2 DefaultAnchorMin => new(0.5f, 0.5f);
	public override Vector2 DefaultAnchorMax => new(0.5f, 0.5f);
	public override Vector2 DefaultPosition => new(0f, 0f);
	public override bool CanDragAndResize => true;

	public enum TabType
	{
		Connect,
		Backpack,
		Bans,
		Plugins,
		Debug,
		Settings
	}

	private TabType _currentTab = TabType.Connect;
	private bool _savedCursorVisible;
	private bool _isActiveInitialized;

	private ButtonRef _connectTabBtn = null!;
	private ButtonRef _backpackTabBtn = null!;
	private ButtonRef _bansTabBtn = null!;
	private ButtonRef _pluginsTabBtn = null!;
	private ButtonRef _debugTabBtn = null!;
	private ButtonRef _settingsTabBtn = null!;

	private ConnectTab _connectTab = null!;
	private BackpackTab _backpackTab = null!;
	private BansTab _bansTab = null!;
	private PluginsTab _pluginsTab = null!;
	private DebugTab _debugTab = null!;
	private SettingsTab _settingsTab = null!;

	public MultiplayerPanel(UIBase owner) : base(owner)
	{
	}

	public override void SetActive(bool active)
	{
		bool wasEnabled = Enabled;
		if (_isActiveInitialized && wasEnabled == active)
			return;
		_isActiveInitialized = true;

		if (active && !wasEnabled)
			_savedCursorVisible = CursorController.Instance != null ? CursorController.Instance.IsVisible : Cursor.visible;

		if (!active && UniverseLib.Input.InputManager.Rebinding)
			UniverseLib.Input.InputManager.EndRebind();

		base.SetActive(active);

		try
		{
			UniversalUI.SetUIActive(MyPluginInfo.PLUGIN_GUID, active);
		}
		catch
		{
		}

		SyncCursorState(active);

		if (active)
			RefreshCurrentTab();
	}

	private void SyncCursorState(bool uiActive)
	{
		try
		{
			if (uiActive)
			{
				if (CursorController.Instance != null)
				{
					CursorController.SetVisible(true);
				}
				else
				{
					Cursor.lockState = CursorLockMode.None;
					Cursor.visible = true;
				}
			}
			else
			{
				bool inGame = InGameManager.Instance != null;
				bool shouldBeVisible;

				if (inGame)
				{
					var ui = InGameUiManager.Instance;
					bool gameMenuOpen = ui != null &&
						(ui.IsOpenSomeUi || (ui.basePanelStack != null && ui.basePanelStack.Count > 0));
					shouldBeVisible = gameMenuOpen || _savedCursorVisible;
					_savedCursorVisible = false;
				}
				else
				{
					// At title/main menu, cursor should always be visible
					shouldBeVisible = true;
					_savedCursorVisible = false;
				}

				if (CursorController.Instance != null)
				{
					CursorController.SetVisible(shouldBeVisible);
				}
				else
				{
					Cursor.lockState = shouldBeVisible ? CursorLockMode.None : CursorLockMode.Locked;
					Cursor.visible = shouldBeVisible;
				}
			}
		}
		catch (Exception ex)
		{
			Plugin.Log.LogError($"[MultiplayerPanel] Error syncing cursor state: {ex}");
		}
	}

	protected override void ConstructPanelContent()
	{
		// Tab Button Bar
		var tabBar = UIFactory.CreateHorizontalGroup(ContentRoot, "TabBar", false, false, true, true, 4,
			new Vector4(4, 4, 4, 2), UIHelpers.HeaderBgColor, TextAnchor.MiddleLeft);
		UIFactory.SetLayoutElement(tabBar, minHeight: 32, flexibleWidth: 9999);

		_connectTabBtn = UIFactory.CreateButton(tabBar, "Tab_Connect", "Connect", UIHelpers.ButtonHighlightColor);
		UIFactory.SetLayoutElement(_connectTabBtn.Component.gameObject, minHeight: 28, flexibleWidth: 1);
		_connectTabBtn.OnClick += () => SwitchTab(TabType.Connect);

		_backpackTabBtn = UIFactory.CreateButton(tabBar, "Tab_Backpack", "Backpack", UIHelpers.ButtonNormalColor);
		UIFactory.SetLayoutElement(_backpackTabBtn.Component.gameObject, minHeight: 28, flexibleWidth: 1);
		_backpackTabBtn.OnClick += () => SwitchTab(TabType.Backpack);

		_bansTabBtn = UIFactory.CreateButton(tabBar, "Tab_Bans", "Bans", UIHelpers.ButtonNormalColor);
		UIFactory.SetLayoutElement(_bansTabBtn.Component.gameObject, minHeight: 28, flexibleWidth: 1);
		_bansTabBtn.OnClick += () => SwitchTab(TabType.Bans);

		_pluginsTabBtn = UIFactory.CreateButton(tabBar, "Tab_Plugins", "Plugins", UIHelpers.ButtonNormalColor);
		UIFactory.SetLayoutElement(_pluginsTabBtn.Component.gameObject, minHeight: 28, flexibleWidth: 1);
		_pluginsTabBtn.OnClick += () => SwitchTab(TabType.Plugins);

		_debugTabBtn = UIFactory.CreateButton(tabBar, "Tab_Debug", "Debug", UIHelpers.ButtonNormalColor);
		UIFactory.SetLayoutElement(_debugTabBtn.Component.gameObject, minHeight: 28, flexibleWidth: 1);
		_debugTabBtn.OnClick += () => SwitchTab(TabType.Debug);

		_settingsTabBtn = UIFactory.CreateButton(tabBar, "Tab_Settings", "Settings", UIHelpers.ButtonNormalColor);
		UIFactory.SetLayoutElement(_settingsTabBtn.Component.gameObject, minHeight: 28, flexibleWidth: 1);
		_settingsTabBtn.OnClick += () => SwitchTab(TabType.Settings);

		// Tab Content Container
		var tabContentContainer = UIFactory.CreateUIObject("TabContentContainer", ContentRoot);
		UIFactory.SetLayoutGroup<VerticalLayoutGroup>(tabContentContainer, true, true, true, true);
		UIFactory.SetLayoutElement(tabContentContainer, flexibleWidth: 9999, flexibleHeight: 9999);

		_connectTab = new ConnectTab(tabContentContainer);
		_backpackTab = new BackpackTab(tabContentContainer);
		_bansTab = new BansTab(tabContentContainer);
		_pluginsTab = new PluginsTab(tabContentContainer);
		_debugTab = new DebugTab(tabContentContainer);
		_settingsTab = new SettingsTab(tabContentContainer);

		SwitchTab(TabType.Connect);
	}

	public void SwitchTab(TabType tab)
	{
		_currentTab = tab;

		_connectTab.Root.SetActive(tab == TabType.Connect);
		_backpackTab.Root.SetActive(tab == TabType.Backpack);
		_bansTab.Root.SetActive(tab == TabType.Bans);
		_pluginsTab.Root.SetActive(tab == TabType.Plugins);
		_debugTab.Root.SetActive(tab == TabType.Debug);
		_settingsTab.Root.SetActive(tab == TabType.Settings);

		UIHelpers.SetButtonState(_connectTabBtn, tab == TabType.Connect);
		UIHelpers.SetButtonState(_backpackTabBtn, tab == TabType.Backpack);
		UIHelpers.SetButtonState(_bansTabBtn, tab == TabType.Bans);
		UIHelpers.SetButtonState(_pluginsTabBtn, tab == TabType.Plugins);
		UIHelpers.SetButtonState(_debugTabBtn, tab == TabType.Debug);
		UIHelpers.SetButtonState(_settingsTabBtn, tab == TabType.Settings);

		RefreshCurrentTab();
	}

	public void RefreshCurrentTab()
	{
		if (_currentTab == TabType.Connect)
			_connectTab?.Refresh();
		else if (_currentTab == TabType.Backpack)
			_backpackTab?.Refresh();
		else if (_currentTab == TabType.Bans)
			_bansTab?.Refresh();
		else if (_currentTab == TabType.Plugins)
			_pluginsTab?.Refresh();
		else if (_currentTab == TabType.Debug)
			_debugTab?.Refresh();
	}

	public override void Update()
	{
		if (_currentTab == TabType.Connect)
			_connectTab?.Update();
		else if (_currentTab == TabType.Backpack)
			_backpackTab?.Update();
		else if (_currentTab == TabType.Bans)
			_bansTab?.Update();
		else if (_currentTab == TabType.Plugins)
			_pluginsTab?.Update();
		else if (_currentTab == TabType.Debug)
			_debugTab?.Update();
		else if (_currentTab == TabType.Settings)
			_settingsTab?.Update();
		base.Update();
	}
}
