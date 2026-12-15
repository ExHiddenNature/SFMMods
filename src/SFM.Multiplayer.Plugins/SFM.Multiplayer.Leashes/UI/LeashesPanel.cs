using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using ExposureUnnoticed2.Object3D.IngameManager;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.Scripts.Base;
using ExposureUnnoticed2.Scripts.InGame;
using SFM.Multiplayer.Api;
using SFM.Multiplayer.Leashes.Core;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using UniverseLib.UI;
using UniverseLib.UI.Models;
using UniverseLib.UI.Panels;
using UniverseLib.UI.Widgets;

namespace SFM.Multiplayer.Leashes.UI
{
    public class LeashesPanel : PanelBase
    {
        private static readonly Color PanelBgColor = new(0.11f, 0.11f, 0.13f, 0.96f);
        private static readonly Color HeaderBgColor = new(0.16f, 0.16f, 0.19f);
        private static readonly Color ElementBgColor = new(0.18f, 0.18f, 0.22f);
        private static readonly Color ButtonNormalColor = new(0.24f, 0.24f, 0.30f);
        private static readonly Color DangerButtonColor = new(0.55f, 0.20f, 0.22f);
        private static readonly Color AccentButtonColor = new(0.22f, 0.45f, 0.65f);
        private static readonly Color SuccessGreen = new(0.35f, 0.88f, 0.50f);
        private static readonly Color WarningYellow = new(0.95f, 0.78f, 0.30f);
        private static readonly Color TextMuted = new(0.68f, 0.68f, 0.74f);

        public override string Name => "Leashes (SFM.Multiplayer)";
        public override int MinWidth => 400;
        public override int MinHeight => 460;
        public override Vector2 DefaultAnchorMin => new(0.66f, 0.20f);
        public override Vector2 DefaultAnchorMax => new(0.96f, 0.86f);

        private Text _statusLabel = null!;
        private Text _radiusValueLabel = null!;
        private Text _sagValueLabel = null!;
        private Text _thicknessValueLabel = null!;
        private GameObject _scrollContent = null!;
        private ScrollRect? _scrollRect;
        private AutoSliderScrollbar _autoScrollbar = null!;

        private readonly List<ButtonRef> _staticButtons = new();
        private readonly List<UnityAction> _staticClickActions = new();
        private readonly List<ButtonRef> _dynamicButtons = new();
        private readonly List<UnityAction> _dynamicClickActions = new();

        private string _lastStateSignature = string.Empty;
        private float _nextRefreshAt;
        private bool _isActiveInitialized;
        private bool _savedCursorVisible;

        public LeashesPanel(UIBase owner) : base(owner)
        {
        }

        public override void SetActive(bool active)
        {
            bool wasEnabled = Enabled;
            if (_isActiveInitialized && wasEnabled == active)
                return;
            _isActiveInitialized = true;

            if (active && !wasEnabled)
                _savedCursorVisible = CursorController.Instance != null ? CursorController.Instance.IsVisible : Cursor.visible;

            base.SetActive(active);

            try
            {
                UniversalUI.SetUIActive(MyPluginInfo.PLUGIN_GUID, active);
            }
            catch { }

            SyncCursorState(active);

            if (active)
                Refresh(force: true);
        }

        public void UpdatePanel()
        {
            if (!Enabled)
                return;

            if (Time.unscaledTime >= _nextRefreshAt)
            {
                _nextRefreshAt = Time.unscaledTime + 0.25f;
                Refresh(force: false);
            }
        }

        public void Refresh(bool force = false)
        {
            if (_statusLabel == null || _scrollContent == null)
                return;

            UpdateSettingsLabels();
            UpdateStatusBanner();

            string signature = BuildStateSignature();
            if (!force && string.Equals(signature, _lastStateSignature, StringComparison.Ordinal))
                return;

            _lastStateSignature = signature;
            RebuildDynamicLists();
        }

