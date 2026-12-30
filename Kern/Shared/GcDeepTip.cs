using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using BepInEx.Configuration;
using UnityEngine;

namespace GC.Shared;

/// <summary>
/// DeepTip (Mod „DeepTip“, GUID gorduan.deeptip), seit 1.9.0 feste Abhängigkeit aller GC-Pakete (Gorduan, 30.10.2026: „DeepTip
/// muss ohne unsere Mods funktionieren. Unsere Mods bauen nur darauf auf und nutzen es als Abhängigkeit.“):
///  * Glossar je Mod: deeptip\de.json und deeptip\en.json im Mod-Ordner, eingebettet (Directory.Build.props). Der Kern meldet
///    es an, sobald die Mod sich anmeldet (GcKern.Register); eine ausgeschaltete Mod meldet sich nicht an, ihr Glossar fehlt.
///  * Live-Werte: Jede Einstellung im Menü GC Option steht als {gc_&lt;mod&gt;_&lt;schlüssel&gt;} in den Texten, mit Einheit (z. B.
///    {gc_kisten_stationchests_distance} → „30 m“). Begriffe in Valheims Tooltips (auch die unserer Items) verlinkt DeepTip
///    selbst über die aliases der Einträge.
///  * Menü GC Option: Der Name einer Funktion öffnet ihr Fenster (gc.&lt;mod&gt;.&lt;schlüssel&gt;, sonst gc.&lt;mod&gt;).
/// </summary>
public static class GcDeepTip
{
	private static readonly HashSet<string> Registered = new(StringComparer.Ordinal);

	/// <summary>Glossar einer Mod aus ihren eingebetteten Dateien (Name „&lt;Namensraum&gt;.deeptip.&lt;sprache&gt;.json“).</summary>
	public static void RegisterMod(Assembly assembly, string rootNamespace, string owner)
	{
		string prefix = rootNamespace + ".deeptip.";
		int loaded = 0;
		foreach (string resource in assembly.GetManifestResourceNames())
		{
			if (!resource.StartsWith(prefix, StringComparison.Ordinal) || !resource.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || !Registered.Add(resource))
			{
				continue;
			}
			string locale = resource.Substring(prefix.Length, resource.Length - prefix.Length - ".json".Length);
			using Stream? stream = assembly.GetManifestResourceStream(resource);
			if (stream == null)
			{
				continue;
			}
			using StreamReader reader = new(stream, Encoding.UTF8);
			if (DeepTip.Api.Register(owner, reader.ReadToEnd(), locale))
			{
				loaded++;
			}
		}
		if (loaded > 0)
		{
			KernPlugin.Log.LogInfo($"{owner}: DeepTip-Glossar angemeldet ({loaded} Sprachen).");
		}
	}

	/// <summary>Live-Wert {name} für die Glossare.</summary>
	public static void Value(string name, Func<string?> provider) => DeepTip.Api.SetValue(name, provider);

	public static bool Has(string key) => DeepTip.Api.Has(key);

	/// <summary>Maus auf dem Element öffnet das Fenster des ersten vorhandenen Eintrags. false: keiner vorhanden.</summary>
	public static bool Mark(GameObject element, params string[] keys)
	{
		foreach (string key in keys)
		{
			if (element != null && DeepTip.Api.Has(key))
			{
				DeepTip.Api.Mark(element, key);
				return true;
			}
		}
		return false;
	}

