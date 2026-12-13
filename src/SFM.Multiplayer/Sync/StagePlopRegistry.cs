using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using ExposureUnnoticed2.Object3D.Environment.ChangingRoom;
using ExposureUnnoticed2.Object3D.ScenePlops.AutoDoor;
using ExposureUnnoticed2.Object3D.ScenePlops.ChairSitController;
using ExposureUnnoticed2.Object3D.ScenePlops.CommonDoor;
using ExposureUnnoticed2.Object3D.ScenePlops.Conbini;
using ExposureUnnoticed2.Object3D.ScenePlops.Elevator;
using ExposureUnnoticed2.Object3D.ScenePlops.PinponDoor;
using ExposureUnnoticed2.Object3D.ScenePlops.TalkPoint;
using ExposureUnnoticed2.Object3D.ScenePlops.Toilet;
using ExposureUnnoticed2.Object3D.ScenePlops.WasherMachine;
using SFM.Multiplayer.Core;
using UnityEngine;

namespace SFM.Multiplayer.Sync;

/// <summary>
/// Builds and maintains deterministic, sorted per-stage lookup tables for static scene plops
/// (doors, chairs, toilets, washers, talk points, conbini, elevator) so peers identify
/// identical scene objects by compact integer indices rather than unstable instance IDs.
/// </summary>
public static class StagePlopRegistry
{
    private sealed class PlopMap<T> where T : Component
    {
        public readonly List<T> Items = new();
        public readonly Dictionary<IntPtr, int> PtrToIndex = new();

        public void Clear()
        {
            Items.Clear();
            PtrToIndex.Clear();
        }

        public void Rebuild(Transform? root)
        {
            Clear();

            T[] found;
            try
            {
                if (root != null)
                {
                    var il2cppArr = root.GetComponentsInChildren<T>(true);
                    found = new T[il2cppArr.Length];
                    for (int i = 0; i < il2cppArr.Length; i++)
                        found[i] = il2cppArr[i];
                }
                else
                {
                    var il2cppArr = UnityEngine.Object.FindObjectsOfType<T>(true);
                    found = new T[il2cppArr.Length];
                    for (int i = 0; i < il2cppArr.Length; i++)
                        found[i] = il2cppArr[i];
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[StagePlopRegistry] Failed scanning {typeof(T).Name}: {ex.Message}");
                return;
            }

            if (found.Length == 0)
                return;

            var entries = new List<(T Comp, int X, int Y, int Z, string Path)>(found.Length);
            for (int i = 0; i < found.Length; i++)
            {
                var comp = found[i];
                if (comp == null)
                    continue;

                var tr = comp.transform;
                var pos = tr.position;
                entries.Add((
                    comp,
                    Mathf.RoundToInt(pos.x * 100f),
                    Mathf.RoundToInt(pos.y * 100f),
                    Mathf.RoundToInt(pos.z * 100f),
                    GetHierarchyPath(tr)
                ));
            }

            entries.Sort(static (a, b) =>
            {
                int cmp = a.X.CompareTo(b.X);
                if (cmp != 0) return cmp;
                cmp = a.Y.CompareTo(b.Y);
                if (cmp != 0) return cmp;
                cmp = a.Z.CompareTo(b.Z);
                if (cmp != 0) return cmp;
                return string.CompareOrdinal(a.Path, b.Path);
            });

            for (int i = 0; i < entries.Count; i++)
            {
                var comp = entries[i].Comp;
                Items.Add(comp);
                PtrToIndex[comp.Pointer] = i;
            }
        }

        public int GetIndex(T? comp)
        {
            if (comp == null)
                return -1;
            return PtrToIndex.TryGetValue(comp.Pointer, out int idx) ? idx : -1;
        }

        public T? GetByIndex(int index)
        {
            if (index < 0 || index >= Items.Count)
                return null;
            var item = Items[index];
            return item != null ? item : null;
        }
    }

    private static readonly PlopMap<CommonDoorController> _commonDoors = new();
    private static readonly PlopMap<PinponDoorController> _pinponDoors = new();
    private static readonly PlopMap<AutoDoorController> _autoDoors = new();
    private static readonly PlopMap<ToiletController> _toilets = new();
    private static readonly PlopMap<WasherMachineController> _washers = new();
    private static readonly PlopMap<ConbiniController> _conbinis = new();
    private static readonly PlopMap<ElevatorController> _elevators = new();
    private static readonly PlopMap<ChairSitController> _chairs = new();
    private static readonly PlopMap<TalkPoint> _talkPoints = new();
    private static readonly PlopMap<ChangingRoomCurtainController> _changingRoomCurtains = new();

    private static bool _isBuilt;

