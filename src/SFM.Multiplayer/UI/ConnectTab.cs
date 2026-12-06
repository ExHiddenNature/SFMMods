using System;
using System.Linq;
using ExposureUnnoticed2.Master.Stage;
using ExposureUnnoticed2.Object3D.Player.Scripts;
using ExposureUnnoticed2.Scripts.InGame;
using SFM.Multiplayer.Core;
using SFM.Multiplayer.Networking;
using SFM.Multiplayer.Sync;
using Steamworks;
using UnityEngine;
using UnityEngine.UI;
using UniverseLib.UI;
using UniverseLib.UI.Models;
using Color = UnityEngine.Color;

namespace SFM.Multiplayer.UI;

public class ConnectTab
{
	public GameObject Root { get; }

#if DEBUG
	private string _playerNameInput;
	private string _targetInput = "localhost:7777";
	private bool _useSteam = false;
#else
	private string _playerNameInput;
	private string _targetInput = "";
	private bool _useSteam = true;
#endif
	private string _portInput = "7777";
	private string _hostPasswordInput = "";
	private string _joinPasswordInput = "";

	private bool IsInGame => PlayerController.Instance != null && InGameManager.Instance?.CurrentStageController != null;

	// UI References
	private GameObject _nameRow = null!;
	private InputFieldRef _nameInput = null!;
	private GameObject _inGameWarningBox = null!;
	private GameObject _inviteWarningBox = null!;
	private Text _inviteWarningLabel = null!;

	// Transport Mode
	private ButtonRef _steamModeBtn = null!;
	private ButtonRef _directIpModeBtn = null!;

	// Disconnected View Controls
	private GameObject _disconnectedView = null!;
	private GameObject _steamHostRow = null!;
	private GameObject _directIpHostContainer = null!;
	private ButtonRef _hostSteamBtn = null!;
	private InputFieldRef _portInputField = null!;
	private InputFieldRef _hostPasswordField = null!;
	private ButtonRef _hostDirectBtn = null!;
	private GameObject _steamJoinInfoBox = null!;
	private GameObject _directJoinContainer = null!;
	private InputFieldRef _targetInputField = null!;
	private InputFieldRef _joinPasswordField = null!;
	private ButtonRef _joinBtn = null!;

	// Connected View Controls
	private GameObject _connectedView = null!;
	private Text _statusLabel = null!;
	private Text _peerIdLabel = null!;
	private Text _stageLabel = null!;
	private Text _peersHeaderLabel = null!;
	private GameObject _peersListContent = null!;
	private ButtonRef _disconnectBtn = null!;

	// Shared Invite Controls
	private ButtonRef _inviteFriendBtn = null!;
	private SteamFriendsView _steamFriendsView = null!;
	private bool _isShowingFriends;
	private string? _pendingInviteWarning;
	private string? _pendingNetworkError;

	private float _updateTimer;
	private bool? _lastInGame;
	private string _lastPeersSummary = "";

