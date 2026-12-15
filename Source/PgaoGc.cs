using System;
using UnityEngine;
using UnityEngine.Scripting;
using Verse;

namespace PawnGroupArrivalOptimizer;

internal static class PgaoGc
{
	private static bool holding;

	private static long baseline;

	private static int forced;

	private static int pawnsDuring;

	private static float startReal;

	public static void Hold()
	{
		PGAOSettings settings = PGAOMod.Settings;
		if (settings == null || !settings.enablePool || !settings.holdGcDuringGroups || holding)
		{
			return;
		}
		try
		{
			if (Current.ProgramState == ProgramState.Playing && SystemInfo.systemMemorySize >= 12000 && GarbageCollector.GCMode == GarbageCollector.Mode.Enabled)
			{
				baseline = GC.GetTotalMemory(forceFullCollection: false);
				forced = 0;
				pawnsDuring = 0;
				startReal = Time.realtimeSinceStartup;
				GarbageCollector.GCMode = GarbageCollector.Mode.Manual;
				holding = true;
			}
		}
		catch (Exception)
		{
			holding = false;
		}
	}

	public static void AfterPawn()
	{
		if (!holding)
		{
			return;
		}
		pawnsDuring++;
		try
		{
			long num = (long)PGAOMod.Settings.gcHoldCapMB * 1024L * 1024;
			if (GC.GetTotalMemory(forceFullCollection: false) - baseline > num)
			{
				GC.Collect();
				forced++;
				baseline = GC.GetTotalMemory(forceFullCollection: false);
			}
		}
		catch (Exception)
		{
			Release();
		}
	}

	public static void Release()
	{
		if (holding)
		{
			holding = false;
			try
			{
				GarbageCollector.GCMode = GarbageCollector.Mode.Enabled;
			}
			catch (Exception)
			{
			}
			if (pawnsDuring > 0)
			{
				long num = (GC.GetTotalMemory(forceFullCollection: false) - baseline) / 1048576;
				PgaoLog.Debug("GC-HOLD group of " + pawnsDuring + " generated pawn(s) in " + (Time.realtimeSinceStartup - startReal).ToString("F1") + "s; heap " + ((num >= 0) ? "+" : "") + num + "MB while held; forced collections: " + forced);
			}
		}
	}
}
