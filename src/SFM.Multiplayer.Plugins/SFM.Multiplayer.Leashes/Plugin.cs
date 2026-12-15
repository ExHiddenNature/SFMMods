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

namespace SFM.Multiplayer.Leashes
{
    [BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
    [BepInDependency("SFM.Multiplayer", "0.0.0-dev || >=2.2.0")]
    public class Plugin : BasePlugin
    {
        private const string PluginTabId = "sfm.multiplayer.leashes";

        public static new ManualLogSource Log { get; private set; } = null!;
        public static ConfigService ConfigService { get; private set; } = null!;
        public static LeashManager? LeashManager { get; private set; }
        public static LeashesPluginTab? PluginTab { get; private set; }

        private Harmony? _harmony;
        private LeashBehaviour? _behaviour;
        private IDisposable? _pluginTabHandle;

        public override void Load()
        {
            Log = base.Log;
            if (MultiplayerApi.Instance.ApiVersion < 3)
            {
                Log.LogError($"{MyPluginInfo.PLUGIN_NAME} requires SFM.Multiplayer >= 2.2.0 (Multiplayer API v3+, found API v{MultiplayerApi.Instance.ApiVersion}).");
                return;
            }

            ConfigService = new ConfigService();

            ClassInjector.RegisterTypeInIl2Cpp<WallAnchorInteractMarker>();
            ClassInjector.RegisterTypeInIl2Cpp<LeashBehaviour>();

            LeashManager = new LeashManager();

            _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
            _harmony.PatchAll(typeof(Plugin).Assembly);

            _pluginTabHandle = MultiplayerApi.Instance.RegisterPluginTab(new PluginTabRegistration(
                PluginTabId,
                "Leashes",
                BuildPluginTab)
            {
                OnRefresh = () => PluginTab?.Refresh(force: true),
                OnUpdate = () => PluginTab?.Update(),
                Order = 0
            });

            _behaviour = AddComponent<LeashBehaviour>();

            Log.LogInfo($"{MyPluginInfo.PLUGIN_NAME} v{MyPluginInfo.PLUGIN_VERSION} loaded (integrated into Multiplayer -> Plugins -> Leashes).");
        }

        private static void BuildPluginTab(GameObject container)
        {
            PluginTab = new LeashesPluginTab(container);
        }

        public override bool Unload()
        {
            try
            {
                _pluginTabHandle?.Dispose();
                _pluginTabHandle = null;
                PluginTab = null;

                _harmony?.UnpatchSelf();
                _harmony = null;

                LeashManager?.Dispose();
                LeashManager = null;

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
        }

        internal static void OnBehaviourLateUpdate()
        {
            LeashVisualManager.LateUpdate();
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
