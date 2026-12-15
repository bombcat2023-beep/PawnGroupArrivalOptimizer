using Verse;

namespace PawnGroupArrivalOptimizer;

public sealed class GearItemStat : IExposable
{
	public string defName;

	public string label;

	public string modName;

	public bool official;

	public string kindDefName;

	public float evalMs;

	public float makeMs;

	public float wearMs;

	public int evalCalls;

	public float TotalMs => evalMs + makeMs + wearMs;

	public void ExposeData()
	{
		Scribe_Values.Look(ref defName, "defName");
		Scribe_Values.Look(ref label, "label");
		Scribe_Values.Look(ref modName, "modName");
		Scribe_Values.Look(ref official, "official", defaultValue: false);
		Scribe_Values.Look(ref kindDefName, "kindDefName");
		Scribe_Values.Look(ref evalMs, "evalMs", 0f);
		Scribe_Values.Look(ref makeMs, "makeMs", 0f);
		Scribe_Values.Look(ref wearMs, "wearMs", 0f);
		Scribe_Values.Look(ref evalCalls, "evalCalls", 0);
	}
}