        protected override void ConstructPanelContent()
        {
            var root = UIFactory.CreateVerticalGroup(
                ContentRoot,
                "LeashesRoot",
                true,
                false,
                true,
                true,
                6,
                new Vector4(6, 6, 6, 6),
                PanelBgColor);
            UIFactory.SetLayoutElement(root, flexibleWidth: 9999, flexibleHeight: 9999);

            // Status Banner
            var statusBox = UIFactory.CreateVerticalGroup(
                root,
                "StatusBox",
                true,
                false,
                true,
                true,
                2,
                new Vector4(8, 6, 8, 6),
                HeaderBgColor);
            UIFactory.SetLayoutElement(statusBox, minHeight: 38, preferredHeight: 38, flexibleWidth: 9999, flexibleHeight: 0);

            _statusLabel = UIFactory.CreateLabel(
                statusBox,
                "StatusLabel",
                "Waiting for multiplayer session...",
                TextAnchor.MiddleLeft,
                Color.white,
                true,
                13);
            _statusLabel.raycastTarget = false;
            UIFactory.SetLayoutElement(_statusLabel.gameObject, minHeight: 24, preferredHeight: 24, flexibleWidth: 9999, flexibleHeight: 0);

            // Rope & Radius Settings Box
            var settingsBox = UIFactory.CreateVerticalGroup(
                root,
                "SettingsBox",
                true,
                false,
                true,
                true,
                4,
                new Vector4(8, 6, 8, 6),
                ElementBgColor);
            UIFactory.SetLayoutElement(settingsBox, minHeight: 108, preferredHeight: 108, flexibleWidth: 9999, flexibleHeight: 0);

            var settingsTitle = UIFactory.CreateLabel(
                settingsBox,
                "SettingsTitle",
                "Leash & Visual Rope Settings",
                TextAnchor.MiddleLeft,
                TextMuted,
                true,
                12);
            settingsTitle.raycastTarget = false;
            UIFactory.SetLayoutElement(settingsTitle.gameObject, minHeight: 18, preferredHeight: 18, flexibleWidth: 9999, flexibleHeight: 0);

            _radiusValueLabel = CreateStepControlRow(
                settingsBox,
                "Radius",
                "Default Radius",
                () => AdjustRadius(-0.5f),
                () => AdjustRadius(0.5f));

            _sagValueLabel = CreateStepControlRow(
                settingsBox,
                "Sag",
                "Rope Sag (0 = straight)",
                () => AdjustSag(-0.15f),
                () => AdjustSag(0.15f));

            _thicknessValueLabel = CreateStepControlRow(
                settingsBox,
                "Thickness",
                "Rope Thickness",
                () => AdjustThickness(-0.004f),
                () => AdjustThickness(0.004f));

            // Scroll Area for Held Leashes + Stage Players
            var scrollObj = UIFactory.CreateScrollView(
                root,
                "LeashesScroll",
                out _scrollContent,
                out _autoScrollbar,
                new Color(0.08f, 0.08f, 0.10f, 0.85f));
            UIFactory.SetLayoutElement(scrollObj, minHeight: 140, flexibleWidth: 9999, flexibleHeight: 9999);
            _scrollRect = scrollObj.GetComponent<ScrollRect>();

            Refresh(force: true);
        }

        private Text CreateStepControlRow(
            GameObject parent,
            string id,
            string title,
            Action onDecrease,
            Action onIncrease)
        {
            var row = UIFactory.CreateHorizontalGroup(
                parent,
                id + "Row",
                false,
                false,
                true,
                true,
                6,
                new Vector4(2, 1, 2, 1),
                Color.clear,
                TextAnchor.MiddleLeft);
            UIFactory.SetLayoutElement(row, minHeight: 24, preferredHeight: 24, flexibleWidth: 9999, flexibleHeight: 0);

            var label = UIFactory.CreateLabel(row, id + "Title", title, TextAnchor.MiddleLeft, Color.white, true, 12);
            label.raycastTarget = false;
            UIFactory.SetLayoutElement(label.gameObject, minWidth: 130, flexibleWidth: 9999);

            CreatePanelButton(row, id + "Minus", "-", ButtonNormalColor, 28, 22, onDecrease, isDynamic: false);

            var valueLabel = UIFactory.CreateLabel(row, id + "Value", "-", TextAnchor.MiddleCenter, SuccessGreen, true, 12);
            valueLabel.raycastTarget = false;
            UIFactory.SetLayoutElement(valueLabel.gameObject, minWidth: 68, preferredWidth: 68, minHeight: 22, preferredHeight: 22, flexibleWidth: 0, flexibleHeight: 0);

            CreatePanelButton(row, id + "Plus", "+", ButtonNormalColor, 28, 22, onIncrease, isDynamic: false);

            return valueLabel;
        }

