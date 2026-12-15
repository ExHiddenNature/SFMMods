using System;
using UnityEngine;

namespace SFM.Multiplayer.Api;

/// <summary>
/// Registration descriptor for a sister-mod UI sub-tab hosted inside
/// <c>SFM.Multiplayer</c>'s <c>Plugins</c> tab.
/// </summary>
public sealed class PluginTabRegistration
{
    public string Id { get; }
    public string Title { get; }
    public Action<GameObject> OnBuildUi { get; }
    public Action? OnRefresh { get; set; }
    public Action? OnUpdate { get; set; }
    public int Order { get; set; }

    public PluginTabRegistration(string id, string title, Action<GameObject> onBuildUi)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Title = title ?? throw new ArgumentNullException(nameof(title));
        OnBuildUi = onBuildUi ?? throw new ArgumentNullException(nameof(onBuildUi));
    }
}
