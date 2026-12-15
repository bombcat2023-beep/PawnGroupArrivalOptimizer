using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using Verse;

namespace PawnGroupArrivalOptimizer;

internal static class PgaoLog
{
	private static string path;

	private static readonly object gate = new object();

	private static readonly StringBuilder pending = new StringBuilder(4096);

	private static float nextFlushRealtime;

	private static int flushFailures;

	private static string flushError;

	public static string FilePath => path;

	public static void Init()
	{
		try
		{
			path = Path.Combine(GenFilePaths.ConfigFolderPath, "PGAO_log.txt");
			File.WriteAllText(path, "PGAO log " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + Environment.NewLine);
			nextFlushRealtime = Time.realtimeSinceStartup + 1f;
		}
		catch (Exception ex)
		{
			path = null;
			Log.Warning("[PGAO] Could not initialize diagnostic log: " + ex.Message);
		}
	}

	public static void Write(string msg)
	{
		if (path == null)
		{
			return;
		}
		lock (gate)
		{
			pending.Append(DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)).Append(' ').AppendLine(msg);
		}
	}

	public static void FlushIfDue()
	{
		PgaoTickProfiler.Update();
		PgaoSlowLog.FlushIfDue();
		PgaoModHookProfiler.FlushIfDue();
		if (flushError != null)
		{
			Log.Warning("[PGAO] Diagnostic log write failed (will keep retrying): " + flushError);
			flushError = null;
		}
		if (path != null)
		{
			float realtimeSinceStartup = Time.realtimeSinceStartup;
			if (!(realtimeSinceStartup < nextFlushRealtime))
			{
				nextFlushRealtime = realtimeSinceStartup + 1f;
				Flush();
			}
		}
	}

	public static void Flush()
	{
		if (path == null)
		{
			return;
		}
		lock (gate)
		{
			if (pending.Length == 0)
			{
				return;
			}
			try
			{
				File.AppendAllText(path, pending.ToString());
				pending.Length = 0;
				flushFailures = 0;
			}
			catch (Exception ex)
			{
				flushFailures++;
				if (flushFailures == 1)
				{
					flushError = ex.Message;
				}
				if (pending.Length > 1000000)
				{
					pending.Length = 0;
				}
			}
		}
	}

	public static void Info(string msg)
	{
		Log.Message("[PGAO] " + msg);
		Write(msg);
		Flush();
	}

	public static void Warn(string msg)
	{
		Log.Warning("[PGAO] " + msg);
		Write("WARN " + msg);
		Flush();
	}

	public static void Debug(string msg)
	{
		PGAOSettings settings = PGAOMod.Settings;
		if (settings != null && settings.logging)
		{
			Write(msg);
		}
	}

	public static string Mem()
	{
		try
		{
			long num = GC.GetTotalMemory(forceFullCollection: false) / 1048576;
			string text = "";
			try
			{
				using Process process = Process.GetCurrentProcess();
				long num2 = process.WorkingSet64 / 1048576;
				if (num2 <= 0)
				{
					num2 = process.PrivateMemorySize64 / 1048576;
				}
				if (num2 > 0)
				{
					text = " process=" + num2 + "MB";
				}
			}
			catch (Exception)
			{
			}
			return "mem managed=" + num + "MB" + text;
		}
		catch (Exception)
		{
			return "mem ?";
		}
	}
}
