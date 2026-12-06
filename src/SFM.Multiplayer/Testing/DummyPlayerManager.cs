using System;
using System.Collections.Generic;
using System.IO;
using ExposureUnnoticed2.Master.BodyPaint;
using ExposureUnnoticed2.Master.Cosplay;
using ExposureUnnoticed2.Master.Costume;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.Scripts.InGame;
using SFM.Multiplayer.Networking.Serialization.Packets;
using SFM.Multiplayer.Sync;
using UnityEngine;

namespace SFM.Multiplayer.Testing;

public class DummyPlayerInstance
{
    public PuppetAvatarController Avatar { get; }
    public bool IsAlive => Avatar != null && Avatar.IsAlive;
    public GameObject? GameObject => Avatar != null ? Avatar.SafeGameObject : null;
    public PlayerController Player => Avatar.PlayerController;
    public PlayerClassAccessor Pca => Avatar.Pca;

    public DummyPlayerInstance(PuppetAvatarController avatar)
    {
        Avatar = avatar;
    }

    public void ApplyCustomization(PacketPlayerCustomization packet)
        => Avatar.ApplyCustomization(packet);

    public void ApplyEquipment(PacketPlayerEquipment packet)
        => Avatar.ApplyEquipment(packet);
}

public static class DummyPlayerManager
{
    private static readonly List<DummyPlayerInstance> _dummies = new();

    public static IReadOnlyList<DummyPlayerInstance> Dummies => _dummies;

    public static void ClearSceneDummies()
    {
        for (int i = _dummies.Count - 1; i >= 0; i--)
        {
            var go = _dummies[i].GameObject;
            if (go != null)
                UnityEngine.Object.Destroy(go);
        }
        _dummies.Clear();
    }

    private static void PruneDeadDummies()
    {
        for (int i = _dummies.Count - 1; i >= 0; i--)
        {
            if (!_dummies[i].IsAlive)
                _dummies.RemoveAt(i);
        }
    }

    public static bool SpawnDefaultPlayer()
    {
        var localController = PlayerController.Instance;
        if (localController == null)
        {
            Plugin.Log.LogWarning("[DummyPlayerManager] PlayerController.Instance is null, cannot spawn dummy.");
            return false;
        }

        var localTransform = localController.transform;
        var spawnPos = localTransform.position + localTransform.forward * 2.0f;
        var spawnRot = Quaternion.LookRotation(-localTransform.forward, Vector3.up);

        PuppetAvatarController? avatar = null;
        try
        {
            avatar = PuppetStripper.CreatePuppet($"DummyPlayer_{_dummies.Count + 1}", spawnPos, spawnRot);
            if (avatar == null)
                return false;

            var instance = new DummyPlayerInstance(avatar);
            instance.ApplyCustomization(PacketPlayerCustomization.CreateDefault());
            instance.ApplyEquipment(PacketPlayerEquipment.CreateDefault());

            _dummies.Add(instance);
            Plugin.Log.LogInfo($"[DummyPlayerManager] Spawned default dummy player #{_dummies.Count} at {spawnPos}");
            return true;
        }
        catch (Exception ex)
        {
            var go = avatar != null ? avatar.SafeGameObject : null;
            if (go != null)
            {
                go.SetActive(false);
                UnityEngine.Object.DestroyImmediate(go);
            }

            Plugin.Log.LogError($"[DummyPlayerManager] Failed to spawn dummy player: {ex}");
            return false;
        }
    }

    public static bool RemoveOldestPlayer()
    {
        PruneDeadDummies();

        if (_dummies.Count == 0)
        {
            Plugin.Log.LogWarning("[DummyPlayerManager] No dummy players to remove.");
            return false;
        }

        var oldest = _dummies[0];
        _dummies.RemoveAt(0);

        var go = oldest.GameObject;
        if (go != null)
        {
            UnityEngine.Object.Destroy(go);
            Plugin.Log.LogInfo("[DummyPlayerManager] Destroyed oldest dummy player.");
        }

        return true;
    }

