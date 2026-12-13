using System;
using System.Collections.Generic;
using System.Text;
using SFM.Multiplayer.Configuration;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UniverseLib.UI;
using UniverseLib.UI.Models;
using Color = UnityEngine.Color;
using Object = UnityEngine.Object;

namespace SFM.Multiplayer.UI;

public class BansTab
{
	public GameObject Root { get; }

	private readonly Text _headerLabel;
	private readonly Text _emptyLabel;
	private readonly GameObject _bansListContent;
	private readonly ScrollRect? _scrollRect;
	private readonly ButtonRef _reloadButton;
	private readonly UnityAction _reloadClickAction;
	private readonly List<ButtonRef> _unbanButtons = new();
	private readonly List<UnityAction> _unbanClickActions = new();

	private bool _dirty = true;
	private float _updateTimer;
	private string? _lastBansSummary;

	public BansTab(GameObject parent)
	{
		Root = UIFactory.CreateVerticalGroup(parent, "BansTab", true, false, true, true, 8, new Vector4(10, 10, 10, 10), UIHelpers.PanelBgColor);
		UIFactory.SetLayoutElement(Root, flexibleWidth: 9999, flexibleHeight: 9999);

		var headerRow = UIFactory.CreateHorizontalGroup(Root, "BansHeaderRow", false, false, true, true, 6, new Vector4(0, 0, 0, 0), Color.clear, TextAnchor.MiddleLeft);
		UIFactory.SetLayoutElement(headerRow, minHeight: 26, preferredHeight: 26, flexibleWidth: 9999, flexibleHeight: 0);

		_headerLabel = UIFactory.CreateLabel(headerRow, "BansHeader", "<b>Banned Players (0)</b>", TextAnchor.MiddleLeft, Color.white, true, 14);
		_headerLabel.raycastTarget = false;
		UIFactory.SetLayoutElement(_headerLabel.gameObject, minHeight: 24, flexibleWidth: 1, flexibleHeight: 0);

		_reloadButton = UIFactory.CreateButton(headerRow, "ReloadBansBtn", "Reload", UIHelpers.ButtonNormalColor);
		UIFactory.SetLayoutElement(_reloadButton.Component.gameObject, minWidth: 64, preferredWidth: 64, minHeight: 22, preferredHeight: 22, flexibleWidth: 0, flexibleHeight: 0);
		_reloadButton.Component.interactable = true;
		_reloadButton.ButtonText.fontSize = 11;
		_reloadButton.ButtonText.raycastTarget = false;
		_reloadClickAction = (Action)(() =>
		{
			Plugin.Log.LogInfo("[BansTab] Reload button clicked.");
			Plugin.BanService.Reload();
			Refresh(force: true);
		});
		_reloadButton.Component.onClick.AddListener(_reloadClickAction);

		_emptyLabel = UIFactory.CreateLabel(Root, "BansEmptyLabel", "No players are currently banned.", TextAnchor.MiddleCenter, UIHelpers.TextMuted, false, 12);
		_emptyLabel.raycastTarget = false;
		UIFactory.SetLayoutElement(_emptyLabel.gameObject, minHeight: 28, flexibleWidth: 9999, flexibleHeight: 0);

		var scrollObj = UIFactory.CreateScrollView(Root, "BansScrollView", out _bansListContent, out _, UIHelpers.ElementBgColor);
		UIFactory.SetLayoutElement(scrollObj, minHeight: 120, flexibleWidth: 9999, flexibleHeight: 9999);
		_scrollRect = scrollObj.GetComponent<ScrollRect>();

		Plugin.BanService.OnBansChanged += () => _dirty = true;
		Refresh(force: true);
	}

	public void Update()
	{
		_updateTimer += Time.unscaledDeltaTime;
		if (_updateTimer < 0.25f)
			return;
		_updateTimer = 0f;

		if (_dirty)
			Refresh(force: true);
	}