	public ConnectTab(GameObject parent)
	{
		if (SteamworksTransport.IsSteamAvailable && !string.IsNullOrWhiteSpace(SteamClient.Name))
		{
			_playerNameInput = SteamClient.Name;
			NetworkManager.SetName(_playerNameInput);
		}
		else
		{
#if DEBUG
			_playerNameInput = $"Manaka {DateTimeOffset.UtcNow.ToUnixTimeSeconds() % 100}";
			NetworkManager.SetName(_playerNameInput);
#else
			_playerNameInput = "Manaka";
#endif
		}

		Root = UIFactory.CreateVerticalGroup(parent, "ConnectTab", true, true, true, true, 8, new Vector4(10, 10, 10, 10), UIHelpers.PanelBgColor);
		UIFactory.SetLayoutElement(Root, flexibleWidth: 9999, flexibleHeight: 9999);

		// Shared Header: Player Name
		_nameRow = UIFactory.CreateHorizontalGroup(Root, "NameRow", false, false, true, true, 8, new Vector4(8, 4, 8, 4), UIHelpers.HeaderBgColor);
		UIFactory.SetLayoutElement(_nameRow, minHeight: 34, flexibleWidth: 9999);

		var nameLabel = UIFactory.CreateLabel(_nameRow, "NameLabel", "<b>Name:</b>", TextAnchor.MiddleLeft, Color.white, true, 13);
		UIFactory.SetLayoutElement(nameLabel.gameObject, minWidth: 50, flexibleWidth: 0);

		_nameInput = UIFactory.CreateInputField(_nameRow, "PlayerNameInput", "Player Name");
		UIFactory.SetLayoutElement(_nameInput.Component.gameObject, minWidth: 160, minHeight: 28, flexibleWidth: 1);
		_nameInput.Text = _playerNameInput;
		_nameInput.OnValueChanged += (val) =>
		{
			_playerNameInput = val ?? "";
			try
			{
				NetworkManager.SetName(_playerNameInput);
			}
			catch (Exception ex)
			{
				Plugin.Log.LogError($"[ConnectTab] Failed to set player name: {ex}");
			}
		};

		// In-Game Warning Banner
		_inGameWarningBox = UIFactory.CreateVerticalGroup(Root, "InGameWarningBox", true, true, true, true, 4, new Vector4(8, 6, 8, 6), new Color(0.28f, 0.22f, 0.08f, 0.92f));
		UIFactory.SetLayoutElement(_inGameWarningBox, minHeight: 46, flexibleWidth: 9999);

		var warnLabel = UIFactory.CreateLabel(_inGameWarningBox, "WarnLabel",
			"<color=#F3CC4D><b>Session setup unavailable in Main Menu.</b>\nPlease load or start a game save first.</color>",
			TextAnchor.MiddleCenter, Color.white, true, 12);
		UIFactory.SetLayoutElement(warnLabel.gameObject, flexibleWidth: 9999, flexibleHeight: 9999);

		// Invite Rejected (Main Menu) Warning Banner
		_inviteWarningBox = UIFactory.CreateHorizontalGroup(Root, "InviteWarningBox", false, false, true, true, 6, new Vector4(8, 6, 8, 6), new Color(0.38f, 0.16f, 0.14f, 0.95f), TextAnchor.MiddleLeft);
		UIFactory.SetLayoutElement(_inviteWarningBox, minHeight: 38, preferredHeight: 42, flexibleWidth: 9999, flexibleHeight: 0);

		_inviteWarningLabel = UIFactory.CreateLabel(_inviteWarningBox, "InviteWarnLabel", "", TextAnchor.MiddleLeft, Color.white, true, 11);
		_inviteWarningLabel.horizontalOverflow = HorizontalWrapMode.Wrap;
		UIFactory.SetLayoutElement(_inviteWarningLabel.gameObject, flexibleWidth: 1, flexibleHeight: 0);

		var dismissInviteBtn = UIFactory.CreateButton(_inviteWarningBox, "DismissInviteWarnBtn", "Dismiss", UIHelpers.ButtonNormalColor);
		UIFactory.SetLayoutElement(dismissInviteBtn.Component.gameObject, minWidth: 64, minHeight: 24, flexibleWidth: 0);
		dismissInviteBtn.ButtonText.fontSize = 11;
		dismissInviteBtn.OnClick += () =>
		{
			_pendingInviteWarning = null;
			_pendingNetworkError = null;
			Refresh();
		};
		_inviteWarningBox.SetActive(false);

		// Disconnected View
		ConstructDisconnectedView();

		// Connected View
		ConstructConnectedView();

		// Shared Invite Friend Button
		_inviteFriendBtn = UIFactory.CreateButton(Root, "InviteFriendBtn", "Invite friend", UIHelpers.ButtonHighlightColor);
		UIFactory.SetLayoutElement(_inviteFriendBtn.Component.gameObject, minHeight: 32, flexibleWidth: 9999);
		_inviteFriendBtn.OnClick += OpenFriendsView;

		// Inline Friends List Sub-View
		_steamFriendsView = new SteamFriendsView(Root, CloseFriendsView);

		SteamworksTransport.OnInviteIgnoredNotInGame += senderName =>
		{
			_pendingInviteWarning = $"<color=#FCA5A5>Ignored Steam invite from <b>{senderName}</b>: load a game save first, then ask for a new invite.</color>";
			Refresh();
		};

		NetworkManager.OnJoinRejected += reason =>
		{
			_pendingNetworkError = $"<color=#FCA5A5>{reason}</color>";
			Refresh();
		};

		// Apply initial state
		SetTransportMode(_useSteam);
		Refresh();
	}