    public static bool ApplyCurrentToRandomPlayer()
    {
        PruneDeadDummies();

        if (_dummies.Count == 0)
        {
            Plugin.Log.LogWarning("[DummyPlayerManager] No dummy players available. Click 'Spawn Player' first.");
            return false;
        }

        if (GameState.PlayerCustomData == null || GameState.GameStateData == null)
        {
            Plugin.Log.LogWarning("[DummyPlayerManager] GameState data is null.");
            return false;
        }

        try
        {
            var target = _dummies[_dummies.Count - 1];

            var localCustomPacket = PlayerSyncManager.BuildLocalCustomizationPacket(9999);
            var localEquipPacket = PlayerSyncManager.BuildLocalEquipmentPacket(9999);
            if (localCustomPacket == null || localEquipPacket == null)
            {
                Plugin.Log.LogWarning("[DummyPlayerManager] Could not build local state packets.");
                return false;
            }

            using var customMem = new MemoryStream();
            using var customWriter = new BinaryWriter(customMem);
            localCustomPacket.Serialize(customWriter);

            customMem.Position = 0;
            using var customReader = new BinaryReader(customMem);
            var deserializedCustom = PacketPlayerCustomization.Deserialize(customReader);

            using var equipMem = new MemoryStream();
            using var equipWriter = new BinaryWriter(equipMem);
            localEquipPacket.Serialize(equipWriter);

            equipMem.Position = 0;
            using var equipReader = new BinaryReader(equipMem);
            var deserializedEquip = PacketPlayerEquipment.Deserialize(equipReader);

            target.ApplyEquipment(deserializedEquip);
            target.ApplyCustomization(deserializedCustom);

            Plugin.Log.LogInfo($"[DummyPlayerManager] Successfully serialized local state ({customMem.Length + equipMem.Length} bytes), deserialized, and applied to dummy player {target.GameObject?.name ?? "DummyPlayer"}!");
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[DummyPlayerManager] Error applying customization to dummy: {ex}");
            return false;
        }
    }

