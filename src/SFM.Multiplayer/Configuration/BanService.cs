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
		SaveBans();
		OnBansChanged?.Invoke();
		return true;
	}

	public bool Unban(string? identifier)
	{
		if (string.IsNullOrWhiteSpace(identifier))
			return false;

		string normalized = identifier.Trim();
		for (int i = 0; i < _bannedPlayers.Count; i++)
		{
			if (string.Equals(_bannedPlayers[i].Identifier, normalized, StringComparison.OrdinalIgnoreCase))
			{
				_bannedPlayers.RemoveAt(i);
				SaveBans();
				OnBansChanged?.Invoke();
				return true;
			}
		}

		return false;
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
		}
		catch (Exception ex)
		{
			Plugin.Log.LogError($"[BanService] Error saving bans to {BansFilePath}: {ex.Message}");
		}
	}
}
