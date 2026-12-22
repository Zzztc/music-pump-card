namespace MusicPumpCard.Tests;

/// <summary>Deterministic synthetic drum hits so detector and tempo tests never depend on real music.</summary>
internal static class Drums
{
	internal const int Rate = 48000;

	internal static float[] Render(double seconds, Action<Track> compose)
	{
		var track = new Track(seconds);
		compose(track);
		return track.Buffer;
	}
}

internal sealed class Track
{
	private static readonly (double Center, double Bandwidth, double Gain)[] Formants = [(700, 110, 1.0), (1200, 120, 0.6), (2600, 150, 0.25)];
	private readonly Random _random = new(17);
	private readonly List<(double Seconds, double Hz, double Amplitude)> _tones = [];

	internal Track(double seconds) => Buffer = new float[(int)Math.Round(seconds * Drums.Rate)];

	internal float[] Buffer { get; }

	/// <summary>Kick drum: sine sweep from 150 Hz down to 45 Hz with a fast decay.</summary>
	internal Track Kick(double at, double amplitude = 0.9)
	{
		var start = (int)(at * Drums.Rate);
		var length = (int)(0.12 * Drums.Rate);
		var phase = 0.0;
		for (var i = 0; i < length && start + i < Buffer.Length; i++)
		{
			var t = (double)i / Drums.Rate;
			var frequency = 45 + (150 - 45) * Math.Exp(-t / 0.035);
			phase += 2 * Math.PI * frequency / Drums.Rate;
			var envelope = Math.Exp(-t / 0.055) * Math.Min(1, t / 0.002);
			Buffer[start + i] += (float)(amplitude * envelope * Math.Sin(phase));
		}
		return this;
	}

	/// <summary>Snare: 190 Hz body plus broadband noise, 60 ms decay.</summary>
	internal Track Snare(double at, double amplitude = 0.7)
	{
		var start = (int)(at * Drums.Rate);
		var length = (int)(0.16 * Drums.Rate);
		var phase = 0.0;
		for (var i = 0; i < length && start + i < Buffer.Length; i++)
		{
			var t = (double)i / Drums.Rate;
			var envelope = Math.Exp(-t / 0.06) * Math.Min(1, t / 0.001);
			phase += 2 * Math.PI * 190 / Drums.Rate;
			var noise = _random.NextSingle() * 2 - 1;
			Buffer[start + i] += (float)(amplitude * envelope * (0.55 * noise + 0.45 * Math.Sin(phase)));
		}
		return this;
	}

	/// <summary>Hi-hat: high-passed noise burst, 16 ms decay.</summary>
	internal Track Hat(double at, double amplitude = 0.32)
	{
		var start = (int)(at * Drums.Rate);
		var length = (int)(0.05 * Drums.Rate);
		var previous = 0f;
		for (var i = 0; i < length && start + i < Buffer.Length; i++)
		{
			var t = (double)i / Drums.Rate;
			var envelope = Math.Exp(-t / 0.016) * Math.Min(1, t / 0.0005);
			var noise = _random.NextSingle() * 2 - 1;
			var high = noise - previous;
			previous = noise;
			Buffer[start + i] += (float)(amplitude * envelope * high * 0.5);
		}
		return this;
	}

	/// <summary>Sustained tone with a short attack and release; stands in for bass lines and pads.</summary>
	internal Track Tone(double at, double hz, double amplitude, double seconds)
	{
		var start = (int)(at * Drums.Rate);
		var length = (int)(seconds * Drums.Rate);
		for (var i = 0; i < length && start + i < Buffer.Length; i++)
		{
			var t = (double)i / Drums.Rate;
			var envelope = Math.Min(1, t / 0.03) * Math.Min(1, (seconds - t) / 0.03);
			Buffer[start + i] += (float)(amplitude * envelope * Math.Sin(2 * Math.PI * hz * t));
		}
		return this;
	}

