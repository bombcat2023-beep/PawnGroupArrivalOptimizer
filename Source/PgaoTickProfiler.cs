using System;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace PawnGroupArrivalOptimizer;

internal static class PgaoTickProfiler
{
	public struct TickSampleState
	{
		public long startTimestamp;

		public double budgetMs;

		public bool previousInTick;

		public bool previousCaptureOrigins;

		public bool sampleOrigins;
	}

	private const double WindowSeconds = 5.0;

	private const double MinDropPercent = 5.0;

	private const int OriginSampleEveryTicks = 10;

	private static Harmony harmony;

	private static bool enabled;

	private static long lastFrameTimestamp;

	private static long tickSequence;

	private static double windowSeconds;

	private static double expectedTicks;

	private static double totalTickMs;

	private static double maxTickMs;

	private static int completedTicks;

	private static int slowTicks;

	private static int originSamples;

	[ThreadStatic]
	private static bool inTick;

	[ThreadStatic]
	private static bool captureOrigins;

	public static bool Enabled => enabled;

	public static bool InTick => inTick;

	public static bool CaptureOrigins => enabled && captureOrigins;

	public static void Configure(bool shouldEnable)
	{
		if (enabled == shouldEnable)
		{
			return;
		}
		if (!shouldEnable)
		{
			Disable();
			return;
		}
		MethodInfo methodInfo = AccessTools.Method(typeof(TickManager), "DoSingleTick");
		if (methodInfo == null)
		{
			PgaoLog.Warn("TPS profiler could not start: TickManager.DoSingleTick was not found.");
			return;
		}
		try
		{
			if (harmony == null)
			{
				harmony = new Harmony("PGAO.TickProfiler");
			}
			HarmonyMethod prefix = new HarmonyMethod(typeof(PgaoTickProfiler), "Prefix")
			{
				priority = 800
			};
			HarmonyMethod finalizer = new HarmonyMethod(typeof(PgaoTickProfiler), "Finalizer")
			{
				priority = 0
			};
			harmony.Patch(methodInfo, prefix, null, null, finalizer);
			enabled = true;
			lastFrameTimestamp = 0L;
			tickSequence = 0L;
			ResetWindow();
			PgaoLog.Write("TPS-PROFILER enabled; measuring DoSingleTick over 5-second windows; mod tick origins sampled every " + 10 + " ticks.");
		}
		catch (Exception ex)
		{
			enabled = false;
			if (harmony != null)
			{
				try
				{
					harmony.Unpatch(methodInfo, HarmonyPatchType.Prefix, harmony.Id);
					harmony.Unpatch(methodInfo, HarmonyPatchType.Finalizer, harmony.Id);
				}
				catch (Exception ex2)
				{
					PgaoLog.Warn("Could not remove a partially installed TPS profiler patch: " + ex2.Message);
				}
			}
			PgaoLog.Warn("TPS profiler could not be enabled: " + ex);
		}
	}

	public static void Update()
	{
		if (!enabled)
		{
			return;
		}
		TickManager tickManager = Find.TickManager;
		if (Current.ProgramState != ProgramState.Playing || tickManager == null || tickManager.Paused || tickManager.TickRateMultiplier <= 0f)
		{
			lastFrameTimestamp = Stopwatch.GetTimestamp();
			ResetWindow();
			return;
		}
		long timestamp = Stopwatch.GetTimestamp();
		if (lastFrameTimestamp == 0)
		{
			lastFrameTimestamp = timestamp;
			return;
		}
		double num = (double)(timestamp - lastFrameTimestamp) / (double)Stopwatch.Frequency;
		lastFrameTimestamp = timestamp;
		if (num <= 0.0)
		{
			return;
		}
		windowSeconds += num;
		expectedTicks += 60.0 * (double)tickManager.TickRateMultiplier * num;
		if (!(windowSeconds < 5.0))
		{
			double num2 = expectedTicks / windowSeconds;
			double num3 = (double)completedTicks / windowSeconds;
			double num4 = ((expectedTicks > 0.0) ? (100.0 * (expectedTicks - (double)completedTicks) / expectedTicks) : 0.0);
			if (num4 >= 5.0 || (slowTicks > 0 && maxTickMs >= 50.0))
			{
				PgaoLog.Write("TPS-DROP target=" + num2.ToString("F1") + " actual=" + num3.ToString("F1") + " lost=" + num4.ToString("F1") + "% window=" + windowSeconds.ToString("F1") + "s ticks=" + completedTicks + " slowTicks=" + slowTicks + " avgTickMs=" + ((completedTicks > 0) ? (totalTickMs / (double)completedTicks).ToString("F2") : "n/a") + " maxTickMs=" + maxTickMs.ToString("F2") + " originSamples=" + originSamples + "; hook timings are sampled, inclusive, and may overlap.");
				PgaoModHookProfiler.WriteTickSummary("drop", originSamples);
			}
			else
			{
				PgaoModHookProfiler.ResetTickWindow();
			}
			ResetWindow();
		}
	}

	public static void Prefix(out TickSampleState __state)
	{
		if (!enabled)
		{
			__state = default(TickSampleState);
			return;
		}
		float num = Find.TickManager?.TickRateMultiplier ?? 0f;
		__state = new TickSampleState
		{
			startTimestamp = Stopwatch.GetTimestamp(),
			budgetMs = ((num > 0f) ? (1000.0 / (60.0 * (double)num)) : 0.0),
			previousInTick = inTick,
			previousCaptureOrigins = captureOrigins
		};
		inTick = true;
		captureOrigins = ++tickSequence % 10 == 0;
		__state.sampleOrigins = captureOrigins;
	}

	public static Exception Finalizer(Exception __exception, TickSampleState __state)
	{
		if (__state.startTimestamp == 0)
		{
			return __exception;
		}
		try
		{
			double num = (double)(Stopwatch.GetTimestamp() - __state.startTimestamp) * 1000.0 / (double)Stopwatch.Frequency;
			completedTicks++;
			totalTickMs += num;
			if (num > maxTickMs)
			{
				maxTickMs = num;
			}
			if (__state.budgetMs > 0.0 && num > __state.budgetMs)
			{
				slowTicks++;
			}
			if (__state.sampleOrigins)
			{
				originSamples++;
			}
		}
		finally
		{
			inTick = __state.previousInTick;
			captureOrigins = __state.previousCaptureOrigins;
		}
		return __exception;
	}

	private static void Disable()
	{
		MethodInfo methodInfo = AccessTools.Method(typeof(TickManager), "DoSingleTick");
		if (methodInfo != null && harmony != null)
		{
			try
			{
				harmony.Unpatch(methodInfo, HarmonyPatchType.Prefix, harmony.Id);
				harmony.Unpatch(methodInfo, HarmonyPatchType.Finalizer, harmony.Id);
			}
			catch (Exception ex)
			{
				PgaoLog.Warn("Could not remove the TPS profiler patch: " + ex.Message);
			}
		}
		enabled = false;
		inTick = false;
		captureOrigins = false;
		lastFrameTimestamp = 0L;
		ResetWindow();
		PgaoLog.Write("TPS-PROFILER disabled.");
	}

	private static void ResetWindow()
	{
		windowSeconds = 0.0;
		expectedTicks = 0.0;
		totalTickMs = 0.0;
		maxTickMs = 0.0;
		completedTicks = 0;
		slowTicks = 0;
		originSamples = 0;
		PgaoModHookProfiler.ResetTickWindow();
	}
}
