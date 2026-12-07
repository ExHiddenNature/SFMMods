using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using BepInEx;

namespace SFM.Multiplayer.Configuration;

public class BannedPlayerEntry
{
	public string Identifier { get; set; } = string.Empty;
	public string PlayerName { get; set; } = string.Empty;
}

public class BanService
{
	private static readonly JsonSerializerOptions JsonOptions = new()
	{
		WriteIndented = true,
		AllowTrailingCommas = true,
		ReadCommentHandling = JsonCommentHandling.Skip
	};

	private readonly List<BannedPlayerEntry> _bannedPlayers = new();

	public string BansFilePath { get; }
	public IReadOnlyList<BannedPlayerEntry> BannedPlayers => _bannedPlayers;

	public event Action? OnBansChanged;

	public BanService()
	{
		BansFilePath = Path.Combine(Paths.ConfigPath, "SFM.Multiplayer.bans.json");
		LoadBans();
	}

	public bool IsBanned(string? identifier)
	{
		if (string.IsNullOrWhiteSpace(identifier))
			return false;

		string normalized = identifier.Trim();
		for (int i = 0; i < _bannedPlayers.Count; i++)
		{
			if (string.Equals(_bannedPlayers[i].Identifier, normalized, StringComparison.OrdinalIgnoreCase))
				return true;
		}

		return false;
	}

	public bool Ban(string? identifier, string? playerName)
	{
		if (string.IsNullOrWhiteSpace(identifier))
			return false;

		string normalized = identifier.Trim();
		string resolvedName = string.IsNullOrWhiteSpace(playerName) ? "Unknown" : playerName.Trim();

		for (int i = 0; i < _bannedPlayers.Count; i++)
		{
			if (string.Equals(_bannedPlayers[i].Identifier, normalized, StringComparison.OrdinalIgnoreCase))
			{
				if (_bannedPlayers[i].PlayerName != resolvedName)
				{
					_bannedPlayers[i].PlayerName = resolvedName;
					SaveBans();
					OnBansChanged?.Invoke();
				}
				return false;
			}
		}

		_bannedPlayers.Add(new BannedPlayerEntry
		{
			Identifier = normalized,
			PlayerName = resolvedName
		});
		Plugin.Log.LogInfo($"[BanService] Banned '{resolvedName}' ({normalized}). Total banned: {_bannedPlayers.Count}");
		SaveBans();
		OnBansChanged?.Invoke();
		return true;
	}

	public bool Unban(string? identifier)
	{
		if (string.IsNullOrWhiteSpace(identifier))
		{
			Plugin.Log.LogWarning("[BanService] Unban ignored: empty identifier.");
			return false;
		}

		string normalized = identifier.Trim();
		for (int i = 0; i < _bannedPlayers.Count; i++)
		{
			if (string.Equals(_bannedPlayers[i].Identifier, normalized, StringComparison.OrdinalIgnoreCase))
			{
				var removed = _bannedPlayers[i];
				_bannedPlayers.RemoveAt(i);
				Plugin.Log.LogInfo($"[BanService] Unbanned '{removed.PlayerName}' ({removed.Identifier}). Remaining banned: {_bannedPlayers.Count}");
				SaveBans();
				OnBansChanged?.Invoke();
				return true;
			}
		}

		Plugin.Log.LogWarning($"[BanService] Unban could not find '{normalized}' among {_bannedPlayers.Count} banned entry(s).");
		return false;
	}

	public void Reload()
	{
		LoadBans();
		OnBansChanged?.Invoke();
	}

	private void LoadBans()
	{
		_bannedPlayers.Clear();
		try
		{
			if (!File.Exists(BansFilePath))
				return;

			var json = File.ReadAllText(BansFilePath);
			var entries = JsonSerializer.Deserialize<List<BannedPlayerEntry>>(json, JsonOptions);
			if (entries == null)
				return;

			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var entry in entries)
			{
				if (entry == null || string.IsNullOrWhiteSpace(entry.Identifier))
					continue;

				string normalized = entry.Identifier.Trim();
				if (!seen.Add(normalized))
					continue;

				_bannedPlayers.Add(new BannedPlayerEntry
				{
					Identifier = normalized,
					PlayerName = string.IsNullOrWhiteSpace(entry.PlayerName) ? "Unknown" : entry.PlayerName.Trim()
				});
			}

			Plugin.Log.LogInfo($"[BanService] Loaded {_bannedPlayers.Count} ban(s) from {BansFilePath}");
		}
		catch (Exception ex)
		{
			Plugin.Log.LogError($"[BanService] Error loading bans from {BansFilePath}: {ex.Message}");
		}
	}

	private void SaveBans()
	{
		try
		{
			var dir = Path.GetDirectoryName(BansFilePath);
			if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
				Directory.CreateDirectory(dir);

			var json = JsonSerializer.Serialize(_bannedPlayers, JsonOptions);
			File.WriteAllText(BansFilePath, json);
			Plugin.Log.LogInfo($"[BanService] Saved {_bannedPlayers.Count} ban(s) to {BansFilePath}");
		}
		catch (Exception ex)
		{
			Plugin.Log.LogError($"[BanService] Error saving bans to {BansFilePath}: {ex.Message}");
		}
	}
}
