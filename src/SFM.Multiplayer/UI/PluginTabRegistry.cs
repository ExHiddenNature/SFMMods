using System;
using System.Collections.Generic;
using SFM.Multiplayer.Api;

namespace SFM.Multiplayer.UI;

internal static class PluginTabRegistry
{
    internal sealed class Entry
    {
        public readonly PluginTabRegistration Registration;
        public readonly int Sequence;

        public Entry(PluginTabRegistration registration, int sequence)
        {
            Registration = registration;
            Sequence = sequence;
        }
    }

    private sealed class RegistrationHandle : IDisposable
    {
        private readonly Entry _entry;
        private bool _disposed;

        public RegistrationHandle(Entry entry)
        {
            _entry = entry;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            Unregister(_entry);
        }
    }

    private static readonly List<Entry> _entries = new();
    private static int _nextSequence;

    public static event Action? TabsChanged;

    public static IReadOnlyList<Entry> GetSnapshot() => _entries.ToArray();

    public static IDisposable Register(PluginTabRegistration registration)
    {
        if (registration == null)
            throw new ArgumentNullException(nameof(registration));
        if (string.IsNullOrWhiteSpace(registration.Id))
            throw new ArgumentException("Plugin tab ID cannot be null or empty.", nameof(registration));
        if (string.IsNullOrWhiteSpace(registration.Title))
            throw new ArgumentException("Plugin tab title cannot be null or empty.", nameof(registration));
        if (registration.OnBuildUi == null)
            throw new ArgumentNullException(nameof(registration.OnBuildUi));

        for (int i = 0; i < _entries.Count; i++)
        {
            if (string.Equals(_entries[i].Registration.Id, registration.Id, StringComparison.Ordinal))
                throw new InvalidOperationException($"Plugin tab '{registration.Id}' is already registered.");
        }

        var entry = new Entry(registration, _nextSequence++);
        _entries.Add(entry);
        _entries.Sort(static (a, b) =>
        {
            int orderCmp = a.Registration.Order.CompareTo(b.Registration.Order);
            return orderCmp != 0 ? orderCmp : a.Sequence.CompareTo(b.Sequence);
        });

        Plugin.Log.LogInfo($"[PluginTabs] Registered tab '{registration.Title}' ({registration.Id})");
        TabsChanged?.Invoke();
        return new RegistrationHandle(entry);
    }

    private static void Unregister(Entry entry)
    {
        if (_entries.Remove(entry))
        {
            Plugin.Log.LogInfo($"[PluginTabs] Unregistered tab '{entry.Registration.Title}' ({entry.Registration.Id})");
            TabsChanged?.Invoke();
        }
    }
}
