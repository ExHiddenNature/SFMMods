using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using SFM.Multiplayer.Core;
using SFM.Multiplayer.Networking;
using SFM.Multiplayer.Networking.Serialization.Packets;
using Steamworks;
using UnityEngine;
using UnityEngine.UI;
using UniverseLib.UI;
using UniverseLib.UI.Models;
using UniverseLib.UI.Widgets.ScrollView;
using Color = UnityEngine.Color;

namespace SFM.Multiplayer.UI;

public class SteamFriendsView : ICellPoolDataSource<SteamFriendsView.FriendCell>
{
	private const float InviteCooldownSeconds = 5f;
	private const float AutoRefreshIntervalSeconds = 3.0f;
	private static readonly Color PlaceholderAvatarColor = new(0.25f, 0.25f, 0.28f, 1f);

	private static readonly PropertyInfo? SteamFriendsInternalProp =
		typeof(SteamFriends).GetProperty("Internal", BindingFlags.Static | BindingFlags.NonPublic);
	private static readonly MethodInfo? RequestFriendRichPresenceMethod =
		SteamFriendsInternalProp?.PropertyType.GetMethod("RequestFriendRichPresence", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

	public GameObject Root { get; }

	public int ItemCount => _filteredEntries.Count;

	private readonly Action _onBack;
	private readonly InputFieldRef _searchInput;
	private readonly Text _emptyLabel;
	private readonly ScrollPool<FriendCell> _scrollPool;
	private readonly GameObject _scrollPoolRoot;

	private readonly List<FriendEntry> _allEntries = new();
	private readonly List<FriendEntry> _filteredEntries = new();
	private readonly Dictionary<ulong, float> _inviteCooldownUntil = new();
	private readonly Dictionary<ulong, Texture2D> _avatarCache = new();
	private readonly HashSet<ulong> _avatarLoading = new();
	private readonly HashSet<ulong> _avatarMissing = new();

	private string _searchQuery = "";
	private bool _scrollPoolInitialized;
	private bool _friendsDirty;
	private float _dirtyTimer;
	private float _cooldownTickTimer;

	public sealed class FriendCell : ICell
	{
		public Action<int>? OnInviteClicked;

		public int CurrentDataIndex { get; set; } = -1;
		public ulong BoundSteamId { get; set; }
		public ButtonRef InviteButton { get; private set; } = null!;
		public RawImage AvatarImage { get; private set; } = null!;
		public Text NameLabel { get; private set; } = null!;
		public int LastRemainingSeconds { get; set; } = -1;
		public bool? LastCanInvite { get; set; }

		public float DefaultHeight => 34f;
		public GameObject UIRoot { get; set; } = null!;
		public RectTransform Rect { get; set; } = null!;
		public bool Enabled => UIRoot != null && UIRoot.activeSelf;

		public void Enable() => UIRoot.SetActive(true);
		public void Disable() => UIRoot.SetActive(false);

		public GameObject CreateContent(GameObject parent)
		{
			UIRoot = UIFactory.CreateHorizontalGroup(parent, "FriendCell", false, false, true, true, 6, new Vector4(6, 4, 6, 4), UIHelpers.HeaderBgColor, TextAnchor.MiddleLeft);
			Rect = UIRoot.GetComponent<RectTransform>();
			Rect.anchorMin = new Vector2(0, 1);
			Rect.anchorMax = new Vector2(1, 1);
			Rect.pivot = new Vector2(0.5f, 1);
			Rect.sizeDelta = new Vector2(0, DefaultHeight);
			UIFactory.SetLayoutElement(UIRoot, minWidth: 100, flexibleWidth: 9999, minHeight: 34, flexibleHeight: 0);

			UIRoot.SetActive(false);

			InviteButton = UIFactory.CreateButton(UIRoot, "InviteBtn", "Invite", UIHelpers.ButtonHighlightColor);
			UIFactory.SetLayoutElement(InviteButton.Component.gameObject, minWidth: 68, preferredWidth: 68, minHeight: 24, flexibleWidth: 0);
			InviteButton.ButtonText.fontSize = 11;
			InviteButton.OnClick += () =>
			{
				if (CurrentDataIndex >= 0)
					OnInviteClicked?.Invoke(CurrentDataIndex);
			};

			var avatarObj = UIFactory.CreateUIObject("Avatar", UIRoot, new Vector2(24, 24));
			UIFactory.SetLayoutElement(avatarObj, minWidth: 24, preferredWidth: 24, minHeight: 24, preferredHeight: 24, flexibleWidth: 0, flexibleHeight: 0);
			AvatarImage = avatarObj.AddComponent<RawImage>();
			AvatarImage.color = PlaceholderAvatarColor;

			NameLabel = UIFactory.CreateLabel(UIRoot, "FriendLabel", "", TextAnchor.MiddleLeft, Color.white, false, 12);
			NameLabel.horizontalOverflow = HorizontalWrapMode.Wrap;
			UIFactory.SetLayoutElement(NameLabel.gameObject, minHeight: 24, flexibleWidth: 1);

			return UIRoot;
		}
	}

	private readonly struct FriendEntry
	{
		public readonly Friend Friend;
		public readonly string Name;
		public readonly int Tier;
		public readonly Color NameColor;
		public readonly string DisplayText;

		public FriendEntry(Friend friend, string name, int tier, Color nameColor, string gameSuffix)
		{
			Friend = friend;
			Name = name;
			Tier = tier;
			NameColor = nameColor;
			DisplayText = string.IsNullOrEmpty(gameSuffix) ? name : $"{name}{gameSuffix}";
		}
	}

	public SteamFriendsView(GameObject parent, Action onBack)
	{
		_onBack = onBack;

		Root = UIFactory.CreateVerticalGroup(parent, "SteamFriendsView", true, false, true, true, 6, new Vector4(0, 0, 0, 0), Color.clear);
		UIFactory.SetLayoutElement(Root, flexibleWidth: 9999, flexibleHeight: 9999);

		// Header Row
		var headerRow = UIFactory.CreateHorizontalGroup(Root, "FriendsHeaderRow", false, false, true, true, 6, new Vector4(0, 0, 0, 0), Color.clear);
		UIFactory.SetLayoutElement(headerRow, minHeight: 30, preferredHeight: 30, flexibleWidth: 9999, flexibleHeight: 0);

		var titleLabel = UIFactory.CreateLabel(headerRow, "FriendsTitle", "<b>Invite Steam Friend</b>", TextAnchor.MiddleLeft, Color.white, true, 14);
		UIFactory.SetLayoutElement(titleLabel.gameObject, minHeight: 28, flexibleWidth: 1);

		var refreshBtn = UIFactory.CreateButton(headerRow, "RefreshFriendsBtn", "Refresh", UIHelpers.ButtonNormalColor);
		UIFactory.SetLayoutElement(refreshBtn.Component.gameObject, minWidth: 68, minHeight: 28, flexibleWidth: 0);
		refreshBtn.OnClick += () =>
		{
			_friendsDirty = false;
			_dirtyTimer = 0f;
			RequestPlayingFriendsRichPresence();
			RebuildFriendSnapshot();
			ApplyFilter(jumpToTop: false);
		};

		var backBtn = UIFactory.CreateButton(headerRow, "BackBtn", "Back", UIHelpers.ButtonHighlightColor);
		UIFactory.SetLayoutElement(backBtn.Component.gameObject, minWidth: 64, minHeight: 28, flexibleWidth: 0);
		backBtn.OnClick += () => _onBack.Invoke();

		// Note Banner
		var noteBox = UIFactory.CreateVerticalGroup(Root, "FriendsNoteBox", true, false, true, true, 0, new Vector4(6, 6, 8, 8), new Color(0.28f, 0.22f, 0.08f, 0.92f));
		UIFactory.SetLayoutElement(noteBox, minHeight: 40, preferredHeight: 44, flexibleWidth: 9999, flexibleHeight: 0);

		var noteLabel = UIFactory.CreateLabel(noteBox, "FriendsNoteLabel",
			"<color=#F3CC4D>The player must have Secret Flasher Manaka running with the multiplayer mod enabled, otherwise Steam will launch the wrong app.</color>",
			TextAnchor.MiddleLeft, Color.white, true, 11);
		noteLabel.horizontalOverflow = HorizontalWrapMode.Wrap;
		UIFactory.SetLayoutElement(noteLabel.gameObject, minHeight: 28, flexibleWidth: 9999, flexibleHeight: 0);

		// Search Box
		var searchRow = UIFactory.CreateHorizontalGroup(Root, "SearchRow", false, false, true, true, 6, new Vector4(0, 0, 0, 0), Color.clear);
		UIFactory.SetLayoutElement(searchRow, minHeight: 30, preferredHeight: 30, flexibleWidth: 9999, flexibleHeight: 0);

		var searchLabel = UIFactory.CreateLabel(searchRow, "SearchLabel", "Search:", TextAnchor.MiddleLeft, Color.white, true, 12);
		UIFactory.SetLayoutElement(searchLabel.gameObject, minWidth: 52, flexibleWidth: 0);

		_searchInput = UIFactory.CreateInputField(searchRow, "FriendSearchInput", "Filter by name...");
		UIFactory.SetLayoutElement(_searchInput.Component.gameObject, minHeight: 28, flexibleWidth: 1);
		_searchInput.OnValueChanged += val =>
		{
			_searchQuery = val ?? "";
			ApplyFilter(jumpToTop: true);
		};

		// Empty / Status Label
		_emptyLabel = UIFactory.CreateLabel(Root, "FriendsEmptyLabel", "No matching friends found.", TextAnchor.MiddleCenter, UIHelpers.TextMuted, false, 12);
		UIFactory.SetLayoutElement(_emptyLabel.gameObject, minHeight: 24, preferredHeight: 24, flexibleWidth: 9999, flexibleHeight: 0);
		_emptyLabel.gameObject.SetActive(false);

		// Pooled Friends Scroll List
		_scrollPool = UIFactory.CreateScrollPool<FriendCell>(Root, "FriendsScrollPool", out _scrollPoolRoot, out var scrollContent, UIHelpers.ElementBgColor);
		UIFactory.SetLayoutElement(_scrollPoolRoot, minHeight: 160, flexibleWidth: 9999, flexibleHeight: 9999);
		if (scrollContent.TryGetComponent<VerticalLayoutGroup>(out var contentLayout))
			contentLayout.spacing = 4;

		SteamFriends.OnPersonaStateChange += OnSteamFriendUpdated;
		SteamFriends.OnFriendRichPresenceUpdate += OnSteamFriendUpdated;

		Root.SetActive(false);
	}

	public void Open()
	{
		Root.SetActive(true);
		_friendsDirty = false;
		_dirtyTimer = 0f;

		RequestPlayingFriendsRichPresence();
		RebuildFriendSnapshot();
		ApplyFilter(jumpToTop: true);

		if (!_scrollPoolInitialized)
		{
			_scrollPoolInitialized = true;
			_scrollPool.Initialize(this);
		}
	}

	public void Close()
	{
		Root.SetActive(false);
	}

	public void Update()
	{
		if (!Root.activeSelf)
			return;

		if (_friendsDirty)
		{
			_dirtyTimer += Time.unscaledDeltaTime;
			if (_dirtyTimer >= AutoRefreshIntervalSeconds)
			{
				_friendsDirty = false;
				_dirtyTimer = 0f;
				RebuildFriendSnapshot();
				ApplyFilter(jumpToTop: false);
			}
		}

		_cooldownTickTimer += Time.unscaledDeltaTime;
		if (_cooldownTickTimer >= 0.25f)
		{
			_cooldownTickTimer = 0f;
			UpdateVisibleInviteButtons();
		}
	}

	public void OnCellBorrowed(FriendCell cell)
	{
		cell.OnInviteClicked += OnInviteIndexClicked;
	}

	public void SetCell(FriendCell cell, int index)
	{
		if (index < 0 || index >= _filteredEntries.Count)
		{
			cell.CurrentDataIndex = -1;
			cell.BoundSteamId = 0;
			cell.Disable();
			return;
		}

		cell.Enable();
		cell.CurrentDataIndex = index;

		var entry = _filteredEntries[index];
		ulong steamId = entry.Friend.Id;
		cell.BoundSteamId = steamId;
		cell.LastRemainingSeconds = -1;
		cell.LastCanInvite = null;

		cell.NameLabel.text = entry.DisplayText;
		cell.NameLabel.color = entry.NameColor;

		UpdateCellInviteButton(cell, CanInvite(), Time.unscaledTime);
		BindOrFetchAvatar(cell, entry.Friend, steamId);
	}

	private void OnSteamFriendUpdated(Friend _)
	{
		if (Root.activeSelf)
			_friendsDirty = true;
	}

	private static void RequestPlayingFriendsRichPresence()
	{
		if (!SteamworksTransport.IsSteamAvailable || SteamFriendsInternalProp == null || RequestFriendRichPresenceMethod == null)
			return;

		try
		{
			object? internalFriends = SteamFriendsInternalProp.GetValue(null);
			if (internalFriends == null)
				return;

			foreach (var friend in SteamFriends.GetFriends())
			{
				if (friend.IsPlayingThisGame)
					RequestFriendRichPresenceMethod.Invoke(internalFriends, new object[] { friend.Id });
			}
		}
		catch (Exception ex)
		{
			Plugin.Log.LogWarning($"[SteamFriendsView] Failed to request friend rich presence: {ex.Message}");
		}
	}

	private void RebuildFriendSnapshot()
	{
		_allEntries.Clear();

		if (!SteamworksTransport.IsSteamAvailable)
		{
			_emptyLabel.text = "Steam is not available.";
			_emptyLabel.gameObject.SetActive(true);
			return;
		}

		try
		{
			foreach (var friend in SteamFriends.GetFriends())
			{
				string friendName = string.IsNullOrEmpty(friend.Name) ? friend.Id.ToString() : friend.Name;
				_allEntries.Add(ClassifyFriend(friend, friendName));
			}

			_allEntries.Sort((a, b) =>
			{
				int tierCmp = a.Tier.CompareTo(b.Tier);
				return tierCmp != 0 ? tierCmp : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
			});
		}
		catch (Exception ex)
		{
			Plugin.Log.LogError($"[SteamFriendsView] Failed to enumerate Steam friends: {ex}");
			_allEntries.Clear();
			_emptyLabel.text = "Failed to load Steam friends.";
			_emptyLabel.gameObject.SetActive(true);
		}
	}

	private void ApplyFilter(bool jumpToTop)
	{
		_filteredEntries.Clear();

		if (!SteamworksTransport.IsSteamAvailable)
		{
			_emptyLabel.text = "Steam is not available.";
			_emptyLabel.gameObject.SetActive(true);
			if (_scrollPoolInitialized)
				_scrollPool.Refresh(true, jumpToTop);
			return;
		}

		string query = _searchQuery.Trim();
		if (string.IsNullOrEmpty(query))
		{
			_filteredEntries.AddRange(_allEntries);
		}
		else
		{
			foreach (var entry in _allEntries)
			{
				if (entry.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
					_filteredEntries.Add(entry);
			}
		}

		if (_filteredEntries.Count == 0)
		{
			_emptyLabel.text = string.IsNullOrEmpty(query) ? "No Steam friends found." : "No matching friends found.";
			_emptyLabel.gameObject.SetActive(true);
		}
		else
		{
			_emptyLabel.gameObject.SetActive(false);
		}

		if (_scrollPoolInitialized)
			_scrollPool.Refresh(true, jumpToTop);
	}

	private static FriendEntry ClassifyFriend(Friend friend, string friendName)
	{
		bool hasGame = friend.GameInfo.HasValue;
		bool isSfm = hasGame
			&& friend.IsPlayingThisGame
			&& string.Equals(friend.GetRichPresence(SteamworksTransport.RichPresenceTypeKey), SteamworksTransport.RichPresenceTypeValue, StringComparison.Ordinal);

		if (isSfm)
			return new FriendEntry(friend, friendName, 0, UIHelpers.SuccessGreen, " (Secret Flasher Manaka)");

		if (hasGame)
			return new FriendEntry(friend, friendName, 1, UIHelpers.SuccessGreen, " (Playing another game)");

		if (friend.IsOnline)
			return new FriendEntry(friend, friendName, 2, UIHelpers.AccentBlue, "");

		return new FriendEntry(friend, friendName, 3, UIHelpers.TextMuted, "");
	}

	private void OnInviteIndexClicked(int dataIndex)
	{
		if (!CanInvite() || dataIndex < 0 || dataIndex >= _filteredEntries.Count)
			return;

		var friend = _filteredEntries[dataIndex].Friend;
		ulong steamId = friend.Id;

		if (_inviteCooldownUntil.TryGetValue(steamId, out float until) && Time.unscaledTime < until)
			return;

		try
		{
			string connectString = $"{SteamworksTransport.ConnectPrefix}{NetworkManager.HostPeerId}";
			bool invited = friend.InviteToGame(connectString);
			if (invited)
			{
				Plugin.Log.LogInfo($"[SteamFriendsView] Sent game invite to '{friend.Name}' ({steamId}) with '{connectString}'.");
				if (NetworkManager.IsHost)
					NetworkManager.AllowSteamPlayer(steamId);
				else
					new PacketSteamInviteNotify { InvitedSteamId = steamId }.Send();
			}
			else
			{
				Plugin.Log.LogWarning($"[SteamFriendsView] InviteUserToGame returned false for '{friend.Name}' ({steamId}).");
			}

			_inviteCooldownUntil[steamId] = Time.unscaledTime + InviteCooldownSeconds;
			UpdateVisibleInviteButtons();
		}
		catch (Exception ex)
		{
			Plugin.Log.LogError($"[SteamFriendsView] Error inviting friend '{friend.Name}': {ex}");
		}
	}

	private void UpdateVisibleInviteButtons()
	{
		if (!_scrollPoolInitialized)
			return;

		bool canInvite = CanInvite();
		float now = Time.unscaledTime;

		foreach (var cell in _scrollPool.CellPool)
		{
			if (!cell.Enabled || cell.BoundSteamId == 0)
				continue;

			UpdateCellInviteButton(cell, canInvite, now);
		}
	}

	private void UpdateCellInviteButton(FriendCell cell, bool canInvite, float now)
	{
		int remaining = 0;
		if (_inviteCooldownUntil.TryGetValue(cell.BoundSteamId, out float until))
		{
			if (now < until)
				remaining = Mathf.CeilToInt(until - now);
			else
				_inviteCooldownUntil.Remove(cell.BoundSteamId);
		}

		if (cell.LastRemainingSeconds == remaining && cell.LastCanInvite == canInvite)
			return;

		cell.LastRemainingSeconds = remaining;
		cell.LastCanInvite = canInvite;

		cell.InviteButton.Component.interactable = canInvite && remaining <= 0;
		cell.InviteButton.ButtonText.text = remaining > 0 ? $"Wait {remaining}s" : "Invite";
	}

	internal static bool CanInvite()
	{
		return SteamworksTransport.IsSteamAvailable
			&& NetworkManager.IsConnected
			&& NetworkManager.Transport is SteamworksTransport
			&& (NetworkManager.IsHost || (NetworkManager.IsHandshakeComplete && NetworkManager.HostPeerId != 0));
	}

	private void BindOrFetchAvatar(FriendCell cell, Friend friend, ulong steamId)
	{
		if (_avatarCache.TryGetValue(steamId, out var cachedTex) && cachedTex != null)
		{
			SetAvatarTexture(cell.AvatarImage, cachedTex);
			return;
		}

		cell.AvatarImage.texture = null;
		cell.AvatarImage.color = PlaceholderAvatarColor;

		if (_avatarMissing.Contains(steamId) || !_avatarLoading.Add(steamId))
			return;

		_ = FetchAvatarAsync(friend, steamId);
	}

	private async Task FetchAvatarAsync(Friend friend, ulong steamId)
	{
		try
		{
			var imgOpt = await friend.GetSmallAvatarAsync();
			if (!imgOpt.HasValue)
			{
				MainThreadDispatcher.Enqueue(() => _avatarMissing.Add(steamId));
				return;
			}

			var img = imgOpt.Value;
			if (img.Width == 0 || img.Height == 0 || img.Data == null || img.Data.Length == 0)
			{
				MainThreadDispatcher.Enqueue(() => _avatarMissing.Add(steamId));
				return;
			}

			MainThreadDispatcher.Enqueue(() =>
			{
				try
				{
#pragma warning disable ULib009
					var tex = new Texture2D((int)img.Width, (int)img.Height, TextureFormat.RGBA32, false);
#pragma warning restore ULib009
					tex.hideFlags = HideFlags.HideAndDontSave;
					tex.LoadRawTextureData(img.Data);
					tex.Apply(false, true);
					_avatarCache[steamId] = tex;

					if (_scrollPoolInitialized)
					{
						foreach (var cell in _scrollPool.CellPool)
						{
							if (cell.Enabled && cell.BoundSteamId == steamId && cell.AvatarImage != null)
								SetAvatarTexture(cell.AvatarImage, tex);
						}
					}
				}
				catch (Exception ex)
				{
					_avatarMissing.Add(steamId);
					Plugin.Log.LogWarning($"[SteamFriendsView] Failed to create avatar texture for {steamId}: {ex.Message}");
				}
			});
		}
		catch (Exception ex)
		{
			MainThreadDispatcher.Enqueue(() => _avatarMissing.Add(steamId));
			Plugin.Log.LogWarning($"[SteamFriendsView] Failed to fetch avatar for {steamId}: {ex.Message}");
		}
		finally
		{
			MainThreadDispatcher.Enqueue(() => _avatarLoading.Remove(steamId));
		}
	}

	private static void SetAvatarTexture(RawImage rawImage, Texture2D texture)
	{
		rawImage.texture = texture;
		rawImage.uvRect = new Rect(0f, 1f, 1f, -1f);
		rawImage.color = Color.white;
	}
}
