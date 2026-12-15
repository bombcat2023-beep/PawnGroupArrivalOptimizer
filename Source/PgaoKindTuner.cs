using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Verse;

namespace PawnGroupArrivalOptimizer;

internal static class PgaoKindTuner
{
	private sealed class Original
	{
		public List<string> tags;

		public FloatRange money;

		public float headgear;
	}

	private static readonly Dictionary<PawnKindDef, Original> originals = new Dictionary<PawnKindDef, Original>();

	public static string LastReport = "";

	private static Original Remember(PawnKindDef kind)
	{
		if (!originals.TryGetValue(kind, out var value))
		{
			value = new Original();
			value.tags = kind.apparelTags;
			value.money = kind.apparelMoney;
			value.headgear = kind.apparelAllowHeadgearChance;
			originals[kind] = value;
		}
		return value;
	}

	public static void Restore()
	{
		foreach (KeyValuePair<PawnKindDef, Original> original in originals)
		{
			original.Key.apparelTags = original.Value.tags;
			original.Key.apparelMoney = original.Value.money;
			original.Key.apparelAllowHeadgearChance = original.Value.headgear;
		}
		originals.Clear();
	}

	private static List<string> ParseList(string value)
	{
		List<string> list = new List<string>();
		string[] array = value.Split(new char[1] { ',' });
		string[] array2 = array;
		foreach (string text in array2)
		{
			string text2 = text.Trim();
			if (text2.Length > 0)
			{
				list.Add(text2);
			}
		}
		return list;
	}

	private static bool ParseFloat(string value, out float f)
	{
		return float.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out f);
	}

	private static bool ApplyToken(PawnKindDef kind, string token, StringBuilder errors, string lineText)
	{
		string text = token.Trim();
		if (text.StartsWith("tags+=", StringComparison.OrdinalIgnoreCase))
		{
			Remember(kind);
			List<string> list = ((kind.apparelTags != null) ? new List<string>(kind.apparelTags) : new List<string>());
			foreach (string item in ParseList(text.Substring(6)))
			{
				if (!list.Contains(item))
				{
					list.Add(item);
				}
			}
			kind.apparelTags = list;
			return true;
		}
		if (text.StartsWith("tags=", StringComparison.OrdinalIgnoreCase))
		{
			Remember(kind);
			kind.apparelTags = ParseList(text.Substring(5));
			return true;
		}
		if (text.StartsWith("money*", StringComparison.OrdinalIgnoreCase))
		{
			string text2 = text.Substring(6);
			if (text2.StartsWith("="))
			{
				text2 = text2.Substring(1);
			}
			if (!ParseFloat(text2, out var f) || f < 0f)
			{
				errors.Append("\n  bad number in '" + lineText + "'");
				return false;
			}
			Original original = Remember(kind);
			kind.apparelMoney = new FloatRange(original.money.min * f, original.money.max * f);
			return true;
		}
		if (text.StartsWith("headgear=", StringComparison.OrdinalIgnoreCase))
		{
			if (!ParseFloat(text.Substring(9), out var f2))
			{
				errors.Append("\n  bad number in '" + lineText + "'");
				return false;
			}
			Remember(kind);
			kind.apparelAllowHeadgearChance = Math.Max(0f, Math.Min(1f, f2));
			return true;
		}
		errors.Append("\n  unknown setting '" + text + "' in '" + lineText + "'");
		return false;
	}

	public static void Apply()
	{
		try
		{
			Restore();
			string text = PGAOMod.Settings?.kindTuning;
			if (string.IsNullOrEmpty(text) || text.Trim().Length == 0)
			{
				LastReport = "No kind tuning lines.";
				return;
			}
			int num = 0;
			int num2 = 0;
			StringBuilder stringBuilder = new StringBuilder();
			string[] array = text.Replace("\r", "").Split(new char[1] { '\n' });
			string[] array2 = array;
			foreach (string text2 in array2)
			{
				string text3 = text2.Trim();
				if (text3.Length == 0 || text3.StartsWith("#") || text3.StartsWith("//"))
				{
					continue;
				}
				num++;
				int num3 = text3.IndexOf(':');
				if (num3 <= 0)
				{
					stringBuilder.Append("\n  missing ':' in '" + text3 + "'");
					continue;
				}
				string text4 = text3.Substring(0, num3).Trim();
				PawnKindDef namedSilentFail = DefDatabase<PawnKindDef>.GetNamedSilentFail(text4);
				if (namedSilentFail == null)
				{
					stringBuilder.Append("\n  unknown pawn kind '" + text4 + "'");
					continue;
				}
				bool flag = false;
				string[] array3 = text3.Substring(num3 + 1).Split(new char[1] { ';' });
				string[] array4 = array3;
				foreach (string text5 in array4)
				{
					if (text5.Trim().Length != 0 && ApplyToken(namedSilentFail, text5, stringBuilder, text3))
					{
						flag = true;
					}
				}
				if (flag)
				{
					num2++;
				}
			}
			LastReport = num2 + " of " + num + " kind tuning line(s) applied." + stringBuilder;
			PgaoLog.Info("Kind tuning: " + LastReport.Replace("\n", " | "));
		}
		catch (Exception ex)
		{
			LastReport = "Kind tuning failed: " + ex.Message;
			PgaoLog.Warn(LastReport);
		}
	}
}
