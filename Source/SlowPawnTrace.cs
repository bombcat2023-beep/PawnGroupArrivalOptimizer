using System.Collections.Generic;
using Verse;

namespace PawnGroupArrivalOptimizer;

internal sealed class SlowPawnTrace
{
	public SlowPawnTrace previous;

	public string requestedKind;

	public string faction;

	public string source;

	public bool trackThingMakeCosts;

	public Dictionary<ThingDef, ThingMakeCost> thingMakeCosts;

	public double gearMs;

	public double apparelMs;

	public double weaponMs;

	public double inventoryMs;
}
