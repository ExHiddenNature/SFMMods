using System;

namespace SFM.Multiplayer.Core;

public static class SemVerPacker
{
    private const uint MajorMask = 0xFF;
    private const uint MinorMask = 0xFF;
    private const uint PatchMask = 0xFFFF;

    public static uint ToUInt32(string version)
    {
        if (string.IsNullOrWhiteSpace(version))
            throw new ArgumentException("Version string cannot be null or empty.", nameof(version));

        string[] parts = version.Split('.');
        if (parts.Length != 3)
            throw new FormatException("Version string must follow 'Major.Minor.Patch' format.");

        if (!uint.TryParse(parts[0], out uint major) || major > MajorMask)
            throw new ArgumentOutOfRangeException(nameof(version), $"Major version must be between 0 and {MajorMask}.");

        if (!uint.TryParse(parts[1], out uint minor) || minor > MinorMask)
            throw new ArgumentOutOfRangeException(nameof(version), $"Minor version must be between 0 and {MinorMask}.");

        if (!uint.TryParse(parts[2], out uint patch) || patch > PatchMask)
            throw new ArgumentOutOfRangeException(nameof(version), $"Patch version must be between 0 and {PatchMask}.");

        return (major << 24) | (minor << 16) | patch;
    }

    public static string ToSemVer(uint packedVersion)
    {
        uint major = (packedVersion >> 24) & MajorMask;
        uint minor = (packedVersion >> 16) & MinorMask;
        uint patch = packedVersion & PatchMask;

        return $"{major}.{minor}.{patch}";
    }
}
