using System;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using SFM.Multiplayer.Api;
using SFM.Multiplayer.Leashes.Configuration;
using SFM.Multiplayer.Leashes.Core;
using SFM.Multiplayer.Leashes.UI;
using SFM.Multiplayer.Leashes.Visuals;
using UnityEngine;
using UniverseLib;
using UniverseLib.UI;

namespace SFM.Multiplayer.Leashes
{
    [BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
    [BepInDependency("SFM.Multiplayer", "0.0.0-dev || >=2.2.0")]
    public class Plugin : BasePlugin
    {
        public static new ManualLogSource Log { get; private set; } = null!;
        public static ConfigService ConfigService { get; private set; } = null!;
        public static LeashManager? LeashManager { get; private set; }
        public static UIBase? UiBase { get; private set; }
        public static LeashesPanel? Panel { get; private set; }

        private Harmony? _harmony;
        private LeashBehaviour? _behaviour;

        public override void Load()
        {
            Log = base.Log;
            if (MultiplayerApi.Instance.ApiVersion < 2)
            {
                Log.LogError($"{MyPluginInfo.PLUGIN_NAME} requires SFM.Multiplayer >= 2.2.0 (Multiplayer API v2+, found API v{MultiplayerApi.Instance.ApiVersion}).");
                return;
            }

            ConfigService = new ConfigService();

            ClassInjector.RegisterTypeInIl2Cpp<WallAnchorInteractMarker>();
            ClassInjector.RegisterTypeInIl2Cpp<LeashBehaviour>();

            LeashManager = new LeashManager();

            _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
            _harmony.PatchAll(typeof(Plugin).Assembly);

            Universe.Init(1.0f, OnUniverseInitialized, (msg, logType) =>
            {
                if (logType == LogType.Error || logType == LogType.Exception)
                    Log.LogWarning($"[UniverseLib] {msg}");
            }, new UniverseLib.Config.UniverseLibConfig
            {
                Force_Unlock_Mouse = false,
                Disable_EventSystem_Override = true,
                Allow_UI_Selection_Outside_UIBase = true,
                Unhollowed_Modules_Folder = System.IO.Path.Combine(Paths.BepInExRootPath, "interop")
            });

            _behaviour = AddComponent<LeashBehaviour>();

            Log.LogInfo($"{MyPluginInfo.PLUGIN_NAME} v{MyPluginInfo.PLUGIN_VERSION} loaded (hotkey: {ConfigService.Config.ToggleHotkey}).");
        }

        private static void OnUniverseInitialized()
        {
            try
            {
                UiBase = UniversalUI.RegisterUI(MyPluginInfo.PLUGIN_GUID, null);
                Panel = new LeashesPanel(UiBase);
                Panel.SetActive(false);
            }
            catch (Exception ex)
            {
                Log.LogError($"[Plugin] Failed to initialize Leashes UI: {ex}");
            }
        }

        public override bool Unload()
        {
            try
            {
                _harmony?.UnpatchSelf();
                _harmony = null;

                LeashManager?.Dispose();
                LeashManager = null;

                if (Panel != null)
                {
                    Panel.Destroy();
                    Panel = null;
                }

                if (_behaviour != null && _behaviour.gameObject != null)
                {
                    UnityEngine.Object.Destroy(_behaviour.gameObject);
                    _behaviour = null;
                }
            }
            catch (Exception ex)
            {
                Log.LogError($"[Plugin] Error during unload: {ex}");
            }

            return base.Unload();
        }

        internal static void OnBehaviourUpdate()
        {
            LeashManager?.Update();
            Panel?.UpdatePanel();

            KeyCode hotkey = ResolveHotkey();
            if (hotkey != KeyCode.None && UniverseLib.Input.InputManager.GetKeyDown(hotkey))
            {
                if (Panel != null)
                    Panel.SetActive(!Panel.Enabled);
            }
        }

        internal static void OnBehaviourLateUpdate()
        {
            LeashVisualManager.LateUpdate();
        }

        private static KeyCode ResolveHotkey()
        {
            string raw = ConfigService.Config.ToggleHotkey;
            if (!string.IsNullOrWhiteSpace(raw) && Enum.TryParse<KeyCode>(raw, true, out var key))
                return key;

            return KeyCode.F9;
        }
    }

    public class LeashBehaviour : MonoBehaviour
    {
        public LeashBehaviour(IntPtr ptr) : base(ptr) { }

        private void Update()
        {
            Plugin.OnBehaviourUpdate();
        }

        private void LateUpdate()
        {
            Plugin.OnBehaviourLateUpdate();
        }
    }
}
