using MusicPumpCard.Audio;
using NUnit.Framework;

namespace MusicPumpCard.Tests;

[TestFixture]
public sealed class TempoTrackerTests
{
	private const double Hop = 1024.0 / 48000;
	private const double First = 0.3;

	private static TempoTracker Feed(double bpm, double seconds, double accent = 1.0, double noise = 0, bool random = false, double shift = 0)
	{
		var tracker = new TempoTracker();
		FeedInto(tracker, bpm, seconds, accent, noise, random, shift);
		return tracker;
	}

	private static void FeedInto(TempoTracker tracker, double bpm, double seconds, double accent = 1.0, double noise = 0, bool random = false, double shift = 0, double start = 0)
	{
		var shuffler = new Random(11);
		var period = 60 / bpm;
		for (var t = start; t < start + seconds; t += Hop)
		{
			float value;
			if (random) value = shuffler.NextSingle();
			else
			{
				// Flux-shaped bumps at each click; odd clicks scale by accent so strong-weak patterns stay ambiguous.
				var bump = 0.0;
				var nearest = (long)Math.Floor((t - First) / period + 0.5);
				for (var d = -1L; d <= 0; d++)
				{
					var index = nearest + d;
					var center = First + index * period + shift;
					if (center < 0) continue;
					var distance = (t - center) / 0.014;
					bump += (index % 2 == 0 ? 0.35 : 0.35 * accent) * Math.Exp(-0.5 * distance * distance);
				}
				value = (float)(bump + noise * shuffler.NextSingle());
			}
			tracker.AddEnvelope(t, value);
			tracker.MaybeUpdate(t);
		}
	}

	private static List<double> FiredBeats(TempoTracker tracker, double from, double to)
	{
		var fired = new List<double>();
		var last = from;
		for (var t = from; t <= to; t += Hop)
		{
			if (tracker.ConsumeBeat(last, t)) fired.Add(t);
			last = t;
		}
		return fired;
	}

	[TestCase(120.0)]
	[TestCase(90.0)]
	[TestCase(174.0)]
	[TestCase(75.0)]
	[TestCase(150.0)]
	public void Locks_to_a_steady_click_track_within_a_bpm(double bpm)
	{
		var tracker = Feed(bpm, 10);
		Assert.That(tracker.Locked, Is.True, $"confidence {tracker.Confidence:F2}");
		Assert.That(tracker.Bpm, Is.EqualTo(bpm).Within(1.5));
		Assert.That(tracker.Confidence, Is.GreaterThan(1.6));
	}

	[Test]
	public void Strong_weak_accent_keeps_the_faster_metre()
	{
		var tracker = Feed(120, 10, accent: 0.45, noise: 0.02);
		Assert.That(tracker.Locked, Is.True);
		Assert.That(tracker.Bpm, Is.EqualTo(120).Within(1.5), "alternating accents must not be read as 60 BPM");
	}

	[Test]
	public void Silence_and_random_flux_never_lock()
	{
		var silence = new TempoTracker();
		for (var t = 0.0; t < 12; t += Hop) { silence.AddEnvelope(t, 0); silence.MaybeUpdate(t); }
		Assert.That(silence.Locked, Is.False);
		var random = Feed(120, 12, random: true);
		Assert.That(random.Locked, Is.False);
	}

	[Test]
	public void Predicted_beats_fire_on_the_click_grid()
	{
		var tracker = Feed(120, 9);
		Assert.That(tracker.Locked, Is.True);
		var beats = FiredBeats(tracker, 9.0, 11.8);
		Assert.That(beats, Has.Count.EqualTo(5));
		foreach (var beat in beats)
		{
			var nearest = First + Math.Round((beat - First) / 0.5) * 0.5;
			Assert.That(Math.Abs(beat - nearest), Is.LessThanOrEqualTo(Hop + 0.02), $"beat at {beat:F3}s");
		}
	}

