using System;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using SFM.Multiplayer.Configuration;
using SFM.Multiplayer.Core;
using SFM.Multiplayer.Networking;
using SFM.Multiplayer.Patches;
using SFM.Multiplayer.Sync;
using SFM.Multiplayer.UI;
using UnityEngine;
using UniverseLib;
using UniverseLib.Config;
using UniverseLib.UI;

namespace SFM.Multiplayer;

[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public class Plugin : BasePlugin
{
	public static new ManualLogSource Log = null!;
	public static ConfigService ConfigService = null!;
	public static BanService BanService = null!;

	public static UIBase UIBase = null!;
	public static MultiplayerPanel Panel = null!;

	public static KeyCode Hotkey = KeyCode.F8;

	public override void Load()
	{
		Log = base.Log;
		Log.LogInfo($"[SFM Multiplayer] v{MyPluginInfo.PLUGIN_VERSION} initializing...");

		ConfigService = new ConfigService();
		BanService = new BanService();

		if (ConfigService.IsFirstRun)
		{
			ConfigService.SaveConfig();
			Log.LogInfo($"[SFM Multiplayer] First run.");
		}

		if (Enum.TryParse<KeyCode>(ConfigService.Config.ToggleHotkey, true, out var parsedKey))
			Hotkey = parsedKey;

		ClassInjector.RegisterTypeInIl2Cpp<MultiplayerBehaviour>();
		ClassInjector.RegisterTypeInIl2Cpp<DummyAnimationReceiver>();
		ClassInjector.RegisterTypeInIl2Cpp<PuppetAvatarController>();
		ClassInjector.RegisterTypeInIl2Cpp<RemotePlacedDildoController>();
		ClassInjector.RegisterTypeInIl2Cpp<RemotePlacedItemMarker>();
		ClassInjector.RegisterTypeInIl2Cpp<PuppetInteractMarker>();
		AddComponent<MultiplayerBehaviour>();

		NetworkManager.Initialize();
		NpcSyncManager.Initialize();
		AmbientSyncManager.Initialize();

		var harmony = new Harmony("SFM.Multiplayer");
		harmony.PatchAll();
		SelfCameraIsolation.Initialize();

		UniverseLibConfig config = new()
		{
			Force_Unlock_Mouse = false,
			Disable_EventSystem_Override = true,
			Allow_UI_Selection_Outside_UIBase = true,
		};

		// Delay initialization by 1s to ensure engine singletons are fully ready
		Universe.Init(1.0f, OnUniverseLibInitialized, (msg, type) =>
		{
			if (type == LogType.Error || type == LogType.Exception)
				Log.LogError($"[UniverseLib] {msg}");
			else if (type == LogType.Warning)
				Log.LogWarning($"[UniverseLib] {msg}");
		}, config);

		// Immediately initialise Steam so we can take advantage of friends list
		SteamworksTransport.EnsureSteamClient();

		Log.LogInfo("[SFM Multiplayer] Initialized successfully.");
	}

	private void OnUniverseLibInitialized()
	{
		Log.LogInfo("[SFM Multiplayer] Initializing in-game UniverseLib UI...");
		try
		{
			UIBase = UniversalUI.RegisterUI(MyPluginInfo.PLUGIN_GUID, null);
			Panel = new MultiplayerPanel(UIBase);
			Panel.SetActive(ConfigService.IsFirstRun); // Start visible on first run, otherwise hide on launch
			Log.LogInfo($"[SFM Multiplayer] UI registered. Press {Hotkey} to toggle manager window.");
		}
		catch (Exception ex)
		{
			Log.LogError($"[SFM Multiplayer] Failed to initialize UI: {ex}");
		}
	}

	public static void OnGameUpdate()
	{
		if (UniverseLib.Input.InputManager.Rebinding)
			return;

		if (UniverseLib.Input.InputManager.GetKeyDown(Hotkey))
		{
			if (Panel != null)
				Panel.SetActive(!Panel.Enabled);
		}

		if (Panel != null && Panel.Enabled)
			Panel.Update();

		MainThreadDispatcher.Update();
		NetworkManager.Update();
		if (NetworkManager.Transport is not SteamworksTransport)
			SteamworksTransport.RunCallbacks();
		PlayerSyncManager.Update();
		RemotePlayerManager.Update();
		NpcSyncManager.Update();
	}
}
