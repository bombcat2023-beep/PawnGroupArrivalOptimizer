using Verse;

namespace PawnGroupArrivalOptimizer;

public sealed class SlowPawnKindRecord : IExposable
{
	public string defName;

	public int samples;

	public int gcSamples;

	public float averageMs;

	public float maxMs;

	public bool suppress = true;

	public void ExposeData()
	{
		Scribe_Values.Look(ref defName, "defName");
		Scribe_Values.Look(ref samples, "samples", 0);
		Scribe_Values.Look(ref gcSamples, "gcSamples", 0);
		Scribe_Values.Look(ref averageMs, "averageMs", 0f);
		Scribe_Values.Look(ref maxMs, "maxMs", 0f);
		Scribe_Values.Look(ref suppress, "suppress", defaultValue: true);
	}
}
