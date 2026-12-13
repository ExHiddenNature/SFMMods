using System;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.Scripts.Sound;
using UnityEngine;

namespace SFM.Multiplayer.Sync;

public class DummyAnimationReceiver : MonoBehaviour
{
    public DummyAnimationReceiver(IntPtr ptr) : base(ptr) { }

    public void OnPlaySe(InGameSoundManager.SeType type) { }
    public void OnChangeTimeStop() { }
    public void OnSitDildoAction() { }
    public void CommonOnEndSit() { }
    public void FootR(AnimationEvent type) { }
    public void FootL(AnimationEvent type) { }
    public void OnClothesIntoWasher() { }
    public void OnClothesTakeFromWasher() { }
    public void OnAnimDropClothes() { }
    public void OnAnimEndPickingCoat() { }
    public void OnAnimEndPick() { }
    public void OnAnimEndPickUpItem() { }
    public void OnAnimEndEcstasy() { }
    public void OnAnimDrop() { }
    public void JustEffectItem() { }
    public void OnAnimJustHandOver() { }
    public void CommonOnEndAnim() { }
    public void OnAnimEndChangeClothes() { }
    public void JustEquipAccessory() { }
    public void EndArmAction() { }
    public void CoatStateMove(PlayerStateModel.CoatStateMove type) { }
    public void ChangeHoldInHand(int IsRemove) { }
    public void ChangeVisiblePants(int isVisible) { }
    public void ChangeVisibleBra(int isVisible) { }
    public void DropPants() { }
    public void DropBra() { }
    public void OnEndSad() { }
    public void ChangeVibrator() { }
    public void OnChangePistonMachine() { }
    public void CommonStartAnim() { }
    public void PickDildo() { }
    public void OnEndSitDown() { }
}
