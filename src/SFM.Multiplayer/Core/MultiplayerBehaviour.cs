using System;
using UnityEngine;

namespace SFM.Multiplayer.Core;

public class MultiplayerBehaviour : MonoBehaviour
{
	public MultiplayerBehaviour(IntPtr ptr) : base(ptr) { }

	private void Update()
	{
		Plugin.OnGameUpdate();
	}
}
