using System.Globalization;
using System.Text.Json;

namespace MusicPumpCard;

internal sealed record CardOptions(string Palette = "neon", string KickColor = "#ff2f6d", string SnareColor = "#2fd8ff",
	string HatColor = "#ffc53d", string BaseColor = "#12141a", double Gain = 1, string Glow = "standard", bool ShowBpm = false,
	bool ShowMeters = false, bool ShowTitle = false, bool ShowStatus = false, string Title = "", string Subtitle = "",
	string BorderColor = "#2fd8ff", bool ShowBorder = true, int BorderWidth = 2, bool SuppressVocals = true,
	string BorderRate = "beat", int FadeMs = 140)
{
	internal const string Schema = """
	{"type":"object","properties":{
	  "palette":{"type":"string","enum":["neon","sunset","ice","custom"]},
	  "kickColor":{"type":"string"},"snareColor":{"type":"string"},"hatColor":{"type":"string"},
	  "baseColor":{"type":"string"},"gain":{"type":"number","minimum":0.4,"maximum":2.5},
	  "glow":{"type":"string","enum":["soft","standard","sharp"]},
	  "showBpm":{"type":"boolean"},"showMeters":{"type":"boolean"},"showTitle":{"type":"boolean"},"showStatus":{"type":"boolean"},
	  "borderColor":{"type":"string"},"showBorder":{"type":"boolean"},"borderWidth":{"type":"number","minimum":1,"maximum":10},
	  "suppressVocals":{"type":"boolean"},"borderRate":{"type":"string","enum":["beat","odd","even","drums"]},
	  "fadeMs":{"type":"number","minimum":60,"maximum":600},
	  "title":{"type":"string"},"subtitle":{"type":"string"}
	}}
	""";

	internal const string Defaults = """
	{"palette":"neon","kickColor":"#ff2f6d","snareColor":"#2fd8ff","hatColor":"#ffc53d","baseColor":"#12141a","gain":1,"glow":"standard","showBpm":false,"showMeters":false,"showTitle":false,"showStatus":false,"borderColor":"#2fd8ff","showBorder":true,"borderWidth":2,"suppressVocals":true,"borderRate":"beat","fadeMs":140}
	""";

	private static readonly (string Kick, string Snare, string Hat) Neon = ("#ff2f6d", "#2fd8ff", "#ffc53d");
	private static readonly (string Kick, string Snare, string Hat) Sunset = ("#ff5a36", "#ffb52e", "#ff6fb5");
	private static readonly (string Kick, string Snare, string Hat) Ice = ("#3fa9ff", "#9ff3ff", "#8f7dff");
	private static readonly Rgb Idle = new(0x12, 0x14, 0x1a);

	/// <summary>Resolved kick, snare and hi-hat colors for this card.</summary>
	internal (string Kick, string Snare, string Hat) Colors => Palette switch
	{
		"sunset" => Sunset,
		"ice" => Ice,
		"custom" => (KickColor, SnareColor, HatColor),
		_ => Neon
	};

	internal static CardOptions Read(JsonElement data)
	{
		JsonElement Get(string key) => data.ValueKind == JsonValueKind.Object && data.TryGetProperty(key, out var value) ? value : default;
		string Text(string key, string fallback) => Get(key) is { ValueKind: JsonValueKind.String } value ? value.GetString() ?? fallback : fallback;
		bool Flag(string key, bool fallback) => Get(key).ValueKind is JsonValueKind.True or JsonValueKind.False ? Get(key).GetBoolean() : fallback;
		double Number(string key, double fallback) => Get(key) is { ValueKind: JsonValueKind.Number } value && value.TryGetDouble(out var number) && double.IsFinite(number) ? number : fallback;
		static string Color(string value, string fallback) => Rgb.Parse(value, Rgb.Parse(fallback, Idle)).Hex;
		var palette = Text("palette", "neon");
		if (palette is not ("neon" or "sunset" or "ice" or "custom")) palette = "neon";
		var glow = Text("glow", "standard");
		if (glow is not ("soft" or "standard" or "sharp")) glow = "standard";
		var borderRate = Text("borderRate", "beat") switch { "odd" or "half" => "odd", "even" => "even", "drums" => "drums", _ => "beat" };
		return new(palette, Color(Text("kickColor", Neon.Kick), Neon.Kick), Color(Text("snareColor", Neon.Snare), Neon.Snare),
			Color(Text("hatColor", Neon.Hat), Neon.Hat), Color(Text("baseColor", "#12141a"), "#12141a"),
			Math.Clamp(Number("gain", 1), 0.4, 2.5), glow, Flag("showBpm", false), Flag("showMeters", false), Flag("showTitle", false),
			Flag("showStatus", false), Text("title", "").Trim(), Text("subtitle", "").Trim(),
			Color(Text("borderColor", "#2fd8ff"), "#2fd8ff"), Flag("showBorder", true),
			Math.Clamp((int)Math.Round(Number("borderWidth", 2)), 1, 10), Flag("suppressVocals", true), borderRate,
			Math.Clamp((int)Math.Round(Number("fadeMs", 140)), 60, 600));
	}
}

