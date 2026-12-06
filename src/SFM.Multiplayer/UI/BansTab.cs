using System.Collections.Generic;
using SFM.Multiplayer.Configuration;
using UnityEngine;
using UnityEngine.UI;
using UniverseLib.UI;
using UniverseLib.UI.Models;
using Color = UnityEngine.Color;

namespace SFM.Multiplayer.UI;

public class BansTab
{
	public GameObject Root { get; }

	private readonly Text _headerLabel;
	private readonly Text _emptyLabel;
	private readonly GameObject _bansListContent;
	private readonly List<ButtonRef> _unbanButtons = new();

	private bool _dirty = true;
	private float _updateTimer;

	public BansTab(GameObject parent)
	{
		Root = UIFactory.CreateVerticalGroup(parent, "BansTab", true, false, true, true, 8, new Vector4(10, 10, 10, 10), UIHelpers.PanelBgColor);
		UIFactory.SetLayoutElement(Root, flexibleWidth: 9999, flexibleHeight: 9999);

		_headerLabel = UIFactory.CreateLabel(Root, "BansHeader", "<b>Banned Players (0)</b>", TextAnchor.MiddleLeft, Color.white, true, 14);
		_headerLabel.raycastTarget = false;
		UIFactory.SetLayoutElement(_headerLabel.gameObject, minHeight: 24, flexibleWidth: 9999, flexibleHeight: 0);

		_emptyLabel = UIFactory.CreateLabel(Root, "BansEmptyLabel", "No players are currently banned.", TextAnchor.MiddleCenter, UIHelpers.TextMuted, false, 12);
		_emptyLabel.raycastTarget = false;
		UIFactory.SetLayoutElement(_emptyLabel.gameObject, minHeight: 28, flexibleWidth: 9999, flexibleHeight: 0);

		var scrollObj = UIFactory.CreateScrollView(Root, "BansScrollView", out _bansListContent, out _, UIHelpers.ElementBgColor);
		UIFactory.SetLayoutElement(scrollObj, flexibleWidth: 9999, flexibleHeight: 9999);

		Plugin.BanService.OnBansChanged += () => _dirty = true;
		Refresh();
	}

	public void Update()
	{
		_updateTimer += Time.unscaledDeltaTime;
		if (_updateTimer < 0.25f)
			return;
		_updateTimer = 0f;

		if (_dirty)
			Refresh();
	}

	public void Refresh()
	{
		_dirty = false;
		var bans = Plugin.BanService.BannedPlayers;
		_headerLabel.text = $"<b>Banned Players ({bans.Count})</b>";

		bool isEmpty = bans.Count == 0;
		if (_emptyLabel.gameObject.activeSelf != isEmpty)
			_emptyLabel.gameObject.SetActive(isEmpty);

		_unbanButtons.Clear();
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

		var contentRect = _bansListContent.GetComponent<RectTransform>();
		if (contentRect != null)
			LayoutRebuilder.ForceRebuildLayoutImmediate(contentRect);
	}

	private void CreateBanRow(BannedPlayerEntry entry, int index)
	{
		var row = UIFactory.CreateHorizontalGroup(_bansListContent, $"BanRow_{index}", false, false, true, true, 6, new Vector4(6, 4, 6, 4), UIHelpers.HeaderBgColor, TextAnchor.MiddleLeft);
		UIFactory.SetLayoutElement(row, minHeight: 28, preferredHeight: 28, flexibleWidth: 9999, flexibleHeight: 0);

		var nameLabel = UIFactory.CreateLabel(row, "BanPlayerName", $"<b>{entry.PlayerName}</b>", TextAnchor.MiddleLeft, Color.white, true, 12);
		nameLabel.raycastTarget = false;
		UIFactory.SetLayoutElement(nameLabel.gameObject, minWidth: 80, flexibleWidth: 1);

		var idLabel = UIFactory.CreateLabel(row, "BanIdentifier", entry.Identifier, TextAnchor.MiddleLeft, UIHelpers.TextMuted, false, 12);
		idLabel.raycastTarget = false;
		UIFactory.SetLayoutElement(idLabel.gameObject, minWidth: 110, flexibleWidth: 1);

		var unbanBtn = UIFactory.CreateButton(row, $"UnbanBtn_{index}", "Unban", UIHelpers.ButtonHighlightColor);
		UIFactory.SetLayoutElement(unbanBtn.Component.gameObject, minWidth: 64, preferredWidth: 64, minHeight: 22, preferredHeight: 22, flexibleWidth: 0, flexibleHeight: 0);
		unbanBtn.ButtonText.fontSize = 11;
		unbanBtn.ButtonText.raycastTarget = false;
		_unbanButtons.Add(unbanBtn);

		string identifier = entry.Identifier;
		unbanBtn.OnClick += () =>
		{
			Plugin.Log.LogInfo($"[BansTab] Unban button clicked for '{identifier}'.");
			if (Plugin.BanService.Unban(identifier))
				Refresh();
		};
	}
}
