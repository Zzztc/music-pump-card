using MusicPumpCard.Audio;
using NUnit.Framework;

namespace MusicPumpCard.Tests;

[TestFixture]
public sealed class DetectorTests
{
	private static (List<Onset> Onsets, List<(double Time, float Flux)> Hops) Run(float[] samples, int chunk = 480)
	{
		var onsets = new List<Onset>();
		var hops = new List<(double, float)>();
		var detector = new BeatDetector(Drums.Rate, (time, flux) => hops.Add((time, flux)), onsets.Add);
		for (var i = 0; i < samples.Length; i += chunk)
			detector.Process(samples.AsSpan(i, Math.Min(chunk, samples.Length - i)));
		return (onsets, hops);
	}

	private static (List<Onset> Raw, List<Onset> Hits) RunHits(float[] samples, BeatDetectorSettings? settings = null)
	{
		var raw = new List<Onset>();
		var hits = new List<Onset>();
		var detector = new BeatDetector(Drums.Rate, null, raw.Add, settings, hits.Add);
		for (var i = 0; i < samples.Length; i += 480)
			detector.Process(samples.AsSpan(i, Math.Min(480, samples.Length - i)));
		return (raw, hits);
	}

	private static string Times(IEnumerable<Onset> onsets) => string.Join(", ", onsets.Select(o => $"{o.Band}@{o.TimeSeconds:F3}({o.Strength:F2})"));

	private static string HitTimes(IEnumerable<Onset> onsets) => string.Join(", ", onsets.Select(o => $"{o.Band}@{o.TimeSeconds:F2}{(o.Delayed ? "d" : "")}"));

	[Test]
	public void Fft_puts_an_on_bin_sine_in_its_bin_with_a_predictable_magnitude()
	{
		const int size = 4096;
		var fft = new Fft(size);
		var samples = new float[size];
		// Bin 85 at 48 kHz: 85 * 48000 / 4096 Hz. The detector scales magnitudes by 4/window, which assumes a Hann window.
		for (var i = 0; i < size; i++)
		{
			var hann = 0.5f - 0.5f * MathF.Cos(2 * MathF.PI * i / size);
			samples[i] = 0.5f * hann * MathF.Sin(2 * MathF.PI * 85 * i / size);
		}
		var magnitudes = new float[size / 2 + 1];
		fft.Magnitudes(samples, magnitudes);
		var peak = 1;
		for (var k = 2; k < magnitudes.Length; k++)
			if (magnitudes[k] > magnitudes[peak]) peak = k;
		Assert.That(peak, Is.EqualTo(85));
		Assert.That(magnitudes[peak] * 4 / size, Is.EqualTo(0.5).Within(1e-3));
		Assert.That(magnitudes[10] * 4 / size, Is.LessThan(1e-3));
	}

	[Test]
	public void Kicks_fire_the_low_band_once_per_hit_at_the_right_time()
	{
		double[] kicks = [0.6, 1.1, 1.6, 2.1, 2.6, 3.1, 3.6, 4.1];
		var samples = Drums.Render(4.8, track => { foreach (var at in kicks) track.Kick(at); });
		var (onsets, _) = Run(samples);
		var low = onsets.Where(o => o.Band == Band.Low).ToArray();
		Assert.That(low, Has.Length.EqualTo(kicks.Length), Times(low));
		foreach (var at in kicks)
			Assert.That(low.Any(o => Math.Abs(o.TimeSeconds - at) <= 0.07), Is.True, $"missing low onset near {at:F2}s: {Times(low)}");
		Assert.That(low.All(o => o.Strength is >= 0.35f and <= 1f), Is.True, Times(low));
	}

	[Test]
	public void Snares_fire_the_mid_band_and_not_the_low_band()
	{
		double[] snares = [0.6, 1.1, 1.6, 2.1, 2.6, 3.1];
		var samples = Drums.Render(3.8, track => { foreach (var at in snares) track.Snare(at); });
		var (onsets, _) = Run(samples);
		var mid = onsets.Where(o => o.Band == Band.Mid).ToArray();
		Assert.That(mid, Has.Length.EqualTo(snares.Length), Times(onsets));
		foreach (var at in snares)
			Assert.That(mid.Any(o => Math.Abs(o.TimeSeconds - at) <= 0.07), Is.True, $"missing mid onset near {at:F2}s: {Times(mid)}");
		Assert.That(onsets.Count(o => o.Band == Band.Low), Is.Zero, Times(onsets));
	}

	[Test]
	public void Sixteenth_note_hats_fire_the_high_band_between_refractory_limits()
	{
		const double step = 0.25 * 60 / 140; // 16ths at 140 BPM: 107 ms
		var hats = Enumerable.Range(0, 24).Select(i => 0.6 + i * step).ToArray();
		var samples = Drums.Render(4.4, track => { foreach (var at in hats) track.Hat(at); });
		var (onsets, _) = Run(samples);
		var high = onsets.Where(o => o.Band == Band.High).ToArray();
		Assert.That(high.Length, Is.InRange(hats.Length - 1, hats.Length), Times(high));
		foreach (var at in hats.Skip(1))
			Assert.That(high.Any(o => Math.Abs(o.TimeSeconds - at) <= 0.06), Is.True, $"missing high onset near {at:F2}s: {Times(high)}");
	}

