using System;
using System.Diagnostics;
using System.Threading;

namespace PawnGroupArrivalOptimizer;

internal static class PgaoWatchdog
{
	private static long startTs;

	private static long lastEndTs;

	private static long burstStartTs;

	private static int burstPawns;

	private static int burstReports;

	private static string kind = "";

	private static bool started;

	private static readonly object gate = new object();

	public static void Begin(string k)
	{
		PGAOSettings settings = PGAOMod.Settings;
		if (settings == null || !settings.logging)
		{
			return;
		}
		long timestamp = Stopwatch.GetTimestamp();
		if (lastEndTs == 0L || (double)(timestamp - lastEndTs) / (double)Stopwatch.Frequency > 2.0)
		{
			burstStartTs = timestamp;
			burstPawns = 0;
			burstReports = 0;
		}
		kind = k;
		startTs = timestamp;
		if (started)
		{
			return;
		}
		lock (gate)
		{
			if (!started)
			{
				started = true;
				Thread thread = new Thread(Loop);
				thread.IsBackground = true;
				thread.Name = "PGAO watchdog";
				thread.Start();
			}
		}
	}

	public static void End()
	{
		if (startTs != 0)
		{
			startTs = 0L;
			lastEndTs = Stopwatch.GetTimestamp();
			burstPawns++;
		}
	}

	private static void Loop()
	{
		long num = 0L;
		int num2 = 0;
		while (true)
		{
			Thread.Sleep(1500);
			try
			{
				long timestamp = Stopwatch.GetTimestamp();
				double num3 = Stopwatch.Frequency;
				long num4 = startTs;
				if (num4 != 0)
				{
					if (num4 != num)
					{
						num = num4;
						num2 = 0;
					}
					double num5 = (double)(timestamp - num4) / num3;
					if (num5 >= 4.0 * (double)(num2 + 1))
					{
						num2++;
						PgaoLog.Write("WATCHDOG: ONE GeneratePawn(" + kind + ") has been running for " + num5.ToString("F1") + "s | gcCount=" + GC.CollectionCount(0) + " | " + PgaoLog.Mem());
					}
				}
				long num6 = burstStartTs;
				if (num6 != 0L && (num4 != 0L || (double)(timestamp - lastEndTs) / num3 < 2.0))
				{
					double num7 = (double)(timestamp - num6) / num3;
					if (num7 >= 10.0 * (double)(burstReports + 1))
					{
						burstReports++;
						string text = (kind.StartsWith("pool-fill") ? "pool pre-generation (paused) still running - " : "group still generating - ");
						PgaoLog.Write("WATCHDOG: " + text + burstPawns + " pawn(s) done in " + num7.ToString("F0") + "s so far (current: " + kind + ") | gcCount=" + GC.CollectionCount(0) + " | " + PgaoLog.Mem());
					}
				}
			}
			catch (Exception)
			{
			}
		}
	}
}