	public void Refresh(bool force = false)
	{
		_dirty = false;
		var bans = Plugin.BanService.BannedPlayers;
		string bansSummary = BuildBansSummary(bans);

		_headerLabel.text = $"<b>Banned Players ({bans.Count})</b>";

		bool isEmpty = bans.Count == 0;
		if (_emptyLabel.gameObject.activeSelf != isEmpty)
			_emptyLabel.gameObject.SetActive(isEmpty);

		if (!force && string.Equals(bansSummary, _lastBansSummary, StringComparison.Ordinal))
			return;

		_lastBansSummary = bansSummary;

		_unbanButtons.Clear();
		_unbanClickActions.Clear();
		for (int i = _bansListContent.transform.childCount - 1; i >= 0; i--)
		{
			var child = _bansListContent.transform.GetChild(i);
			child.SetParent(null, false);
			Object.Destroy(child.gameObject);
		}

		for (int i = 0; i < bans.Count; i++)
		{
			var entry = bans[i];
			CreateBanRow(entry, i);
		}

		if (_scrollRect != null)
		{
			bool needsScroll = bans.Count > 8;
			_scrollRect.enabled = needsScroll;
			if (!needsScroll)
				_scrollRect.verticalNormalizedPosition = 1f;
		}

		var rootRect = Root.GetComponent<RectTransform>();
		if (rootRect != null)
			LayoutRebuilder.ForceRebuildLayoutImmediate(rootRect);

		var contentRect = _bansListContent.GetComponent<RectTransform>();
		if (contentRect != null)
		{
			LayoutRebuilder.ForceRebuildLayoutImmediate(contentRect);
			if (_scrollRect != null && !_scrollRect.enabled)
				contentRect.anchoredPosition = Vector2.zero;
		}

		if (Root.activeInHierarchy)
		{
			var es = EventSystem.current;
			Plugin.Log.LogInfo($"[BansTab] Refresh: rendered {bans.Count} ban(s). ScrollEnabled={_scrollRect != null && _scrollRect.enabled}, EventSystem={es?.name ?? "null"}, DragThreshold={es?.pixelDragThreshold ?? -1}");
		}
	}

	private static string BuildBansSummary(IReadOnlyList<BannedPlayerEntry> bans)
	{
		if (bans.Count == 0)
			return string.Empty;

		var sb = new StringBuilder();
		for (int i = 0; i < bans.Count; i++)
		{
			sb.Append(bans[i].Identifier).Append('\0').Append(bans[i].PlayerName).Append('\n');
		}
		return sb.ToString();
	}

	private void CreateBanRow(BannedPlayerEntry entry, int index)
	{
		var row = UIFactory.CreateHorizontalGroup(_bansListContent, $"BanRow_{index}", false, false, true, true, 6, new Vector4(4, 4, 6, 6), UIHelpers.HeaderBgColor, TextAnchor.MiddleLeft);
		UIFactory.SetLayoutElement(row, minHeight: 32, preferredHeight: 32, flexibleWidth: 9999, flexibleHeight: 0);

		var nameLabel = UIFactory.CreateLabel(row, "BanPlayerName", $"<b>{entry.PlayerName}</b>", TextAnchor.MiddleLeft, Color.white, true, 12);
		nameLabel.raycastTarget = false;
		UIFactory.SetLayoutElement(nameLabel.gameObject, minWidth: 80, flexibleWidth: 1);

		var idLabel = UIFactory.CreateLabel(row, "BanIdentifier", entry.Identifier, TextAnchor.MiddleLeft, UIHelpers.TextMuted, false, 12);
		idLabel.raycastTarget = false;
		UIFactory.SetLayoutElement(idLabel.gameObject, minWidth: 110, flexibleWidth: 1);

		var unbanBtn = UIFactory.CreateButton(row, $"UnbanBtn_{index}", "Unban", UIHelpers.ButtonHighlightColor);
		UIFactory.SetLayoutElement(unbanBtn.Component.gameObject, minWidth: 64, preferredWidth: 64, minHeight: 22, preferredHeight: 22, flexibleWidth: 0, flexibleHeight: 0);
		unbanBtn.Component.interactable = true;
		if (unbanBtn.Component.targetGraphic != null)
			unbanBtn.Component.targetGraphic.raycastTarget = true;
		unbanBtn.ButtonText.fontSize = 11;
		unbanBtn.ButtonText.raycastTarget = false;
		_unbanButtons.Add(unbanBtn);

		string identifier = entry.Identifier;
		UnityAction clickAction = (Action)(() =>
		{
			Plugin.Log.LogInfo($"[BansTab] Unban button clicked for '{identifier}'.");
			if (Plugin.BanService.Unban(identifier))
				Refresh(force: true);
		});
		_unbanClickActions.Add(clickAction);
		unbanBtn.Component.onClick.AddListener(clickAction);
	}
}