	private void ConstructDisconnectedView()
	{
		_disconnectedView = UIFactory.CreateVerticalGroup(Root, "DisconnectedView", true, true, true, true, 8, new Vector4(0, 0, 0, 0), Color.clear);
		UIFactory.SetLayoutElement(_disconnectedView, flexibleWidth: 9999, flexibleHeight: 9999);

		// Transport Mode Section
		var modeHeader = UIFactory.CreateLabel(_disconnectedView, "TransportHeader", "<b>Transport Mode:</b>", TextAnchor.MiddleLeft, Color.white, true, 13);
		UIFactory.SetLayoutElement(modeHeader.gameObject, minHeight: 20, flexibleWidth: 9999);

		var modeBar = UIFactory.CreateHorizontalGroup(_disconnectedView, "TransportModeBar", false, false, true, true, 6, new Vector4(0, 0, 0, 0), Color.clear);
		UIFactory.SetLayoutElement(modeBar, minHeight: 30, flexibleWidth: 9999);

		_steamModeBtn = UIFactory.CreateButton(modeBar, "SteamModeBtn", "Steamworks P2P", _useSteam ? UIHelpers.ButtonHighlightColor : UIHelpers.ButtonNormalColor);
		UIFactory.SetLayoutElement(_steamModeBtn.Component.gameObject, minHeight: 28, flexibleWidth: 1);
		_steamModeBtn.OnClick += () => SetTransportMode(true);

		_directIpModeBtn = UIFactory.CreateButton(modeBar, "DirectIpModeBtn", "Direct IP", !_useSteam ? UIHelpers.ButtonHighlightColor : UIHelpers.ButtonNormalColor);
		UIFactory.SetLayoutElement(_directIpModeBtn.Component.gameObject, minHeight: 28, flexibleWidth: 1);
		_directIpModeBtn.OnClick += () => SetTransportMode(false);

		// Host Game Section
		var hostHeader = UIFactory.CreateLabel(_disconnectedView, "HostHeader", "<b>Host Game:</b>", TextAnchor.MiddleLeft, Color.white, true, 13);
		UIFactory.SetLayoutElement(hostHeader.gameObject, minHeight: 20, flexibleWidth: 9999);

		// Steam Host Row
		_steamHostRow = UIFactory.CreateHorizontalGroup(_disconnectedView, "SteamHostRow", false, false, true, true, 4, new Vector4(0, 0, 0, 0), Color.clear);
		UIFactory.SetLayoutElement(_steamHostRow, minHeight: 32, flexibleWidth: 9999);

		_hostSteamBtn = UIFactory.CreateButton(_steamHostRow, "HostSteamBtn", "Host Steam Session (AppID 480)", UIHelpers.ButtonNormalColor);
		UIFactory.SetLayoutElement(_hostSteamBtn.Component.gameObject, minHeight: 30, flexibleWidth: 9999);
		_hostSteamBtn.OnClick += OnHostSteamClicked;

		// Direct IP Host Container (Port + Optional Password)
		_directIpHostContainer = UIFactory.CreateVerticalGroup(_disconnectedView, "DirectIpHostContainer", true, true, true, true, 6, new Vector4(0, 0, 0, 0), Color.clear);
		UIFactory.SetLayoutElement(_directIpHostContainer, flexibleWidth: 9999);

		var directIpHostRow = UIFactory.CreateHorizontalGroup(_directIpHostContainer, "DirectIpHostRow", false, false, true, true, 6, new Vector4(0, 0, 0, 0), Color.clear);
		UIFactory.SetLayoutElement(directIpHostRow, minHeight: 32, flexibleWidth: 9999);

		var portLabel = UIFactory.CreateLabel(directIpHostRow, "PortLabel", "Port:", TextAnchor.MiddleLeft, Color.white, true, 12);
		UIFactory.SetLayoutElement(portLabel.gameObject, minWidth: 35, flexibleWidth: 0);

		_portInputField = UIFactory.CreateInputField(directIpHostRow, "PortInput", "7777");
		UIFactory.SetLayoutElement(_portInputField.Component.gameObject, minWidth: 70, minHeight: 28, flexibleWidth: 0);
		_portInputField.Text = _portInput;
		_portInputField.OnValueChanged += (val) => _portInput = val ?? "7777";

		_hostDirectBtn = UIFactory.CreateButton(directIpHostRow, "HostDirectBtn", "Host Direct IP", UIHelpers.ButtonNormalColor);
		UIFactory.SetLayoutElement(_hostDirectBtn.Component.gameObject, minHeight: 30, flexibleWidth: 1);
		_hostDirectBtn.OnClick += OnHostDirectClicked;

		_hostPasswordField = CreatePasswordRow(_directIpHostContainer, "HostPasswordRow", "Optional password...", val => _hostPasswordInput = val);

		// Join Game Section
		var joinHeader = UIFactory.CreateLabel(_disconnectedView, "JoinHeader", "<b>Join Game:</b>", TextAnchor.MiddleLeft, Color.white, true, 13);
		UIFactory.SetLayoutElement(joinHeader.gameObject, minHeight: 20, flexibleWidth: 9999);

		_steamJoinInfoBox = UIFactory.CreateVerticalGroup(_disconnectedView, "SteamJoinInfoBox", true, true, true, true, 4, new Vector4(8, 8, 8, 8), UIHelpers.HeaderBgColor);
		UIFactory.SetLayoutElement(_steamJoinInfoBox, minHeight: 38, flexibleWidth: 9999);

		var steamJoinLabel = UIFactory.CreateLabel(_steamJoinInfoBox, "SteamJoinInfoLabel", "Ask the host to invite you!", TextAnchor.MiddleCenter, UIHelpers.AccentCyan, true, 13);
		UIFactory.SetLayoutElement(steamJoinLabel.gameObject, flexibleWidth: 9999, flexibleHeight: 9999);

		_directJoinContainer = UIFactory.CreateVerticalGroup(_disconnectedView, "DirectJoinContainer", true, true, true, true, 6, new Vector4(0, 0, 0, 0), Color.clear);
		UIFactory.SetLayoutElement(_directJoinContainer, flexibleWidth: 9999);

		var joinRow = UIFactory.CreateHorizontalGroup(_directJoinContainer, "JoinRow", false, false, true, true, 6, new Vector4(0, 0, 0, 0), Color.clear);
		UIFactory.SetLayoutElement(joinRow, minHeight: 32, flexibleWidth: 9999);

		var targetTypeLabel = UIFactory.CreateLabel(joinRow, "TargetLabel", "IP:Port:", TextAnchor.MiddleLeft, Color.white, true, 12);
		UIFactory.SetLayoutElement(targetTypeLabel.gameObject, minWidth: 65, flexibleWidth: 0);

		_targetInputField = UIFactory.CreateInputField(joinRow, "TargetInput", "localhost:7777");
		UIFactory.SetLayoutElement(_targetInputField.Component.gameObject, minHeight: 28, flexibleWidth: 1);
		_targetInputField.Text = _targetInput;
		_targetInputField.OnValueChanged += (val) => _targetInput = val ?? "";

		_joinPasswordField = CreatePasswordRow(_directJoinContainer, "JoinPasswordRow", "Password (if required)...", val => _joinPasswordInput = val);

		_joinBtn = UIFactory.CreateButton(_directJoinContainer, "JoinBtn", "Connect to Host", UIHelpers.ButtonHighlightColor);
		UIFactory.SetLayoutElement(_joinBtn.Component.gameObject, minHeight: 32, flexibleWidth: 9999);
		_joinBtn.OnClick += OnJoinClicked;
	}

