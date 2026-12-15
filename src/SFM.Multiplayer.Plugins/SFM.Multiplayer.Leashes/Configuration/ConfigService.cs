using System;
using System.IO;
using System.Text.Json;
using BepInEx;
using UnityEngine;

namespace SFM.Multiplayer.Leashes.Configuration;

public class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    public string ConfigFilePath { get; }
    public LeashesConfig Config { get; private set; }
    public bool IsFirstRun { get; private set; }

    public ConfigService()
    {
        ConfigFilePath = Path.Combine(Paths.ConfigPath, "SFM.Multiplayer.Leashes.json");
        IsFirstRun = !File.Exists(ConfigFilePath);
        Config = LoadConfig();
        ClampValues();
    }

    private LeashesConfig LoadConfig()
    {
        try
        {
            if (File.Exists(ConfigFilePath))
            {
                var json = File.ReadAllText(ConfigFilePath);
                var config = JsonSerializer.Deserialize<LeashesConfig>(json, JsonOptions);
                if (config != null)
                    return config;
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[ConfigService] Error loading config from {ConfigFilePath}: {ex.Message}");
        }

        return new LeashesConfig();
    }

    public void ClampValues()
    {
        Config.DefaultLeashRadius = Mathf.Clamp(Config.DefaultLeashRadius, 1.0f, 10.0f);
        Config.RopeThickness = Mathf.Clamp(Config.RopeThickness, 0.005f, 0.08f);
        Config.RopeSagAmount = Mathf.Clamp(Config.RopeSagAmount, 0.0f, 2.0f);
    }

    public void SaveConfig()
    {
        try
        {
            ClampValues();
            var dir = Path.GetDirectoryName(ConfigFilePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            var json = JsonSerializer.Serialize(Config, JsonOptions);
            File.WriteAllText(ConfigFilePath, json);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[ConfigService] Error saving config to {ConfigFilePath}: {ex.Message}");
        }
    }
}