	/// <summary>
	/// Wert einer Einstellung für {gc_…}: an/aus und Tastennamen in der Sprache des Spiels (gck_dt_* in den Kern-Texten; DeepTip
	/// folgt derselben Sprache), Zahlen mit dem Dezimalzeichen der Glossar-Sprache und Einheit, Auswahlwerte mit ihrem Text aus
	/// dem Menü („enum_&lt;Wert&gt;“ der Mod; ohne Text der Name des Werts, wie im Menü).
	/// </summary>
	internal static string Format(ConfigEntryBase entry, string unit, Func<string, string>? choiceText = null)
	{
		object value = entry.BoxedValue;
		string text = value switch
		{
			bool b => GcLoc.Get(b ? "gck_dt_on" : "gck_dt_off"),
			float f => Number(f),
			double d => Number(d),
			int i => i.ToString(CultureInfo.InvariantCulture),
			KeyboardShortcut shortcut => Shortcut(shortcut),
			KeyCode code => Key(code),
			_ => value?.ToString() ?? "",
		};
		if ((value is Enum || value is string) && choiceText != null && text.Length > 0)
		{
			string shown = choiceText(text);
			text = shown.EndsWith("enum_" + text, StringComparison.Ordinal) ? text : shown;
		}
		return unit.Length > 0 && value is not bool ? text + unit : text;
	}

	/// <summary>Tasten lesbar, Zusatztasten vorn: „Alt+L“ statt BepInEx' „L + LeftAlt“.</summary>
	private static string Shortcut(KeyboardShortcut shortcut)
	{
		if (shortcut.MainKey == KeyCode.None)
		{
			return Key(KeyCode.None);
		}
		List<string> parts = new();
		foreach (KeyCode modifier in shortcut.Modifiers)
		{
			parts.Add(Key(modifier));
		}
		parts.Add(Key(shortcut.MainKey));
		return string.Join("+", parts);
	}

	private static string Key(KeyCode code)
	{
		switch (code)
		{
			case KeyCode.None: return GcLoc.Get("gck_dt_key_none");
			case KeyCode.LeftAlt:
			case KeyCode.RightAlt: return "Alt";
			case KeyCode.LeftShift:
			case KeyCode.RightShift: return GcLoc.Get("gck_dt_key_shift");
			case KeyCode.LeftControl:
			case KeyCode.RightControl: return GcLoc.Get("gck_dt_key_ctrl");
			case KeyCode.Mouse0: return GcLoc.Get("gck_dt_key_mouse_left");
			case KeyCode.Mouse1: return GcLoc.Get("gck_dt_key_mouse_right");
			case KeyCode.Mouse2: return GcLoc.Get("gck_dt_key_mouse_middle");
			case KeyCode.Delete: return GcLoc.Get("gck_dt_key_delete");
			case KeyCode.Escape: return "Esc";
			case KeyCode.Space: return GcLoc.Get("gck_dt_key_space");
			case KeyCode.Return: return GcLoc.Get("gck_dt_key_enter");
		}
		if (code >= KeyCode.Alpha0 && code <= KeyCode.Alpha9)
		{
			return ((int)(code - KeyCode.Alpha0)).ToString(CultureInfo.InvariantCulture);
		}
		if (code >= KeyCode.Mouse3 && code <= KeyCode.Mouse6)
		{
			return GcLoc.Get("gck_dt_key_mouse_n", ((int)(code - KeyCode.Mouse0) + 1).ToString(CultureInfo.InvariantCulture));
		}
		return code.ToString();
	}

	/// <summary>
	/// Sprachen (Codes wie in DeepTip, ohne Region) mit Dezimalkomma; alle anderen (en, ja, ko, zh, th, hi, ar …) schreiben einen
	/// Punkt. Fest statt CultureInfo, weil Monos Kulturdaten für neutrale Kulturen („de“) nicht verlässlich sind.
	/// </summary>
	private static readonly HashSet<string> DecimalComma = new(StringComparer.OrdinalIgnoreCase)
	{
		"de", "fr", "es", "it", "pt", "ru", "pl", "cs", "sk", "hu", "ro", "bg", "el", "tr", "uk", "sv", "no", "nb", "da", "fi", "is",
		"nl", "et", "lv", "lt", "hr", "sr", "sl", "mk", "ka", "vi", "id",
	};

	private static string Number(double value)
	{
		string locale = DeepTip.Api.Locale ?? "en";
		int dash = locale.IndexOf('-');
		string text = value.ToString("0.##", CultureInfo.InvariantCulture);
		return DecimalComma.Contains(dash > 0 ? locale.Substring(0, dash) : locale) ? text.Replace('.', ',') : text;
	}
}