	[Test]
	public void Groove_separates_kicks_snares_and_hats_into_their_bands()
	{
		const double beat = 0.6; // 100 BPM
		var kicks = new List<double>();
		var snares = new List<double>();
		var hats = new List<double>();
		for (var i = 0; i < 8; i++)
		{
			var at = 0.5 + i * beat;
			if (i % 2 == 0) kicks.Add(at); else snares.Add(at);
			hats.Add(at);
			hats.Add(at + beat / 2);
		}
		var samples = Drums.Render(5.6, track =>
		{
			foreach (var at in kicks) track.Kick(at);
			foreach (var at in snares) track.Snare(at);
			foreach (var at in hats) track.Hat(at, 0.3);
		});
		var (onsets, _) = Run(samples);
		foreach (var at in kicks)
			Assert.That(onsets.Any(o => o.Band == Band.Low && Math.Abs(o.TimeSeconds - at) <= 0.08), Is.True, $"kick {at:F2}s: {Times(onsets)}");
		foreach (var at in snares)
			Assert.That(onsets.Any(o => o.Band == Band.Mid && Math.Abs(o.TimeSeconds - at) <= 0.08), Is.True, $"snare {at:F2}s: {Times(onsets)}");
		Assert.That(onsets.Count(o => o.Band == Band.High), Is.GreaterThanOrEqualTo(hats.Count - 2), Times(onsets));
	}

	[Test]
	public void Silence_quiet_noise_and_a_held_bass_note_never_fire()
	{
		var silence = new float[Drums.Rate * 4];
		Assert.That(Run(silence).Onsets, Is.Empty);
		var quiet = Drums.Render(4, track => track.Noise(0.005));
		Assert.That(Run(quiet).Onsets, Is.Empty, "quiet dither noise must stay below the flux floor");
		var bass = Drums.Render(4, track => track.Tone(0.2, 55, 0.32, 3.5));
		var late = Run(bass).Onsets.Where(o => o.TimeSeconds > 0.5).ToArray();
		Assert.That(late, Is.Empty, "a held bass note has no positive flux after the attack");
	}

	[Test]
	public void Every_hop_emits_a_monotonic_full_band_flux()
	{
		var samples = Drums.Render(3, track => { track.Kick(0.5); track.Kick(1.0); track.Kick(1.5); track.Snare(2.0); });
		var (_, hops) = Run(samples);
		Assert.That(hops, Has.Count.GreaterThan(100));
		for (var i = 1; i < hops.Count; i++) Assert.That(hops[i].Time, Is.GreaterThan(hops[i - 1].Time));
		Assert.That(hops.Max(h => h.Flux), Is.GreaterThan(0.02f));
	}

	[Test]
	public void Detector_scales_to_other_capture_rates()
	{
		// Same kick pattern synthesized at 44.1 kHz must behave the same.
		const int rate = 44100;
		var samples = new float[rate * 4];
		double[] kicks = [0.6, 1.1, 1.6, 2.1];
		foreach (var at in kicks)
		{
			var start = (int)(at * rate);
			var phase = 0.0;
			for (var i = 0; i < (int)(0.12 * rate) && start + i < samples.Length; i++)
			{
				var t = (double)i / rate;
				phase += 2 * Math.PI * (45 + (150 - 45) * Math.Exp(-t / 0.035)) / rate;
				samples[start + i] += (float)(0.9 * Math.Exp(-t / 0.055) * Math.Sin(phase));
			}
		}
		var onsets = new List<Onset>();
		var detector = new BeatDetector(rate, null, onsets.Add);
		detector.Process(samples);
		var low = onsets.Where(o => o.Band == Band.Low).ToArray();
		Assert.That(low, Has.Length.EqualTo(kicks.Length), Times(low));
	}

	[Test]
	public void Held_vocal_notes_reach_the_raw_stream_but_never_the_hit_stream()
	{
		// Two held vowels with a gentle 40 ms attack and vibrato, one with a hard 8 ms attack.
		var samples = Drums.Render(4.6, track =>
		{
			track.Vowel(0.3, 1.0, 220, attack: 0.04, vibrato: 0.025);
			track.Vowel(1.65, 1.0, 262, attack: 0.04, vibrato: 0.025);
			track.Vowel(3.0, 1.0, 196, attack: 0.008, vibrato: 0.0);
		});
		var (raw, hits) = RunHits(samples);
		Assert.That(raw.Any(o => o.Band == Band.Mid), Is.True, "the raw stream still sees the vowel onsets: " + Times(raw));
		Assert.That(hits, Is.Empty, "held vocal notes must not flash: " + HitTimes(hits));
	}