	private static InputFieldRef CreatePasswordRow(GameObject parent, string rowName, string placeholder, Action<string> onValueChanged)
	{
		var row = UIFactory.CreateHorizontalGroup(parent, rowName, false, false, true, true, 6, new Vector4(0, 0, 0, 0), Color.clear);
		UIFactory.SetLayoutElement(row, minHeight: 30, flexibleWidth: 9999);

		var label = UIFactory.CreateLabel(row, "PasswordLabel", "Password:", TextAnchor.MiddleLeft, Color.white, true, 12);
		UIFactory.SetLayoutElement(label.gameObject, minWidth: 65, flexibleWidth: 0);

		var input = UIFactory.CreateInputField(row, "PasswordInput", placeholder);
		UIFactory.SetLayoutElement(input.Component.gameObject, minHeight: 28, flexibleWidth: 1);
		input.Component.contentType = InputField.ContentType.Password;
		input.OnValueChanged += val => onValueChanged(val ?? string.Empty);

		bool isVisible = false;
		var toggleBtn = UIFactory.CreateButton(row, "TogglePasswordBtn", "Show", UIHelpers.ButtonNormalColor);
		UIFactory.SetLayoutElement(toggleBtn.Component.gameObject, minWidth: 50, preferredWidth: 50, minHeight: 28, flexibleWidth: 0);
		toggleBtn.ButtonText.fontSize = 11;
		toggleBtn.OnClick += () =>
		{
			isVisible = !isVisible;
			input.Component.contentType = isVisible ? InputField.ContentType.Standard : InputField.ContentType.Password;
			input.Component.ForceLabelUpdate();
			toggleBtn.ButtonText.text = isVisible ? "Hide" : "Show";
		};

		return input;
	}

