using System;

namespace PawnGroupArrivalOptimizer;

internal sealed class PoolKey : IEquatable<PoolKey>
{
	private readonly object[] vals;

	private readonly int ignoredIndex;

	private readonly int hash;

	public object[] Vals => vals;

	public PoolKey(object[] values)
		: this(values, -1)
	{
	}

	private PoolKey(object[] values, int ignoredValueIndex)
	{
		vals = values;
		ignoredIndex = ignoredValueIndex;
		int num = 17;
		for (int i = 0; i < values.Length; i++)
		{
			num = num * 31 + (((i == ignoredIndex) ? null : values[i])?.GetHashCode() ?? 0);
		}
		hash = num;
	}

	public PoolKey WithoutValueAt(int index)
	{
		return new PoolKey(vals, index);
	}

	public bool Equals(PoolKey other)
	{
		if (other == null || other.hash != hash || other.vals.Length != vals.Length)
		{
			return false;
		}
		for (int i = 0; i < vals.Length; i++)
		{
			object objA = ((i == ignoredIndex) ? null : vals[i]);
			object objB = ((i == other.ignoredIndex) ? null : other.vals[i]);
			if (!object.Equals(objA, objB))
			{
				return false;
			}
		}
		return true;
	}

	public override bool Equals(object obj)
	{
		return Equals(obj as PoolKey);
	}

	public override int GetHashCode()
	{
		return hash;
	}
}
