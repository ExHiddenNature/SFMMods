using System;

namespace SFM.Multiplayer.Utils;

public class Color : IEquatable<Color>
{
	public byte R { get; }
	public byte G { get; }
	public byte B { get; }
	public byte A { get; }

	public float Rf => R / 255f;
	public float Gf => G / 255f;
	public float Bf => B / 255f;
	public float Af => A / 255f;

	public uint PackedRgba => ((uint)R << 24) | ((uint)G << 16) | ((uint)B << 8) | A;
	public int ToInt() => unchecked((int)PackedRgba);

	public Color()
	{
		R = 0;
		G = 0;
		B = 0;
		A = 0;
	}

	public Color(byte r, byte g, byte b, byte a = 255)
	{
		R = r;
		G = g;
		B = b;
		A = a;
	}

	public Color(int r, int g, int b, int a = 255)
	{
		R = (byte)Math.Clamp(r, 0, 255);
		G = (byte)Math.Clamp(g, 0, 255);
		B = (byte)Math.Clamp(b, 0, 255);
		A = (byte)Math.Clamp(a, 0, 255);
	}

	public Color(uint packedValue)
	{
		R = (byte)((packedValue >> 24) & 0xFF);
		G = (byte)((packedValue >> 16) & 0xFF);
		B = (byte)((packedValue >> 8) & 0xFF);
		A = (byte)(packedValue & 0xFF);
	}

	public Color(int packedValue) : this(unchecked((uint)packedValue))
	{
	}

	public override string ToString() => $"#{A:X2}{R:X2}{G:X2}{B:X2}";
	public bool Equals(Color? other) => other is not null && PackedRgba == other.PackedRgba;
	public override bool Equals(object? obj) => obj is Color other && Equals(other);
	public override int GetHashCode() => PackedRgba.GetHashCode();
	public static bool operator ==(Color? left, Color? right) => left?.Equals(right) ?? right is null;
	public static bool operator !=(Color? left, Color? right) => !(left == right);

	public UnityEngine.Color ToUnityColor() => new UnityEngine.Color(Rf, Gf, Bf, Af);
	public static implicit operator UnityEngine.Color(Color? c) => c == null ? UnityEngine.Color.clear : c.ToUnityColor();
}