	private void ConstructConnectedView()
	{
		_connectedView = UIFactory.CreateVerticalGroup(Root, "ConnectedView", true, true, true, true, 8, new Vector4(0, 0, 0, 0), Color.clear);
		UIFactory.SetLayoutElement(_connectedView, flexibleWidth: 9999, flexibleHeight: 9999);

		var statusBox = UIFactory.CreateVerticalGroup(_connectedView, "StatusBox", true, true, true, true, 4, new Vector4(8, 6, 8, 6), UIHelpers.HeaderBgColor);
		UIFactory.SetLayoutElement(statusBox, minHeight: 80, flexibleWidth: 9999);

		_statusLabel = UIFactory.CreateLabel(statusBox, "StatusLabel", "<b>Status:</b> -", TextAnchor.MiddleLeft, Color.white, true, 13);
		UIFactory.SetLayoutElement(_statusLabel.gameObject, minHeight: 22, flexibleWidth: 9999);

		_peerIdLabel = UIFactory.CreateLabel(statusBox, "PeerIdLabel", "<b>My Peer ID:</b> -", TextAnchor.MiddleLeft, Color.white, true, 12);
		UIFactory.SetLayoutElement(_peerIdLabel.gameObject, minHeight: 20, flexibleWidth: 9999);

		_stageLabel = UIFactory.CreateLabel(statusBox, "StageLabel", "<b>My Current Stage:</b> -", TextAnchor.MiddleLeft, Color.white, true, 12);
		UIFactory.SetLayoutElement(_stageLabel.gameObject, minHeight: 20, flexibleWidth: 9999);

		_peersHeaderLabel = UIFactory.CreateLabel(_connectedView, "PeersHeader", "<b>Connected Players (0):</b>", TextAnchor.MiddleLeft, Color.white, true, 13);
		UIFactory.SetLayoutElement(_peersHeaderLabel.gameObject, minHeight: 22, flexibleWidth: 9999);

		var scrollObj = UIFactory.CreateScrollView(_connectedView, "PeersScrollView", out _peersListContent, out _, UIHelpers.ElementBgColor);
		UIFactory.SetLayoutElement(scrollObj, flexibleWidth: 9999, flexibleHeight: 9999);

		_disconnectBtn = UIFactory.CreateButton(_connectedView, "DisconnectBtn", "Disconnect", UIHelpers.DangerRed);
		UIFactory.SetLayoutElement(_disconnectBtn.Component.gameObject, minHeight: 32, flexibleWidth: 9999);
		_disconnectBtn.OnClick += OnDisconnectClicked;
	}

	private void SetTransportMode(bool useSteam)
	{
		_useSteam = useSteam;

		UIHelpers.SetButtonState(_steamModeBtn, _useSteam);
		UIHelpers.SetButtonState(_directIpModeBtn, !_useSteam);

		_steamHostRow.SetActive(_useSteam);
		_directIpHostContainer.SetActive(!_useSteam);

		_steamJoinInfoBox.SetActive(_useSteam);
		_directJoinContainer.SetActive(!_useSteam);
	}

	private void OpenFriendsView()
	{
		if (!SteamFriendsView.CanInvite())
			return;

		_isShowingFriends = true;
		_nameRow.SetActive(false);
		_inGameWarningBox.SetActive(false);
		_inviteWarningBox.SetActive(false);
		_disconnectedView.SetActive(false);
		_connectedView.SetActive(false);
		_inviteFriendBtn.Component.gameObject.SetActive(false);
		_steamFriendsView.Open();
	}

	private void CloseFriendsView()
	{
		_isShowingFriends = false;
		_steamFriendsView.Close();
		_nameRow.SetActive(true);
		_inviteFriendBtn.Component.gameObject.SetActive(true);
		Refresh();
	}