    public static IReadOnlyList<CommonDoorController> CommonDoors => EnsureBuilt(_commonDoors);
    public static IReadOnlyList<PinponDoorController> PinponDoors => EnsureBuilt(_pinponDoors);
    public static IReadOnlyList<AutoDoorController> AutoDoors => EnsureBuilt(_autoDoors);
    public static IReadOnlyList<ToiletController> Toilets => EnsureBuilt(_toilets);
    public static IReadOnlyList<WasherMachineController> Washers => EnsureBuilt(_washers);
    public static IReadOnlyList<ConbiniController> Conbinis => EnsureBuilt(_conbinis);
    public static IReadOnlyList<ElevatorController> Elevators => EnsureBuilt(_elevators);
    public static IReadOnlyList<ChairSitController> Chairs => EnsureBuilt(_chairs);
    public static IReadOnlyList<TalkPoint> TalkPoints => EnsureBuilt(_talkPoints);
    public static IReadOnlyList<ChangingRoomCurtainController> ChangingRoomCurtains => EnsureBuilt(_changingRoomCurtains);

    public static void RebuildForCurrentStage()
    {
        var stageCtrl = ExposureUnnoticed2.Scripts.InGame.InGameManager.Instance?.CurrentStageController;
        Transform? root = stageCtrl != null ? stageCtrl.transform : null;

        _commonDoors.Rebuild(root);
        _pinponDoors.Rebuild(root);
        _autoDoors.Rebuild(root);
        _toilets.Rebuild(root);
        _washers.Rebuild(root);
        _conbinis.Rebuild(root);
        _elevators.Rebuild(root);
        _chairs.Rebuild(root);
        _talkPoints.Rebuild(root);
        _changingRoomCurtains.Rebuild(root);
        _isBuilt = true;
    }

    public static void Clear()
    {
        _commonDoors.Clear();
        _pinponDoors.Clear();
        _autoDoors.Clear();
        _toilets.Clear();
        _washers.Clear();
        _conbinis.Clear();
        _elevators.Clear();
        _chairs.Clear();
        _talkPoints.Clear();
        _changingRoomCurtains.Clear();
        _isBuilt = false;
    }

    public static int GetIndex(CommonDoorController? c) { EnsureBuilt(); return _commonDoors.GetIndex(c); }
    public static int GetIndex(PinponDoorController? c) { EnsureBuilt(); return _pinponDoors.GetIndex(c); }
    public static int GetIndex(AutoDoorController? c) { EnsureBuilt(); return _autoDoors.GetIndex(c); }
    public static int GetIndex(ToiletController? c) { EnsureBuilt(); return _toilets.GetIndex(c); }
    public static int GetIndex(WasherMachineController? c) { EnsureBuilt(); return _washers.GetIndex(c); }
    public static int GetIndex(ConbiniController? c) { EnsureBuilt(); return _conbinis.GetIndex(c); }
    public static int GetIndex(ElevatorController? c) { EnsureBuilt(); return _elevators.GetIndex(c); }
    public static int GetIndex(ChairSitController? c) { EnsureBuilt(); return _chairs.GetIndex(c); }
    public static int GetIndex(TalkPoint? c) { EnsureBuilt(); return _talkPoints.GetIndex(c); }
    public static int GetIndex(ChangingRoomCurtainController? c) { EnsureBuilt(); return _changingRoomCurtains.GetIndex(c); }

    public static CommonDoorController? GetCommonDoor(int idx) { EnsureBuilt(); return _commonDoors.GetByIndex(idx); }
    public static PinponDoorController? GetPinponDoor(int idx) { EnsureBuilt(); return _pinponDoors.GetByIndex(idx); }
    public static AutoDoorController? GetAutoDoor(int idx) { EnsureBuilt(); return _autoDoors.GetByIndex(idx); }
    public static ToiletController? GetToilet(int idx) { EnsureBuilt(); return _toilets.GetByIndex(idx); }
    public static WasherMachineController? GetWasher(int idx) { EnsureBuilt(); return _washers.GetByIndex(idx); }
    public static ConbiniController? GetConbini(int idx) { EnsureBuilt(); return _conbinis.GetByIndex(idx); }
    public static ElevatorController? GetElevator(int idx) { EnsureBuilt(); return _elevators.GetByIndex(idx); }
    public static ChairSitController? GetChair(int idx) { EnsureBuilt(); return _chairs.GetByIndex(idx); }
    public static TalkPoint? GetTalkPoint(int idx) { EnsureBuilt(); return _talkPoints.GetByIndex(idx); }
    public static ChangingRoomCurtainController? GetChangingRoomCurtain(int idx) { EnsureBuilt(); return _changingRoomCurtains.GetByIndex(idx); }

    private static void EnsureBuilt()
    {
        if (!_isBuilt)
            RebuildForCurrentStage();
    }

    private static IReadOnlyList<T> EnsureBuilt<T>(PlopMap<T> map) where T : Component
    {
        EnsureBuilt();
        return map.Items;
    }

    private static string GetHierarchyPath(Transform tr)
    {
        var sb = new StringBuilder(64);
        var stack = new Stack<string>(6);
        var current = tr;
        while (current != null)
        {
            stack.Push(string.Concat(
                current.gameObject.name,
                "#",
                current.GetSiblingIndex().ToString(CultureInfo.InvariantCulture)));
            current = current.parent;
        }
        while (stack.Count > 0)
        {
            if (sb.Length > 0)
                sb.Append('/');
            sb.Append(stack.Pop());
        }
        return sb.ToString();
    }
}
