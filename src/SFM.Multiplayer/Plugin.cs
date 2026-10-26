using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;

namespace SFM.Multiplayer;

[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public class Plugin : BasePlugin
{
	public static new ManualLogSource Log = null!;

	public override void Load()
	{
		Log = base.Log;
		Log.LogInfo($"[SFM Multiplayer] v{MyPluginInfo.PLUGIN_VERSION} initializing...");

		var harmony = new Harmony("SFM.Multiplayer");
		harmony.PatchAll();

		Log.LogInfo("[SFM Multiplayer] Initialized successfully.");
	}
}