        private ButtonRef CreatePanelButton(
            GameObject parent,
            string name,
            string text,
            Color normalColor,
            int minWidth,
            int minHeight,
            Action onClick,
            bool isDynamic)
        {
            var btn = UIFactory.CreateButton(parent, name, text, normalColor);
            UIFactory.SetLayoutElement(
                btn.Component.gameObject,
                minWidth: minWidth,
                preferredWidth: minWidth,
                minHeight: minHeight,
                preferredHeight: minHeight,
                flexibleWidth: 0,
                flexibleHeight: 0);
            btn.Component.interactable = true;
            if (btn.Component.targetGraphic != null)
                btn.Component.targetGraphic.raycastTarget = true;
            if (btn.ButtonText != null)
            {
                btn.ButtonText.fontSize = 12;
                btn.ButtonText.raycastTarget = false;
            }

            UnityAction clickAction = onClick;
            btn.Component.onClick.AddListener(clickAction);

            if (isDynamic)
            {
                _dynamicButtons.Add(btn);
                _dynamicClickActions.Add(clickAction);
            }
            else
            {
                _staticButtons.Add(btn);
                _staticClickActions.Add(clickAction);
            }

            return btn;
        }

        private void AdjustRadius(float delta)
        {
            Plugin.ConfigService.Config.DefaultLeashRadius += delta;
            Plugin.ConfigService.SaveConfig();
            UpdateSettingsLabels();
        }

        private void AdjustSag(float delta)
        {
            Plugin.ConfigService.Config.RopeSagAmount += delta;
            Plugin.ConfigService.SaveConfig();
            UpdateSettingsLabels();
        }

        private void AdjustThickness(float delta)
        {
            Plugin.ConfigService.Config.RopeThickness += delta;
            Plugin.ConfigService.SaveConfig();
            UpdateSettingsLabels();
        }

        private void UpdateSettingsLabels()
        {
            var cfg = Plugin.ConfigService.Config;
            if (_radiusValueLabel != null)
                _radiusValueLabel.text = string.Format(CultureInfo.InvariantCulture, "{0:0.0} m", cfg.DefaultLeashRadius);
            if (_sagValueLabel != null)
                _sagValueLabel.text = cfg.RopeSagAmount <= 0.001f
                    ? "Straight"
                    : string.Format(CultureInfo.InvariantCulture, "{0:0.00} m", cfg.RopeSagAmount);
            if (_thicknessValueLabel != null)
                _thicknessValueLabel.text = string.Format(CultureInfo.InvariantCulture, "{0:0.000}", cfg.RopeThickness);
        }

        private void UpdateStatusBanner()
        {
            var api = MultiplayerApi.Instance;
            var manager = LeashManager.Instance;

            if (!api.IsHandshakeComplete || manager == null)
            {
                _statusLabel.text = "Waiting for multiplayer session...";
                _statusLabel.color = TextMuted;
                return;
            }

            var localLeash = manager.LocalLeash;
            if (localLeash != null)
            {
                if (localLeash.AnchorKind == LeashAnchorKind.Wall)
                {
                    _statusLabel.text = $"Tied to a wall in {localLeash.WallStage} ({localLeash.Radius:0.0}m). Use ESC -> Emergency Escape to break free.";
                }
                else
                {
                    string holderName = LeashManager.ResolvePlayerName(localLeash.HolderPeerId);
                    _statusLabel.text = $"Leashed by {holderName} ({localLeash.Radius:0.0}m). Use ESC -> Emergency Escape to break free.";
                }
                _statusLabel.color = WarningYellow;
            }
            else
            {
                _statusLabel.text = $"Connected as {api.LocalPlayer?.Name ?? "Player"} | Stage: {api.LocalStage}";
                _statusLabel.color = SuccessGreen;
            }
        }

