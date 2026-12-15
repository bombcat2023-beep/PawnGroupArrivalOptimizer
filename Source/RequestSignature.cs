using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Verse;

namespace PawnGroupArrivalOptimizer;

internal static class RequestSignature
{
	private static readonly List<string> names;

	private static readonly List<Func<object, object>> getters;

	private static readonly List<Action<object, object>> setters;

	private static readonly List<bool> isValidator;

	private static readonly Dictionary<string, int> index;

	private static int forcedXenotypeIndex;

	static RequestSignature()
	{
		names = new List<string>();
		getters = new List<Func<object, object>>();
		setters = new List<Action<object, object>>();
		isValidator = new List<bool>();
		index = new Dictionary<string, int>();
		forcedXenotypeIndex = -1;
		Type typeFromHandle = typeof(PawnGenerationRequest);
		PropertyInfo[] properties = typeFromHandle.GetProperties(BindingFlags.Instance | BindingFlags.Public);
		PropertyInfo[] array = properties;
		foreach (PropertyInfo propertyInfo in array)
		{
			if (propertyInfo.CanRead && propertyInfo.GetIndexParameters().Length == 0)
			{
				PropertyInfo pi = propertyInfo;
				Add(pi.Name, (object o) => pi.GetValue(o, null), (pi.GetSetMethod(nonPublic: true) != null) ? ((Action<object, object>)delegate(object o, object v)
				{
					pi.SetValue(o, v, null);
				}) : null);
			}
		}
		FieldInfo[] fields = typeFromHandle.GetFields(BindingFlags.Instance | BindingFlags.Public);
		FieldInfo[] array2 = fields;
		foreach (FieldInfo fieldInfo in array2)
		{
			FieldInfo fi = fieldInfo;
			Add(fi.Name, (object o) => fi.GetValue(o), delegate(object o, object v)
			{
				fi.SetValue(o, v);
			});
		}
	}

	private static void Add(string name, Func<object, object> getter, Action<object, object> setter)
	{
		index[name] = names.Count;
		if (name == "ForcedXenotype")
		{
			forcedXenotypeIndex = names.Count;
		}
		names.Add(name);
		getters.Add(getter);
		setters.Add(setter);
		isValidator.Add(name == "ValidatorPreGear" || name == "ValidatorPostGear");
	}

	public static string NameAt(int i)
	{
		return (i >= 0 && i < names.Count) ? names[i] : ("#" + i);
	}

	public static bool TryBuildForcedXenotypeFallback(PoolKey key, out PoolKey fallbackKey)
	{
		fallbackKey = null;
		if (key == null || forcedXenotypeIndex < 0 || forcedXenotypeIndex >= key.Vals.Length || key.Vals[forcedXenotypeIndex] == null)
		{
			return false;
		}
		fallbackKey = key.WithoutValueAt(forcedXenotypeIndex);
		return true;
	}

	private static bool TryGet(object boxed, string name, out object value)
	{
		value = null;
		if (!index.TryGetValue(name, out var value2))
		{
			return false;
		}
		value = getters[value2](boxed);
		return true;
	}

	private static bool TrySet(object boxed, string name, object value)
	{
		if (!index.TryGetValue(name, out var value2) || setters[value2] == null)
		{
			return false;
		}
		setters[value2](boxed, value);
		return true;
	}

	private static PawnGenerationRequest WithFreshPawn(PawnGenerationRequest req)
	{
		try
		{
			object obj = req;
			if (!TryGet(obj, "ForceRedressWorldPawnIfFormerColonist", out var value))
			{
				return req;
			}
			if (!TryGet(obj, "Inhabitant", out var value2))
			{
				return req;
			}
			if (true.Equals(value) || true.Equals(value2))
			{
				return req;
			}
			if (!TrySet(obj, "ForceGenerateNewPawn", true))
			{
				return req;
			}
			return (PawnGenerationRequest)obj;
		}
		catch (Exception)
		{
			return req;
		}
	}

	public static PawnGenerationRequest ForVanilla(PawnGenerationRequest req, bool freshPawn)
	{
		return freshPawn ? WithFreshPawn(req) : req;
	}

	public static PawnGenerationRequest ForFill(PawnGenerationRequest template, bool noRelations, bool freshPawn)
	{
		PawnGenerationRequest pawnGenerationRequest = template;
		try
		{
			if (noRelations)
			{
				object obj = pawnGenerationRequest;
				if (TrySet(obj, "CanGeneratePawnRelations", false))
				{
					pawnGenerationRequest = (PawnGenerationRequest)obj;
				}
			}
			if (freshPawn)
			{
				pawnGenerationRequest = WithFreshPawn(pawnGenerationRequest);
			}
		}
		catch (Exception)
		{
		}
		return pawnGenerationRequest;
	}

	public static bool TryBuild(PawnGenerationRequest req, out PoolKey key, out PawnGenerationRequest template, out Predicate<Pawn> pre, out Predicate<Pawn> post, out string bypassReason)
	{
		key = null;
		template = req;
		pre = null;
		post = null;
		bypassReason = null;
		try
		{
			object arg = req;
			object obj = req;
			object[] array = new object[getters.Count];
			for (int i = 0; i < getters.Count; i++)
			{
				object obj2 = getters[i](arg);
				if (isValidator[i])
				{
					if (obj2 != null)
					{
						if (!(obj2 is Predicate<Pawn> predicate))
						{
							bypassReason = "validator-type:" + names[i];
							return false;
						}
						if (setters[i] == null)
						{
							bypassReason = "validator-readonly:" + names[i];
							return false;
						}
						setters[i](obj, null);
						if (names[i] == "ValidatorPreGear")
						{
							pre = predicate;
						}
						else
						{
							post = predicate;
						}
					}
					array[i] = null;
					continue;
				}
				if (obj2 != null)
				{
					if (obj2 is Delegate)
					{
						bypassReason = "delegate:" + names[i];
						return false;
					}
					if (!(obj2 is string) && obj2 is IEnumerable)
					{
						bypassReason = "collection:" + names[i];
						return false;
					}
				}
				array[i] = obj2;
			}
			key = new PoolKey(array);
			template = (PawnGenerationRequest)obj;
			return true;
		}
		catch (Exception)
		{
			bypassReason = "signature-error";
			return false;
		}
	}
}