	private void OnHostSteamClicked()
	{
		if (!IsInGame)
		{
			Plugin.Log.LogWarning("[ConnectTab] Session setup unavailable outside of game.");
			return;
		}

		_pendingNetworkError = null;
		try
		{
			MainThreadDispatcher.EnqueueDelayed(() =>
			{
				NetworkManager.StartHost(new SteamworksTransport());
			}, 0.15f);
		}
		catch (Exception ex)
		{
			Plugin.Log.LogError($"[ConnectTab] Failed to host Steam session: {ex}");
		}
	}

	private void OnHostDirectClicked()
	{
		if (!IsInGame)
		{
			Plugin.Log.LogWarning("[ConnectTab] Session setup unavailable outside of game.");
			return;
		}

		int.TryParse(_portInput, out var port);
		if (port <= 0 || port > 0xffff)
			port = 7777;

		_pendingNetworkError = null;
		string hostPassword = _hostPasswordInput;
		try
		{
			MainThreadDispatcher.EnqueueDelayed(() =>
			{
				NetworkManager.StartHost(new LiteNetLibTransport(), port, hostPassword);
			}, 0.15f);
		}
		catch (Exception ex)
		{
			Plugin.Log.LogError($"[ConnectTab] Failed to host Direct IP session: {ex}");
		}
	}

	private void OnJoinClicked()
	{
		if (!IsInGame)
		{
			Plugin.Log.LogWarning("[ConnectTab] Cannot connect to host outside of game.");
			return;
		}

		var target = _targetInput?.Trim() ?? "";
		var isSteam = _useSteam;
		var joinPassword = _joinPasswordInput;
		_pendingNetworkError = null;

		try
		{
			MainThreadDispatcher.EnqueueDelayed(() =>
			{
				if (isSteam)
				{
					NetworkManager.Connect(new SteamworksTransport(), target);
				}
				else
				{
					var parts = target.Split(':');
					var ip = parts[0];
					var port = parts.Length > 1 && int.TryParse(parts[1], out var p) ? p : 7777;
					NetworkManager.Connect(new LiteNetLibTransport(), ip, port, joinPassword);
				}
			}, 0.15f);
		}
		catch (Exception ex)
		{
			Plugin.Log.LogError($"[ConnectTab] Failed to connect: {ex}");
		}
	}

	private void OnDisconnectClicked()
	{
		try
		{
			NetworkManager.Disconnect();
		}
		catch (Exception ex)
		{
			Plugin.Log.LogError($"[ConnectTab] Error disconnecting: {ex}");
		}
	}

	public void Update()
	{
		if (_isShowingFriends)
			_steamFriendsView.Update();

		_updateTimer += Time.unscaledDeltaTime;
		if (_updateTimer < 0.25f)
			return;
		_updateTimer = 0f;

		Refresh();
	}

	public void Refresh()
	{
		bool inGame = IsInGame;
		if (inGame)
			_pendingInviteWarning = null;

		if (_lastInGame != inGame)
		{
			_lastInGame = inGame;
			_hostSteamBtn.ButtonText.text = inGame ? "Host Steam Session (AppID 480)" : "[In Game Only] Host Steam Session";
			_hostDirectBtn.ButtonText.text = inGame ? "Host Direct IP" : "[In Game Only]";
			_joinBtn.ButtonText.text = inGame ? "Connect to Host" : "[In Game Only] Connect to Host";
			_hostSteamBtn.Component.interactable = inGame;
			_hostDirectBtn.Component.interactable = inGame;
			_joinBtn.Component.interactable = inGame;
		}

		if (_isShowingFriends)
			return;

		if (_inGameWarningBox.activeSelf == inGame)
			_inGameWarningBox.SetActive(!inGame);

		string? activeWarning = !string.IsNullOrEmpty(_pendingNetworkError)
			? _pendingNetworkError
			: _pendingInviteWarning;
		bool showInviteWarning = !string.IsNullOrEmpty(activeWarning);
		if (showInviteWarning)
			_inviteWarningLabel.text = activeWarning!;
		if (_inviteWarningBox.activeSelf != showInviteWarning)
			_inviteWarningBox.SetActive(showInviteWarning);

		if (_disconnectedView.activeSelf == NetworkManager.IsConnected)
			_disconnectedView.SetActive(!NetworkManager.IsConnected);
		if (_connectedView.activeSelf != NetworkManager.IsConnected)
			_connectedView.SetActive(NetworkManager.IsConnected);

		_inviteFriendBtn.Component.interactable = SteamFriendsView.CanInvite();

		if (NetworkManager.IsConnected)
			UpdateConnectedView();
	}