        private string BuildStateSignature()
        {
            var api = MultiplayerApi.Instance;
            var manager = LeashManager.Instance;
            if (!api.IsHandshakeComplete || manager == null)
                return "disconnected";

            var sb = new StringBuilder(128);
            sb.Append((int)api.LocalStage).Append('|');
            sb.Append(PlayerFacade.Instance != null && PlayerFacade.Instance.CanPutHandcuffsToMap() ? '1' : '0').Append('|');

            foreach (var kvp in manager.LeashesByTarget)
            {
                var r = kvp.Value;
                sb.Append(r.TargetPeerId).Append(':')
                    .Append((int)r.AnchorKind).Append(':')
                    .Append(r.HolderPeerId).Append(':')
                    .Append(r.Revision).Append(';');
            }

            sb.Append('|');
            var sameStage = api.GetPlayersInStage(api.LocalStage);
            for (int i = 0; i < sameStage.Count; i++)
            {
                var p = sameStage[i];
                if (!p.IsLocal)
                    sb.Append(p.PeerId).Append(':').Append(p.Name).Append(',');
            }

            return sb.ToString();
        }

        private void RebuildDynamicLists()
        {
            _dynamicButtons.Clear();
            _dynamicClickActions.Clear();

            for (int i = _scrollContent.transform.childCount - 1; i >= 0; i--)
            {
                var child = _scrollContent.transform.GetChild(i);
                child.SetParent(null, false);
                UnityEngine.Object.Destroy(child.gameObject);
            }

            var api = MultiplayerApi.Instance;
            var manager = LeashManager.Instance;
            var local = api.LocalPlayer;
            int rowCount = 0;

            if (!api.IsHandshakeComplete || manager == null || local == null)
            {
                FinalizeScrollLayout(rowCount);
                return;
            }

            bool canWallAnchor = PlayerFacade.Instance != null && PlayerFacade.Instance.CanPutHandcuffsToMap();
            var held = manager.GetHeldLeashes(local.PeerId);

            // Held Leashes Section Header
            var heldHeader = UIFactory.CreateHorizontalGroup(
                _scrollContent,
                "HeldHeader",
                false,
                false,
                true,
                true,
                4,
                new Vector4(6, 4, 6, 4),
                HeaderBgColor,
                TextAnchor.MiddleLeft);
            UIFactory.SetLayoutElement(heldHeader, minHeight: 28, preferredHeight: 28, flexibleWidth: 9999, flexibleHeight: 0);
            rowCount++;

            var heldTitle = UIFactory.CreateLabel(
                heldHeader,
                "HeldTitle",
                $"Held Leashes ({held.Count})",
                TextAnchor.MiddleLeft,
                Color.white,
                true,
                12);
            heldTitle.raycastTarget = false;
            UIFactory.SetLayoutElement(heldTitle.gameObject, flexibleWidth: 9999);

            if (held.Count > 0)
            {
                if (canWallAnchor)
                {
                    CreatePanelButton(heldHeader, "TieAllBtn", "Tie All to Wall", AccentButtonColor, 96, 22, () =>
                    {
                        Plugin.Log.LogInfo("[LeashesPanel] Tie All to Wall clicked.");
                        LeashManager.Instance?.AttachAllHeldToWall();
                        Refresh(force: true);
                    }, isDynamic: true);
                }

                CreatePanelButton(heldHeader, "ReleaseAllBtn", "Release All", DangerButtonColor, 82, 22, () =>
                {
                    Plugin.Log.LogInfo("[LeashesPanel] Release All clicked.");
                    LeashManager.Instance?.ReleaseAllHeldByLocal();
                    Refresh(force: true);
                }, isDynamic: true);
            }

            if (held.Count == 0)
            {
                AddMutedRow("Not holding any leashes.");
                rowCount++;
            }
            else
            {
                for (int i = 0; i < held.Count; i++)
                {
                    var rec = held[i];
                    ulong targetId = rec.TargetPeerId;
                    string targetName = LeashManager.ResolvePlayerName(targetId);
                    var targetPlayer = api.GetPlayer(targetId);
                    string stageInfo = targetPlayer != null ? targetPlayer.CurrentStage.ToString() : "Offline";

                    var row = CreateListRow($"{targetName} ({stageInfo}, {rec.Radius:0.0}m)");
                    rowCount++;

                    if (canWallAnchor && targetPlayer != null && targetPlayer.IsInLocalStage)
                    {
                        CreatePanelButton(row, $"Wall_{targetId}", "Wall", AccentButtonColor, 52, 22, () =>
                        {
                            Plugin.Log.LogInfo($"[LeashesPanel] Wall clicked for target {targetId}.");
                            LeashManager.Instance?.AttachToWall(targetId);
                            Refresh(force: true);
                        }, isDynamic: true);
                    }

                    CreatePanelButton(row, $"Release_{targetId}", "Unleash", DangerButtonColor, 64, 22, () =>
                    {
                        Plugin.Log.LogInfo($"[LeashesPanel] Unleash clicked for held target {targetId}.");
                        LeashManager.Instance?.DetachLeash(targetId, DetachReason.Manual);
                        Refresh(force: true);
                    }, isDynamic: true);
                }
            }

            // Players in Stage Section Header
            var playersHeader = UIFactory.CreateHorizontalGroup(
                _scrollContent,
                "PlayersHeader",
                false,
                false,
                true,
                true,
                4,
                new Vector4(6, 4, 6, 4),
                HeaderBgColor,
                TextAnchor.MiddleLeft);
            UIFactory.SetLayoutElement(playersHeader, minHeight: 28, preferredHeight: 28, flexibleWidth: 9999, flexibleHeight: 0);
            rowCount++;

            var playersTitle = UIFactory.CreateLabel(
                playersHeader,
                "PlayersTitle",
                $"Players in {api.LocalStage}",
                TextAnchor.MiddleLeft,
                Color.white,
                true,
                12);
            playersTitle.raycastTarget = false;
            UIFactory.SetLayoutElement(playersTitle.gameObject, flexibleWidth: 9999);

            var stagePlayers = api.GetPlayersInStage(api.LocalStage);
            int remoteCount = 0;
            for (int i = 0; i < stagePlayers.Count; i++)
            {
                var p = stagePlayers[i];
                if (p.IsLocal || !p.IsConnected)
                    continue;

                remoteCount++;
                ulong peerId = p.PeerId;
                string suffix = string.Empty;

                bool hasLeash = manager.TryGetLeash(peerId, out var existing) && existing != null;
                if (hasLeash && existing != null)
                {
                    if (existing.AnchorKind == LeashAnchorKind.Wall)
                        suffix = " [Wall]";
                    else if (existing.HolderPeerId == local.PeerId)
                        suffix = " [Held by you]";
                    else
                        suffix = $" [Held by {LeashManager.ResolvePlayerName(existing.HolderPeerId)}]";
                }

                var row = CreateListRow($"{p.Name}{suffix}");
                rowCount++;

                if (!hasLeash)
                {
                    CreatePanelButton(row, $"Attach_{peerId}", "Attach", AccentButtonColor, 64, 22, () =>
                    {
                        Plugin.Log.LogInfo($"[LeashesPanel] Attach clicked for peer {peerId}.");
                        LeashManager.Instance?.AttachLeash(peerId);
                        Refresh(force: true);
                    }, isDynamic: true);
                }
                else if (existing != null && existing.AnchorKind == LeashAnchorKind.Holder && existing.HolderPeerId == local.PeerId)
                {
                    if (canWallAnchor)
                    {
                        CreatePanelButton(row, $"WallP_{peerId}", "Wall", AccentButtonColor, 52, 22, () =>
                        {
                            Plugin.Log.LogInfo($"[LeashesPanel] Wall clicked for peer {peerId}.");
                            LeashManager.Instance?.AttachToWall(peerId);
                            Refresh(force: true);
                        }, isDynamic: true);
                    }

                    CreatePanelButton(row, $"UnleashP_{peerId}", "Unleash", DangerButtonColor, 64, 22, () =>
                    {
                        Plugin.Log.LogInfo($"[LeashesPanel] Unleash clicked for peer {peerId}.");
                        LeashManager.Instance?.DetachLeash(peerId, DetachReason.Manual);
                        Refresh(force: true);
                    }, isDynamic: true);
                }
                else
                {
                    CreatePanelButton(row, $"Grab_{peerId}", "Grab", AccentButtonColor, 52, 22, () =>
                    {
                        Plugin.Log.LogInfo($"[LeashesPanel] Grab clicked for peer {peerId}.");
                        LeashManager.Instance?.GrabLeash(peerId);
                        Refresh(force: true);
                    }, isDynamic: true);

                    CreatePanelButton(row, $"UnleashOther_{peerId}", "Unleash", DangerButtonColor, 64, 22, () =>
                    {
                        Plugin.Log.LogInfo($"[LeashesPanel] Unleash clicked for peer {peerId}.");
                        LeashManager.Instance?.DetachLeash(peerId, DetachReason.Manual);
                        Refresh(force: true);
                    }, isDynamic: true);
                }
            }

            if (remoteCount == 0)
            {
                AddMutedRow("No other players in this stage.");
                rowCount++;
            }

            FinalizeScrollLayout(rowCount);
        }

