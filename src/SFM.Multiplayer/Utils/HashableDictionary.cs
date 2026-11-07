using System;
using System.Collections;
using System.Collections.Generic;

public readonly struct HashableDictionary<TKey, TValue> : IReadOnlyDictionary<TKey, TValue>, IEquatable<HashableDictionary<TKey, TValue>>
	where TKey : notnull
{
	private static readonly IReadOnlyDictionary<TKey, TValue> Empty = new Dictionary<TKey, TValue>();
	private readonly IReadOnlyDictionary<TKey, TValue> _dict;

	public HashableDictionary(IDictionary<TKey, TValue> dict) => _dict = dict is not null ? new Dictionary<TKey, TValue>(dict) : Empty;
	public HashableDictionary(IEnumerable<KeyValuePair<TKey, TValue>> pairs) => _dict = pairs is not null ? new Dictionary<TKey, TValue>(pairs) : Empty;

	public int Count => _dict?.Count ?? 0;
	public TValue this[TKey key] => (_dict ?? Empty)[key];
	public IEnumerable<TKey> Keys => (_dict ?? Empty).Keys;
	public IEnumerable<TValue> Values => (_dict ?? Empty).Values;

	public bool ContainsKey(TKey key) => _dict?.ContainsKey(key) ?? false;

	public bool TryGetValue(TKey key, out TValue value)
	{
		if (_dict is not null)
			return _dict.TryGetValue(key, out value!);

		value = default!;
		return false;
	}

	public bool Equals(HashableDictionary<TKey, TValue> other)
	{
		if (ReferenceEquals(_dict, other._dict))
			return true;

		var dictA = _dict ?? Empty;
		var dictB = other._dict ?? Empty;

		if (dictA.Count != dictB.Count)
			return false;

		var valueComparer = EqualityComparer<TValue>.Default;
		foreach (var (key, valA) in dictA)
		{
			if (!dictB.TryGetValue(key, out var valB) || !valueComparer.Equals(valA, valB))
				return false;
		}

		return true;
	}

	public override bool Equals(object? obj) => obj is HashableDictionary<TKey, TValue> other && Equals(other);

	public override int GetHashCode()
	{
		if (_dict is null)
			return 0;

		int entriesHash = 0;
		foreach (var (key, value) in _dict)
			entriesHash += HashCode.Combine(key, value);

		return HashCode.Combine(_dict.Count, entriesHash);
	}

	public static bool operator ==(HashableDictionary<TKey, TValue> left, HashableDictionary<TKey, TValue> right) => left.Equals(right);
	public static bool operator !=(HashableDictionary<TKey, TValue> left, HashableDictionary<TKey, TValue> right) => !left.Equals(right);

	public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() => (_dict ?? Empty).GetEnumerator();
	IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

	public static implicit operator HashableDictionary<TKey, TValue>(Dictionary<TKey, TValue> dict) => new(dict);
}
