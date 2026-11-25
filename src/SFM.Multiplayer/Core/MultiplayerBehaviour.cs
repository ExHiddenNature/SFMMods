using System;
using SFM.Multiplayer.Networking;
using UnityEngine;

namespace SFM.Multiplayer.Core;

public class MultiplayerBehaviour : MonoBehaviour
{
	public MultiplayerBehaviour(IntPtr ptr) : base(ptr) { }

	private void Update()
	{
		Plugin.OnGameUpdate();
	}

	private void OnApplicationQuit()
	{
		NetworkManager.Disconnect();
		SteamworksTransport.ShutdownSteamClient();
	}
}