	[Test]
	public void Consonants_still_flash_immediately()
	{
		var sibilants = Drums.Render(3.4, track => { for (var i = 0; i < 5; i++) track.Sibilant(0.4 + i * 0.6); });
		var (_, sibilantHits) = RunHits(sibilants);
		Assert.That(sibilantHits.Count(o => o.Band == Band.High && !o.Delayed), Is.GreaterThanOrEqualTo(4), HitTimes(sibilantHits));
		var plosives = Drums.Render(3.4, track => { for (var i = 0; i < 5; i++) track.Plosive(0.4 + i * 0.6); });
		var (_, plosiveHits) = RunHits(plosives);
		Assert.That(plosiveHits.Count(o => o.Band == Band.Mid && !o.Delayed), Is.GreaterThanOrEqualTo(4), HitTimes(plosiveHits));
		Assert.That(plosiveHits.Count(o => o.Band == Band.High && !o.Delayed), Is.GreaterThanOrEqualTo(4), HitTimes(plosiveHits));
	}

	[Test]
	public void Vocal_line_with_sibilants_keeps_only_the_consonants_in_the_hit_stream()
	{
		const double step = 0.42;
		var samples = Drums.Render(9.5, track =>
		{
			double[] pitches = [196, 220, 247, 220, 262, 196, 233, 220];
			var k = 0;
			for (var at = 0.5; at < 8.9; at += step, k++)
			{
				track.Vowel(at, 0.32, pitches[k % pitches.Length], attack: 0.035);
				if (k % 4 == 3) track.Sibilant(at - 0.1);
			}
		});
		var (raw, hits) = RunHits(samples);
		Assert.That(raw.Count(o => o.Band == Band.Mid), Is.GreaterThanOrEqualTo(2), "raw stream has vocal onsets: " + Times(raw));
		Assert.That(hits.Count(o => o.Band == Band.Mid), Is.Zero, "no held note may flash the snare color: " + HitTimes(hits));
		Assert.That(hits.Count(o => o.Band == Band.High), Is.InRange(2, 6), HitTimes(hits));
		Assert.That(hits.Count(o => o.Band == Band.Low), Is.Zero);
	}

	[Test]
	public void Groove_over_a_vocal_line_keeps_kicks_and_hats_and_loses_no_flashes()
	{
		const double beat = 0.6;
		var groove = Drums.Render(10, track =>
		{
			for (var i = 0; i * beat < 9.6; i++)
			{
				var at = 0.3 + i * beat;
				if (i % 2 == 0) track.Kick(at); else track.Snare(at);
				track.Hat(at, 0.3); track.Hat(at + beat * 0.5, 0.3);
			}
		});
		var (grooveRaw, grooveHits) = RunHits(groove);
		double[] pitches = [196, 220, 247, 220, 262, 196, 233, 220];
		var mixed = (float[])groove.Clone();
		var vocal = Drums.Render(10, track =>
		{
			var k = 0;
			for (var at = 0.5; at < 9.3; at += 0.42, k++)
			{
				track.Vowel(at, 0.32, pitches[k % pitches.Length], attack: 0.035);
				if (k % 4 == 3) track.Sibilant(at - 0.1);
			}
		});
		for (var i = 0; i < mixed.Length; i++) mixed[i] += vocal[i];
		var (raw, hits) = RunHits(mixed);
		Assert.That(hits.Count(o => o.Band == Band.Low), Is.EqualTo(grooveHits.Count(o => o.Band == Band.Low)), "every kick still flashes");
		Assert.That(hits.Count(o => o.Band == Band.High), Is.GreaterThanOrEqualTo(grooveHits.Count(o => o.Band == Band.High) - 2), "hats and snare crack keep flashing");
		Assert.That(hits.Count(o => o.Band == Band.Mid), Is.InRange(4, grooveHits.Count(o => o.Band == Band.Mid)),
			"snare bodies may thin out under a held voice but stay bounded: " + HitTimes(hits.Where(o => o.Band == Band.Mid)));
		Assert.That(hits.Count(o => o.Band == Band.Mid), Is.LessThanOrEqualTo(raw.Count(o => o.Band == Band.Mid)));
		Assert.That(grooveRaw.Count(o => o.Band == Band.Mid), Is.EqualTo(grooveHits.Count(o => o.Band == Band.Mid)), "groove alone keeps every snare hit");
	}

	[Test]
	public void A_decaying_tonal_hit_is_confirmed_after_the_lookahead_and_flagged_delayed()
	{
		var samples = Drums.Render(4.4, track => { for (var i = 0; i < 6; i++) track.Pluck(0.4 + i * 0.6, 440 + 40 * (i % 3)); });
		var (raw, hits) = RunHits(samples);
		Assert.That(raw.Count(o => o.Band == Band.Mid), Is.GreaterThanOrEqualTo(4), Times(raw));
		Assert.That(hits.Count(o => o.Band == Band.Mid), Is.GreaterThanOrEqualTo(1), "a short tonal pluck decays and is confirmed");
		Assert.That(hits.Where(o => o.Band == Band.Mid).All(o => o.Delayed), Is.True, "tonal hits are never immediate: " + HitTimes(hits));
	}
}
