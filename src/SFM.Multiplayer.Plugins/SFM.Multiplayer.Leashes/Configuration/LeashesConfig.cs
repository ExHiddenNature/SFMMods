namespace SFM.Multiplayer.Leashes.Configuration;

public class LeashesConfig
{
    public string ToggleHotkey { get; set; } = "F9";
    public float DefaultLeashRadius { get; set; } = 2.0f;
    public float RopeThickness { get; set; } = 0.018f;
    public float RopeSagAmount { get; set; } = 0.15f;
    public string RopeColorHex { get; set; } = "#A8202A";
}