	[Test]
	public void Nudges_pull_the_grid_toward_late_hits()
	{
		var tracker = Feed(120, 9);
		Assert.That(tracker.Locked, Is.True);
		for (var k = 18; k < 40; k++) tracker.Nudge(First + k * 0.5 + 0.06);
		var beats = FiredBeats(tracker, 20.0, 23.0);
		Assert.That(beats, Is.Not.Empty);
		foreach (var beat in beats)
		{
			var lateClick = First + Math.Round((beat - 0.06 - First) / 0.5) * 0.5 + 0.06;
			Assert.That(beat - lateClick, Is.InRange(-0.03, 0.05), $"beat at {beat:F3}s should follow the late hits");
		}
	}

	[Test]
	public void Add_resets_the_grid_when_stream_time_goes_backwards()
	{
		var tracker = Feed(120, 9);
		Assert.That(tracker.Locked, Is.True);
		tracker.AddEnvelope(0.1, 0.3f);
		Assert.That(tracker.Locked, Is.False);
		Assert.That(tracker.Bpm, Is.Zero);
	}

	[Test]
	public void Grid_beats_alternate_between_odd_and_even_slots()
	{
		var tracker = Feed(120, 9);
		Assert.That(tracker.Locked, Is.True);
		var fired = new List<BeatSlot>();
		var last = 9.0;
		for (var t = 9.0; t <= 12.2; t += Hop)
		{
			if (tracker.ConsumeBeat(last, t, out var slot)) fired.Add(slot);
			last = t;
		}
		Assert.That(fired, Has.Count.EqualTo(6));
		for (var i = 1; i < fired.Count; i++)
			Assert.That(fired[i], Is.Not.EqualTo(fired[i - 1]), "consecutive grid beats must alternate between odd and even slots");
	}

	[Test]
	public void Kick_and_snare_accents_override_an_off_beat_flux_phase()
	{
		// The flux envelope bumps on the off-beats (as a bright hi-hat pattern would make it) while the
		// recorded kick/snare accents sit on the beat: the grid must follow the accents.
		var tracker = new TempoTracker();
		const double beat = 0.5, first = 0.3;
		var nextAccent = 0;
		for (var t = 0.0; t < 9.0; t += Hop)
		{
			while (first + nextAccent * beat <= t) { tracker.AddAccent(first + nextAccent * beat, 1f); nextAccent++; }
			var center = first + beat * 0.5 + Math.Round((t - first - beat * 0.5) / beat) * beat;
			var u = (t - center) / 0.014;
			tracker.AddEnvelope(t, (float)(0.35 * Math.Exp(-0.5 * u * u)));
			tracker.MaybeUpdate(t);
		}
		Assert.That(tracker.Locked, Is.True, $"confidence {tracker.Confidence:F2}");
		Assert.That(tracker.Bpm, Is.EqualTo(120).Within(1.5));
		var beats = FiredBeats(tracker, 9.0, 11.5);
		Assert.That(beats, Is.Not.Empty);
		foreach (var fired in beats)
		{
			var nearest = first + Math.Round((fired - first) / beat) * beat;
			Assert.That(Math.Abs(fired - nearest), Is.LessThanOrEqualTo(0.06), $"beat at {fired:F3}s should follow the accents, not the off-beat flux");
		}
	}

	[Test]
	public void A_remembered_tempo_locks_on_the_first_agreeing_update_after_a_pause()
	{
		var warm = Feed(120, 9);
		Assert.That(warm.Locked, Is.True);
		warm.Reset();
		Assert.That(warm.Locked, Is.False);
		FeedInto(warm, 120, 2.1);
		Assert.That(warm.Locked, Is.True, "after a pause the remembered tempo locks on the first search update");
		Assert.That(warm.Bpm, Is.EqualTo(120).Within(1.5));
		var cold = new TempoTracker();
		FeedInto(cold, 120, 2.1);
		Assert.That(cold.Locked, Is.False, "a cold tracker still needs two agreeing updates");
		FeedInto(cold, 120, 0.7, start: 2.1);
		Assert.That(cold.Locked, Is.True, "a second agreeing update locks the cold tracker");
	}
}
