using System.Diagnostics;

namespace PawnGroupArrivalOptimizer;

internal static class PgaoGroupTiming
{
	private static long activeStartTimestamp;

	private static int activeDepth;

	private static string activeKind;

	private static long lastStartTimestamp;

	private static long lastEndTimestamp;

	private static string lastKind;

	private static double lastDurationMs;

	public static void Begin(string kind)
	{
		PGAOSettings settings = PGAOMod.Settings;
		if (settings != null && settings.logging && settings.logPausedFrameHitches)
		{
			if (activeDepth == 0)
			{
				activeStartTimestamp = Stopwatch.GetTimestamp();
				activeKind = kind;
			}
			activeDepth++;
		}
	}

	public static void End()
	{
		if (activeDepth > 0)
		{
			activeDepth--;
			if (activeDepth == 0)
			{
				long timestamp = Stopwatch.GetTimestamp();
				lastStartTimestamp = activeStartTimestamp;
				lastEndTimestamp = timestamp;
				lastKind = activeKind;
				lastDurationMs = (double)(timestamp - activeStartTimestamp) * 1000.0 / (double)Stopwatch.Frequency;
				activeStartTimestamp = 0L;
				activeKind = null;
			}
		}
	}

	public static bool TryGetCompleted(long intervalStart, long intervalEnd, out string kind, out double durationMs)
	{
		kind = null;
		durationMs = 0.0;
		if (lastStartTimestamp < intervalStart || lastEndTimestamp > intervalEnd || lastEndTimestamp <= intervalStart)
		{
			return false;
		}
		kind = lastKind;
		durationMs = lastDurationMs;
		return true;
	}
}