        private void FinalizeScrollLayout(int rowCount)
        {
            if (_scrollRect != null)
            {
                bool needsScroll = rowCount > 7;
                _scrollRect.enabled = needsScroll;
                if (!needsScroll)
                    _scrollRect.verticalNormalizedPosition = 1f;
            }

            var rootRect = ContentRoot != null ? ContentRoot.GetComponent<RectTransform>() : null;
            if (rootRect != null)
                LayoutRebuilder.ForceRebuildLayoutImmediate(rootRect);

            var contentRect = _scrollContent != null ? _scrollContent.GetComponent<RectTransform>() : null;
            if (contentRect != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(contentRect);
                if (_scrollRect != null && !_scrollRect.enabled)
                    contentRect.anchoredPosition = Vector2.zero;
            }
        }

        private GameObject CreateListRow(string text)
        {
            var row = UIFactory.CreateHorizontalGroup(
                _scrollContent,
                "Row",
                false,
                false,
                true,
                true,
                4,
                new Vector4(6, 3, 6, 3),
                ElementBgColor,
                TextAnchor.MiddleLeft);
            UIFactory.SetLayoutElement(row, minHeight: 28, preferredHeight: 28, flexibleWidth: 9999, flexibleHeight: 0);

            var label = UIFactory.CreateLabel(row, "Label", text, TextAnchor.MiddleLeft, Color.white, true, 12);
            label.raycastTarget = false;
            UIFactory.SetLayoutElement(label.gameObject, minWidth: 120, flexibleWidth: 9999);

            return row;
        }

