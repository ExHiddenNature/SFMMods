using System;
using ExposureUnnoticed2.Object3D.InteractArea;
using UnityEngine;

namespace SFM.Multiplayer.Sync;

/// <summary>
/// Marker attached to a remote player's proximity interact child object so
/// <see cref="Patches.InteractAndWearablePatches"/> can route [F] interactions to <see cref="PlayerInteractionManager"/>.
/// </summary>
public class PuppetInteractMarker : MonoBehaviour
{
    public ulong PeerId { get; set; }
    public InteractAreaController? Controller { get; set; }

    public PuppetInteractMarker(IntPtr ptr) : base(ptr) { }

    private void OnDisable()
    {
        if (Controller != null)
            PlayerInteractionManager.OnControllerDisabled(Controller);
    }

    private void OnDestroy()
    {
        if (Controller != null)
            PlayerInteractionManager.OnControllerDisabled(Controller);
    }
}
