using Verse;

namespace PawnGroupArrivalOptimizer;

[StaticConstructorOnStartup]
internal static class PgaoStartup
{
	static PgaoStartup()
	{
		PgaoPatcher.Apply();
		PgaoGearLab.Initialize();
		PgaoKindTuner.Apply();
	}
}