        private void AddMutedRow(string message)
        {
            var row = UIFactory.CreateHorizontalGroup(
                _scrollContent,
                "MutedRow",
                false,
                false,
                true,
                true,
                4,
                new Vector4(6, 3, 6, 3),
                Color.clear,
                TextAnchor.MiddleLeft);
            UIFactory.SetLayoutElement(row, minHeight: 24, preferredHeight: 24, flexibleWidth: 9999, flexibleHeight: 0);

            var label = UIFactory.CreateLabel(row, "MutedLabel", message, TextAnchor.MiddleLeft, TextMuted, true, 12);
            label.raycastTarget = false;
            UIFactory.SetLayoutElement(label.gameObject, flexibleWidth: 9999);
        }

        private void SyncCursorState(bool uiActive)
        {
            try
            {
                if (uiActive)
                {
                    if (CursorController.Instance != null)
                    {
                        CursorController.SetVisible(true);
                    }
                    else
                    {
                        Cursor.lockState = CursorLockMode.None;
                        Cursor.visible = true;
                    }
                }
                else
                {
                    bool inGame = InGameManager.Instance != null;
                    bool shouldBeVisible;

                    if (inGame)
                    {
                        var ui = InGameUiManager.Instance;
                        bool gameMenuOpen = ui != null &&
                            (ui.IsOpenSomeUi || (ui.basePanelStack != null && ui.basePanelStack.Count > 0));
                        shouldBeVisible = gameMenuOpen || _savedCursorVisible;
                        _savedCursorVisible = false;
                    }
                    else
                    {
                        shouldBeVisible = true;
                        _savedCursorVisible = false;
                    }

                    if (CursorController.Instance != null)
                    {
                        CursorController.SetVisible(shouldBeVisible);
                    }
                    else
                    {
                        Cursor.lockState = shouldBeVisible ? CursorLockMode.None : CursorLockMode.Locked;
                        Cursor.visible = shouldBeVisible;
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"[LeashesPanel] Error syncing cursor state: {ex}");
            }
        }
    }
}
