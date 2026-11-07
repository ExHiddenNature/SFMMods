using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

public readonly struct HashableList<T> : IReadOnlyList<T>, IEquatable<HashableList<T>>
{
	private readonly IReadOnlyList<T> _items;

	public HashableList(IEnumerable<T> items) => _items = items?.ToArray() ?? [];
	public HashableList(params T[] items) => _items = items ?? [];

	public int Count => _items?.Count ?? 0;
	public T this[int index] => (_items ?? [])[index];

	public bool Equals(HashableList<T> other)
	{
		if (ReferenceEquals(_items, other._items))
			return true;

		var listA = _items ?? [];
		var listB = other._items ?? [];
		if (listA.Count != listB.Count)
			return false;

		return listA.SequenceEqual(listB);
	}

	public override bool Equals(object? obj) => obj is HashableList<T> other && Equals(other);

	public override int GetHashCode()
	{
		if (_items is null)
			return 0;

		var hash = new HashCode();
		hash.Add(_items.Count);
		foreach (var item in _items)
			hash.Add(item);
		return hash.ToHashCode();
	}

	public static bool operator ==(HashableList<T> left, HashableList<T> right) => left.Equals(right);
	public static bool operator !=(HashableList<T> left, HashableList<T> right) => !left.Equals(right);

	public IEnumerator<T> GetEnumerator() => (_items ?? []).GetEnumerator();
	IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

	public static implicit operator HashableList<T>(T[] items) => new(items);
	public static implicit operator HashableList<T>(List<T> items) => new(items);
}