	private void UpdateConnectedView()
	{
		string statusText = NetworkManager.IsHost
			? "<color=#40DA73>Hosting</color>"
			: (NetworkManager.IsHandshakeComplete ? "<color=#40DADA>Connected as Client</color>" : "<color=#F3CC4D>Connecting...</color>");
		_statusLabel.text = $"<b>Status:</b> {statusText}";
		_peerIdLabel.text = $"<b>My Peer ID:</b> {(NetworkManager.IsHandshakeComplete ? NetworkManager.LocalPeerId.ToString() : "Pending...")}";
		_stageLabel.text = $"<b>My Current Stage:</b> {FormatCurrentStageText()}";

		_peersHeaderLabel.text = $"<b>Connected Players ({NetworkManager.Peers.Count}):</b>";

		string peersSummary = $"{NetworkManager.IsHost}:{NetworkManager.Peers.Count}:" + (NetworkManager.Peers != null
			? string.Join(";", NetworkManager.Peers.Select(p => $"{p.Key}_{p.Value.PlayerName}_{p.Value.CurrentStage}"))
			: "");

		if (peersSummary != _lastPeersSummary)
		{
			_lastPeersSummary = peersSummary;

			for (int i = _peersListContent.transform.childCount - 1; i >= 0; i--)
				UnityEngine.Object.Destroy(_peersListContent.transform.GetChild(i).gameObject);

			if (NetworkManager.Peers != null)
			{
				foreach (var (peerId, peer) in NetworkManager.Peers)
				{
					if (peer == null)
						continue;

					var isLocal = peer.IsLocal ? " <color=#64A6FA>(You)</color>" : "";
					var row = UIFactory.CreateHorizontalGroup(_peersListContent, $"Peer_{peerId}", false, false, true, true, 4, new Vector4(6, 4, 6, 4), UIHelpers.HeaderBgColor);
					UIFactory.SetLayoutElement(row, minHeight: 26, flexibleWidth: 9999);

					var peerLabel = UIFactory.CreateLabel(row, "PeerInfo", $"• <b>{peer.PlayerName}</b>{isLocal} [{peer.CurrentStage}] (ID: {peerId})", TextAnchor.MiddleLeft, Color.white, true, 12);
					UIFactory.SetLayoutElement(peerLabel.gameObject, flexibleWidth: 9999);

					if (NetworkManager.IsHost && !peer.IsLocal)
					{
						var banBtn = UIFactory.CreateButton(row, $"BanBtn_{peerId}", "Ban", UIHelpers.DangerRed);
						UIFactory.SetLayoutElement(banBtn.Component.gameObject, minWidth: 52, preferredWidth: 52, minHeight: 22, flexibleWidth: 0);
						banBtn.ButtonText.fontSize = 11;
						ulong targetPeerId = peerId;
						banBtn.OnClick += () => NetworkManager.BanPeer(targetPeerId);
					}
				}
			}
		}
	}

	private static string FormatCurrentStageText()
	{
		var localStage = NetworkManager.LocalStage;
		if (localStage == StageType.None)
			return "None";

		if (!NetworkManager.IsHandshakeComplete
			|| !StageOwnershipManager.HasResolvedOwnership
			|| StageOwnershipManager.CurrentStage != localStage
			|| StageOwnershipManager.CurrentOwnerPeerId == 0)
		{
			return $"{localStage} <color=#F3CC4D>(Resolving...)</color>";
		}

		if (StageOwnershipManager.IsLocalStageOwner)
			return $"{localStage} <color=#40DA73>(Hosting Stage)</color>";

		string ownerDisplay = NetworkManager.Peers.TryGetValue(StageOwnershipManager.CurrentOwnerPeerId, out var ownerPeer)
			&& !string.IsNullOrWhiteSpace(ownerPeer.PlayerName)
			? ownerPeer.PlayerName
			: $"Peer {StageOwnershipManager.CurrentOwnerPeerId}";

		return $"{localStage} <color=#40DADA>(Client - {ownerDisplay} controls Stage)</color>";
	}
}