    public static void DumpCurrent()
    {
        if (GameState.PlayerCustomData == null || GameState.GameStateData == null)
        {
            Plugin.Log.LogWarning("[DummyPlayerManager] Cannot dump: GameState data is null.");
            return;
        }

        var c = GameState.PlayerCustomData;
        var s = GameState.GameStateData;

        Plugin.Log.LogInfo("========== CURRENT PLAYER STATE DUMP ==========");
        Plugin.Log.LogInfo($"[Proportions] Height:{c.CustomizeHeight} Boobs:{c.CustomizeBoobs} Hyper:{c.CustomizeHyperBoobs} Waist:{c.CustomizeWaist} Butt:{c.CustomizeButt} Thighs:{c.CustomizeThighs}");
        Plugin.Log.LogInfo($"[Head/Face] Head:{c.CustomizeHead} Neck:{c.CustomizeNeck} LoliFace:{c.CustomizeLoliFace} Chin:{c.CustomizeChinLength} Cheek:{c.CustomizeCheekFat} ElfEar:{c.CustomizeEarElf}");
        Plugin.Log.LogInfo($"[Eyes] Pattern:R={c.CustomizeEyePattern}/L={c.CustomizeEyeLeftPattern} Size:{c.CustomizeEyeSize} Hitomi:{c.CustomizeHitomiSize} OddEye:{c.CustomizeOddEye}");
        Plugin.Log.LogInfo($"[Skin/Hair] Hair:{c.CurrentHair} SkinColor:{c.CustomizeSkinColor} (RGB: {c.CustomizeSkinColorR},{c.CustomizeSkinColorG},{c.CustomizeSkinColorB}, Free:{c.CustomIsSkinColorFree})");
        Plugin.Log.LogInfo($"[Clothes] Main:{s.PlayerCurrentClothes} StateA:{s.PlayerCurrentClothesAState} StateB:{s.PlayerCurrentClothesBState}");
        Plugin.Log.LogInfo($"[Handcuffs] Attached:{s.PlayerIsAttachHandcuffs} Type:{s.AttachedHandcuffType}");

        if (s.PlayerCostumeDict != null)
        {
            var activeCostumes = new List<string>();
            foreach (var (k, v) in s.PlayerCostumeDict)
            {
                if (v)
                    activeCostumes.Add(k.ToString());
            }
            Plugin.Log.LogInfo($"[Active Costumes] {string.Join(", ", activeCostumes)}");
        }

        if (s.PlayerCosplayPartsDict != null)
        {
            var activeCosplay = new List<int>();
            foreach (var (k, v) in s.PlayerCosplayPartsDict)
            {
                if (v)
                    activeCosplay.Add(k);
            }
            Plugin.Log.LogInfo($"[Active Cosplay Part IDs] {string.Join(", ", activeCosplay)}");

            if (s.CosplayPartsOptionDataDict != null)
            {
                var optLines = new List<string>();
                for (int i = 0; i < activeCosplay.Count; i++)
                {
                    int uid = activeCosplay[i];
                    if (s.CosplayPartsOptionDataDict.TryGetValue(uid, out var opt) && opt != null)
                    {
                        optLines.Add(
                            $"{uid}(rgb={opt.r},{opt.g},{opt.b},shade={opt.shadeColor}," +
                            $"mat={opt.materialIndex},b1={opt.boolOption1},b2={opt.boolOption2},inv={opt.invisible})");
                    }
                }
                if (optLines.Count > 0)
                    Plugin.Log.LogInfo($"[Active Cosplay Options] {string.Join("; ", optLines)}");
            }
        }

        if (s.MAdultGoodsDict != null)
        {
            var activeGoods = new List<string>();
            foreach (var (k, v) in s.MAdultGoodsDict)
            {
                if (v)
                    activeGoods.Add(k.ToString());
            }
            Plugin.Log.LogInfo($"[Active Adult Goods] {string.Join(", ", activeGoods)}");
        }

        var localPca = PlayerController.Instance?.Pca;
        if (localPca != null)
        {
            var localShoesRec = localPca.PlayerState?.CurrentShoesRecord;
            Plugin.Log.LogInfo($"[Local CurrentShoes] {(localShoesRec != null ? $"Heel={localShoesRec.HeelSize:F3}" : "null")}");
            Plugin.Log.LogInfo($"[Local Shoe Renderers] {DescribeShoesOnReferencer(localPca.PlayerAvatarObjectReferencer, s)}");
        }

        PruneDeadDummies();
        for (int i = 0; i < _dummies.Count; i++)
        {
            var dummy = _dummies[i];
            var dummyPca = dummy.Pca;
            var dummyShoesRec = dummyPca?.PlayerState?.CurrentShoesRecord;
            Plugin.Log.LogInfo(
                $"[Dummy #{i + 1} Shoe Renderers] CurrentShoes={(dummyShoesRec != null ? $"Heel={dummyShoesRec.HeelSize:F3}" : "null")}, " +
                $"{DescribeShoesOnReferencer(dummyPca?.PlayerAvatarObjectReferencer, null)}");
        }
        Plugin.Log.LogInfo("===============================================");
    }

    private static string DescribeShoesOnReferencer(PlayerAvatarObjectReferencer? referencer, GameStateData? stateData)
    {
        if (referencer == null)
            return "referencer=null";

        var targets = new List<(string label, GameObject go)>();

        if (referencer.Costumes != null && referencer.Costumes.Length > (int)CostumeType.OriginalShoes)
        {
            var origShoes = referencer.Costumes[(int)CostumeType.OriginalShoes];
            if (origShoes != null && origShoes.activeSelf)
                targets.Add(("Costume:OriginalShoes", origShoes));
        }

        if (referencer.CosplayControllers != null)
        {
            int legType = (int)CosplayType.GeneralLeg;
            for (int c = 0; c < referencer.CosplayControllers.Length; c++)
            {
                var ctrl = referencer.CosplayControllers[c];
                if (ctrl == null || ctrl.parts == null)
                    continue;

                for (int p = 0; p < ctrl.parts.Length; p++)
                {
                    var partGo = ctrl.parts[p];
                    if (partGo == null)
                        continue;

                    int uid = c * 10000 + p;
                    bool isEquipped = stateData?.PlayerCosplayPartsDict != null &&
                                      stateData.PlayerCosplayPartsDict.TryGetValue(uid, out bool active) && active;
                    if (partGo.activeSelf || isEquipped || c == legType && partGo.activeInHierarchy)
                        targets.Add(($"Cosplay:{uid}", partGo));
                }
            }
        }

        string desc = PuppetAvatarController.DescribeShoeRendererObjects(targets);
        return string.IsNullOrEmpty(desc) ? "none" : desc;
    }
}