/// <summary>Opaque 8-bit RGB used for the flash blend; hex strings are the only format the host consumes.</summary>
internal readonly record struct Rgb(byte R, byte G, byte B)
{
	private static readonly Rgb DarkInk = new(0x0d, 0x0f, 0x14);
	private static readonly Rgb White = new(255, 255, 255);

	internal string Hex => string.Create(CultureInfo.InvariantCulture, $"#{R:x2}{G:x2}{B:x2}");

	/// <summary>WCAG relative luminance; the ink choice compares real contrast ratios, not raw channel values.</summary>
	internal float RelativeLuminance
	{
		get
		{
			static float Linear(byte channel)
			{
				var value = channel / 255f;
				return value <= 0.03928f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
			}
			return 0.2126f * Linear(R) + 0.7152f * Linear(G) + 0.0722f * Linear(B);
		}
	}

	internal static Rgb Parse(string? text, Rgb fallback)
	{
		if (string.IsNullOrWhiteSpace(text)) return fallback;
		var span = text.AsSpan().Trim();
		if (span.Length > 0 && span[0] == '#') span = span[1..];
		if (span.Length != 6
			|| !byte.TryParse(span[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var red)
			|| !byte.TryParse(span.Slice(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var green)
			|| !byte.TryParse(span.Slice(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var blue)) return fallback;
		return new(red, green, blue);
	}

	internal static Rgb Add(Rgb left, Rgb right) => new(Sum(left.R, right.R), Sum(left.G, right.G), Sum(left.B, right.B));

	internal static Rgb Scale(Rgb color, float factor) => new(Channel(color.R * factor), Channel(color.G * factor), Channel(color.B * factor));

	internal static Rgb Mix(Rgb from, Rgb to, float amount)
	{
		var t = Math.Clamp(amount, 0f, 1f);
		return new(Channel(from.R + (to.R - from.R) * t), Channel(from.G + (to.G - from.G) * t), Channel(from.B + (to.B - from.B) * t));
	}

	internal static Rgb InkFor(Rgb background)
	{
		var luminance = background.RelativeLuminance;
		var darkContrast = (luminance + 0.05f) / (DarkInk.RelativeLuminance + 0.05f);
		var lightContrast = 1.05f / (luminance + 0.05f);
		return lightContrast >= darkContrast ? White : DarkInk;
	}

	private static byte Sum(byte left, byte right) => (byte)Math.Min(255, left + right);

	private static byte Channel(float value) => (byte)Math.Clamp((int)MathF.Round(value), 0, 255);
}

/// <summary>Everything the view needs for one frame: colors, text and bar levels, derived per card options.</summary>
internal sealed record PulseReading(string Background, string Border, string Ink, string InkMuted, string Bpm, double Kick,
	double Snare, double Hat, string KickBar, string SnareBar, string HatBar)
{
	private const double BandDecayMs = 140;
	private static readonly Rgb Idle = new(0x12, 0x14, 0x1a);
	private static readonly Rgb White = new(255, 255, 255);

	internal static PulseReading From(PulseSnapshot snapshot, CardOptions options)
	{
		var (kickHex, snareHex, hatHex) = options.Colors;
		var idle = Rgb.Parse(options.BaseColor, Idle);
		var kickColor = Rgb.Parse(kickHex, Idle);
		var snareColor = Rgb.Parse(snareHex, Idle);
		var hatColor = Rgb.Parse(hatHex, Idle);
		var gamma = options.Glow switch { "soft" => 0.55, "sharp" => 1.9, _ => 1.0 };
		// The engine decays every envelope exponentially with a 140 ms time constant (beat pulses with 110 ms).
		// Raising such an exponential to the power 140/fade stretches or shortens that decay exactly, so the
		// card can pick its own fade time without the engine knowing about it. FadeMs = 140 keeps today's look.
		var power = gamma * BandDecayMs / options.FadeMs;
		var kick = Shape(options.SuppressVocals ? snapshot.Kick : snapshot.AllKick, options.Gain, power);
		var snare = Shape(options.SuppressVocals ? snapshot.Snare : snapshot.AllSnare, options.Gain, power);
		var hat = Shape(options.SuppressVocals ? snapshot.Hat : snapshot.AllHat, options.Gain, power);
		var beat = Shape(snapshot.Beat, options.Gain, power);
		// Additive mix on top of the idle tile keeps hits saturated; a screen blend washed every strong flash to pastel.
		var flash = Rgb.Add(Rgb.Add(Rgb.Scale(kickColor, (float)kick), Rgb.Scale(snareColor, (float)snare)),
			Rgb.Add(Rgb.Scale(hatColor, (float)hat), Rgb.Scale(White, (float)(beat * 0.15))));
		var background = Rgb.Add(idle, flash);
		var ink = Rgb.InkFor(background);
		// The frame stays faintly visible and lights up to the custom border color on the tempo grid: every
		// beat, odd or even beats only, or the displayed kick/snare hits when it should follow the drums.
		var frameBeat = options.BorderRate switch
		{
			"odd" or "half" => Shape(snapshot.OddBeat, options.Gain, power),
			"even" => Shape(snapshot.EvenBeat, options.Gain, power),
			"drums" => Math.Max(kick, snare),
			_ => beat
		};
		var border = Rgb.Scale(Rgb.Parse(options.BorderColor, Idle), (float)(0.38 + 0.62 * frameBeat));
		var bpm = snapshot.Status == PulseStatus.Locked && snapshot.Bpm > 0
			? ((int)Math.Round(snapshot.Bpm, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture)
			: "--";
		return new(background.Hex, options.ShowBorder ? border.Hex : background.Hex, ink.Hex, Rgb.Mix(ink, background, 0.28f).Hex, bpm,
			kick, snare, hat, kickColor.Hex, snareColor.Hex, hatColor.Hex);
	}

	private static double Shape(float level, double gain, double exponent)
	{
		var scaled = Math.Min(1.0, Math.Max(0.0, level * gain));
		return Math.Round(Math.Pow(scaled, exponent), 3);
	}
}