	/// <summary>White noise bed at the given peak amplitude.</summary>
	internal Track Noise(double amplitude)
	{
		for (var i = 0; i < Buffer.Length; i++) Buffer[i] += (float)(amplitude * (_random.NextSingle() * 2 - 1));
		return this;
	}

	/// <summary>Sung vowel: a harmonic stack shaped by three formants, with optional vibrato.</summary>
	internal Track Vowel(double at, double seconds, double hz, double attack = 0.04, double amplitude = 0.5, double vibrato = 0.02)
	{
		var start = (int)(at * Drums.Rate);
		var length = (int)(seconds * Drums.Rate);
		var phase = 0.0;
		for (var i = 0; i < length && start + i < Buffer.Length; i++)
		{
			var t = (double)i / Drums.Rate;
			var f = hz * (1 + vibrato * Math.Sin(2 * Math.PI * 5.5 * t));
			phase += 2 * Math.PI * f / Drums.Rate;
			var sum = 0.0;
			for (var h = 1; h <= 30 && h * f < 8000; h++)
			{
				var fh = h * f;
				var weight = 0.0;
				foreach (var (center, bandwidth, gain) in Formants) weight += gain / (1 + Math.Pow((fh - center) / bandwidth, 2));
				sum += weight * Math.Sin(h * phase) / h;
			}
			var envelope = Math.Min(1, t / attack) * Math.Min(1, (seconds - t) / 0.08);
			Buffer[start + i] += (float)(amplitude * envelope * sum * 0.6);
		}
		return this;
	}

	/// <summary>Sibilant consonant ("s", "sh"): band-emphasised noise burst of about 90 ms.</summary>
	internal Track Sibilant(double at, double amplitude = 0.12)
	{
		var start = (int)(at * Drums.Rate);
		var length = (int)(0.09 * Drums.Rate);
		var previous = 0f;
		var low = 0f;
		for (var i = 0; i < length && start + i < Buffer.Length; i++)
		{
			var t = (double)i / Drums.Rate;
			var noise = _random.NextSingle() * 2 - 1;
			var band = noise - previous - 0.6f * low;
			low += (noise - low) * 0.5f;
			previous = noise;
			Buffer[start + i] += (float)(amplitude * Math.Exp(-Math.Pow((t - 0.04) / 0.03, 2)) * band);
		}
		return this;
	}

	/// <summary>Staccato pitched tone: 8 ms attack, exponential decay (plucked or struck tonal hit).</summary>
	internal Track Pluck(double at, double hz, double amplitude = 0.4, double decaySeconds = 0.12)
	{
		var start = (int)(at * Drums.Rate);
		var length = (int)(Math.Min(1.0, decaySeconds * 6) * Drums.Rate);
		for (var i = 0; i < length && start + i < Buffer.Length; i++)
		{
			var t = (double)i / Drums.Rate;
			var envelope = Math.Exp(-t / decaySeconds) * Math.Min(1, t / 0.008);
			var value = Math.Sin(2 * Math.PI * hz * t) + 0.5 * Math.Sin(4 * Math.PI * hz * t) + 0.25 * Math.Sin(6 * Math.PI * hz * t);
			Buffer[start + i] += (float)(amplitude * envelope * value * 0.5);
		}
		return this;
	}

	/// <summary>Plosive consonant ("p", "t", "k"): very short broadband burst of about 16 ms.</summary>
	internal Track Plosive(double at, double amplitude = 0.35)
	{
		var start = (int)(at * Drums.Rate);
		var length = (int)(0.016 * Drums.Rate);
		for (var i = 0; i < length && start + i < Buffer.Length; i++)
		{
			var t = (double)i / Drums.Rate;
			Buffer[start + i] += (float)(amplitude * Math.Exp(-t / 0.004) * (_random.NextSingle() * 2 - 1));
		}
		return this;
	}

	internal double Peak()
	{
		var peak = 0.0;
		foreach (var sample in Buffer) peak = Math.Max(peak, Math.Abs(sample));
		return peak;
	}
}
