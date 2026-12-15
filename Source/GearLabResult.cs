using System.Collections.Generic;
using Verse;

namespace PawnGroupArrivalOptimizer;

public sealed class GearLabResult : IExposable
{
	public string label;

	public string kindDefName;

	public float deltaMs;

	public float baselineMs;

	public bool leaf;

	public bool materials;

	public bool manual;

	public bool suppress;

	public List<string> defNames = new List<string>();

	public void ExposeData()
	{
		Scribe_Values.Look(ref label, "label");
		Scribe_Values.Look(ref kindDefName, "kindDefName");
		Scribe_Values.Look(ref deltaMs, "deltaMs", 0f);
		Scribe_Values.Look(ref baselineMs, "baselineMs", 0f);
		Scribe_Values.Look(ref leaf, "leaf", defaultValue: false);
		Scribe_Values.Look(ref materials, "materials", defaultValue: false);
		Scribe_Values.Look(ref manual, "manual", defaultValue: false);
		Scribe_Values.Look(ref suppress, "suppress", defaultValue: false);
		Scribe_Collections.Look(ref defNames, "defNames", LookMode.Value);
		if (defNames == null)
		{
			defNames = new List<string>();
		}
	}
}
