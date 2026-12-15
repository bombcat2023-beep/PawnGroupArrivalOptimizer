using UnityEngine;
using Verse;

namespace PawnGroupArrivalOptimizer;

public class PGAOMod : Mod
{
	public const string ModVersion = "0.9.3-beta";

	public static PGAOSettings Settings;

	private static PGAOMod instance;

	private static bool slowKindProfilesDirty;

	private static float nextSlowKindProfileWriteRealtime;

	public PGAOMod(ModContentPack content)
		: base(content)
	{
		instance = this;
		Settings = GetSettings<PGAOSettings>();
		PgaoLog.Init();
		PgaoSlowLog.Init();
		nextSlowKindProfileWriteRealtime = Time.realtimeSinceStartup + 30f;
	}

	public static void MarkSlowKindProfilesDirty()
	{
		slowKindProfilesDirty = true;
	}

	public static void FlushSlowKindProfilesIfDue(bool paused)
	{
		if (!(!slowKindProfilesDirty || paused) && instance != null && !(Time.realtimeSinceStartup < nextSlowKindProfileWriteRealtime))
		{
			instance.WriteSettings();
			slowKindProfilesDirty = false;
			nextSlowKindProfileWriteRealtime = Time.realtimeSinceStartup + 30f;
		}
	}

	public override void DoSettingsWindowContents(Rect inRect)
	{
		Settings.DoWindowContents(inRect);
	}

	public override string SettingsCategory()
	{
		return "Pawn Group Arrival Optimizer Beta 0.9.3";
	}
}
