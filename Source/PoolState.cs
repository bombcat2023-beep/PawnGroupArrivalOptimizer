using System.Collections.Generic;
using RimWorld;
using Verse;

namespace PawnGroupArrivalOptimizer;

internal sealed class PoolState
{
	public PawnGenerationRequest template;

	public Faction faction;

	public readonly Queue<PoolEntry> entries = new Queue<PoolEntry>();

	public int burst;

	public int bursts;

	public int burstStartTick = -999999;

	public int lastDemandTick;

	public float target = 1f;

	public int retryTick;

	public int failures;

	public float avgFillMs;

	public int fillCount;

	public bool cheap;
}
