using System;
using ExposureUnnoticed2.Object3D.InteractArea;
using ExposureUnnoticed2.Scripts.Base;
using UnityEngine;

namespace SFM.Multiplayer.Leashes.Visuals
{
    public class WallAnchorInteractMarker : MonoBehaviour
    {
        public ulong TargetPeerId { get; set; }
        public InteractAreaController? Controller { get; set; }
        public bool IsRegistered { get; private set; }

        public WallAnchorInteractMarker(IntPtr ptr) : base(ptr) { }

        public void SetPromptRegistered(bool registered)
        {
            if (Controller == null || IsRegistered == registered)
                return;

            try
            {
                if (registered)
                    InteractManager.Register(Controller.Type, Controller);
                else
                    InteractManager.Unregister(Controller.Type, Controller);

                IsRegistered = registered;
            }
            catch
            {
                IsRegistered = false;
            }
        }

        private void OnDisable()
        {
            SetPromptRegistered(false);
        }

        private void OnDestroy()
        {
            SetPromptRegistered(false);
        }
    }
}
