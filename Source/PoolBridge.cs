using System;
using System.Collections.Generic;
using System.Diagnostics;
using RimWorld;
using Verse;

namespace PawnGroupArrivalOptimizer;

public static class PoolBridge
{
	public static Pawn GeneratePawn(PawnGenerationRequest request)
	{
		PGAOSettings settings = PGAOMod.Settings;
		PawnPoolComponent instance = PawnPoolComponent.Instance;
		if (settings == null || !settings.enablePool || instance == null || Current.ProgramState != ProgramState.Playing)
		{
			return PawnGenerator.GeneratePawn(request);
		}
		try
		{
			if (instance.TryServe(request, out var pawn))
			{
				return pawn;
			}
		}
		catch (Exception ex)
		{
			Log.ErrorOnce("[PGAO] Pool lookup failed, using vanilla generation: " + ex, 7731204);
		}
		return instance.GenerateVanilla(request);
	}

	public static List<Thing> TimedStock(ThingSetMaker maker, ThingSetMakerParams parms)
	{
		long timestamp = Stopwatch.GetTimestamp();
		List<Thing> list = maker.Generate(parms);
		double ms = (double)(Stopwatch.GetTimestamp() - timestamp) * 1000.0 / (double)Stopwatch.Frequency;
		PgaoProfiler.Add("TraderStock.Generate", ms, -1L);
		PgaoLog.Debug("TRADER-STOCK generated " + (list?.Count ?? 0) + " thing(s) in " + ms.ToString("F0") + "ms");
		return list;
	}
}
