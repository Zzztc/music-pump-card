using MacroDeck.Plugin.Testing;
using MacroDeck.Plugin.Testing.Fakes;
using MacroDeck.Ui.Runtime;
using MusicPumpCard.Audio;
using NUnit.Framework;
using Serilog;

namespace MusicPumpCard.Tests;

[TestFixture]
public sealed class EngineTests
{
	private static readonly DateTimeOffset Epoch = new(2026, 1, 8, 12, 0, 0, TimeSpan.Zero);

	private static float[] KickTrack(double seconds = 10) => Drums.Render(seconds, track =>
	{
		for (var i = 0; i * 0.5 + 0.4 < seconds - 0.2; i++) track.Kick(0.4 + i * 0.5);
	});

	[Test]
	public async Task Engine_listens_locks_around_120_and_returns_to_waiting_in_silence()
	{
		var clock = new ManualTimeProvider(Epoch);
		var source = new FakeSource();
		var feed = new UiState<PulseSnapshot>(PulseSnapshot.Waiting);
		await using var engine = new PulseEngine(feed, () => source, clock, Log.Logger);
		engine.Start();
		Assert.That(source.Started, Is.True);
		await EngineDriver.SettleAsync(clock);
		Assert.That(feed.Peek().Status, Is.EqualTo(PulseStatus.Waiting));

		var statuses = new List<PulseStatus>();
		var peakKick = 0f;
		var peakBeat = 0f;
		await EngineDriver.PlayAsync(source, clock, KickTrack(), () =>
		{
			var snapshot = feed.Peek();
			if (statuses.Count == 0 || statuses[^1] != snapshot.Status) statuses.Add(snapshot.Status);
			peakKick = Math.Max(peakKick, snapshot.Kick);
			peakBeat = Math.Max(peakBeat, snapshot.Beat);
			return Task.CompletedTask;
		});
		await Wait.UntilAsync(() => feed.Peek().Status == PulseStatus.Locked, because: "a steady kick track must lock the beat grid");
		var locked = feed.Peek();
		Assert.That(statuses, Does.Contain(PulseStatus.Listening));
		Assert.That(locked.Bpm, Is.EqualTo(120).Within(1.5));
		Assert.That(peakKick, Is.GreaterThan(0.4f));
		Assert.That(peakBeat, Is.GreaterThan(0.4f), "the predicted beat grid must fire between detected kicks");
		Assert.That(locked.Kick, Is.InRange(0f, 1f));

		// No audio for longer than the silence window: unlock, decay and report waiting again.
		clock.Advance(TimeSpan.FromSeconds(2));
		await Wait.UntilAsync(() => feed.Peek().Status == PulseStatus.Waiting, because: "silence longer than 1.5 s must drop back to waiting");
		var waiting = feed.Peek();
		Assert.That(waiting.Bpm, Is.Zero);
		Assert.That(waiting.Kick, Is.LessThanOrEqualTo(0.02f));
		Assert.That(waiting.Beat, Is.LessThanOrEqualTo(0.02f));

		// Audio resumes: the engine must listen again without a restart.
		await EngineDriver.PlayAsync(source, clock, KickTrack(4));
		await Wait.UntilAsync(() => feed.Peek().Status is PulseStatus.Listening or PulseStatus.Locked, because: "resumed audio must be picked up again");
	}

	[Test]
	public async Task Faults_replace_the_status_and_recover_on_the_next_packet()
	{
		var clock = new ManualTimeProvider(Epoch);
		var source = new FakeSource();
		var feed = new UiState<PulseSnapshot>(PulseSnapshot.Waiting);
		await using var engine = new PulseEngine(feed, () => source, clock, Log.Logger);
		engine.Start();
		await EngineDriver.SettleAsync(clock);
		source.Fail(AudioFault.NoDevice);
		await EngineDriver.SettleAsync(clock);
		Assert.That(feed.Peek().Status, Is.EqualTo(PulseStatus.NoDevice), "a missing output device must be visible on the card");
		source.Fail(AudioFault.Unavailable);
		await EngineDriver.SettleAsync(clock);
		Assert.That(feed.Peek().Status, Is.EqualTo(PulseStatus.Unavailable), "an unreadable capture must be visible on the card");
		source.Emit(new float[960], 0, 960);
		await EngineDriver.SettleAsync(clock, 10);
		Assert.That(feed.Peek().Status, Is.EqualTo(PulseStatus.Waiting), "silent packets after a fault mean capture works again and nothing is playing");
		Assert.That(feed.Peek().Kick, Is.Zero);
	}

	[Test]
	public async Task Engine_survives_a_source_that_cannot_start_and_disposes_it()
	{
		var clock = new ManualTimeProvider(Epoch);
		var source = new FakeSource { FailOnStart = true };
		var feed = new UiState<PulseSnapshot>(PulseSnapshot.Waiting);
		await using (var engine = new PulseEngine(feed, () => source, clock, Log.Logger))
		{
			engine.Start();
			await EngineDriver.SettleAsync(clock);
			Assert.That(feed.Peek().Status, Is.EqualTo(PulseStatus.Unavailable), "a source that throws on start must be reported, not rethrown");
		}
		Assert.That(source.Disposed, Is.True, "the engine cleans up a source that threw on start");
	}

	[Test]
	public async Task Unchanged_frames_do_not_republish_the_same_snapshot()
	{
		var clock = new ManualTimeProvider(Epoch);
		var source = new FakeSource();
		var feed = new UiState<PulseSnapshot>(PulseSnapshot.Waiting);
		await using var engine = new PulseEngine(feed, () => source, clock, Log.Logger);
		engine.Start();
		await EngineDriver.SettleAsync(clock, 20);
		var idle = feed.Peek();
		Assert.That(idle, Is.EqualTo(PulseSnapshot.Waiting));
		await EngineDriver.SettleAsync(clock, 30);
		Assert.That(ReferenceEquals(feed.Peek(), idle), Is.True, "an idle engine must not publish a new snapshot");
		await EngineDriver.PlayAsync(source, clock, KickTrack(6));
		await Wait.UntilAsync(() => feed.Peek().Status == PulseStatus.Locked, because: "the kick track should lock");
		clock.Advance(TimeSpan.FromSeconds(3));
		await Wait.UntilAsync(() => feed.Peek().Status == PulseStatus.Waiting, because: "the decay must settle back to waiting");
		var settled = feed.Peek();
		await EngineDriver.SettleAsync(clock, 40);
		Assert.That(ReferenceEquals(feed.Peek(), settled), Is.True, "once waiting with zero levels the snapshot stops changing");
	}

	[Test]
	public async Task Held_vocal_notes_appear_only_in_the_raw_envelopes()
	{
		var clock = new ManualTimeProvider(Epoch);
		var source = new FakeSource();
		var feed = new UiState<PulseSnapshot>(PulseSnapshot.Waiting);
		await using var engine = new PulseEngine(feed, () => source, clock, Log.Logger);
		engine.Start();
		var samples = Drums.Render(5, track =>
		{
			track.Vowel(0.4, 1.2, 220, attack: 0.04, vibrato: 0.025);
			track.Vowel(2.0, 1.2, 262, attack: 0.008, vibrato: 0.0);
			track.Vowel(3.6, 1.1, 196, attack: 0.04, vibrato: 0.025);
		});
		var peakHit = 0f;
		var peakRaw = 0f;
		var peakHatHit = 0f;
		await EngineDriver.PlayAsync(source, clock, samples, () =>
		{
			var snapshot = feed.Peek();
			peakHit = Math.Max(peakHit, snapshot.Snare);
			peakRaw = Math.Max(peakRaw, snapshot.AllSnare);
			peakHatHit = Math.Max(peakHatHit, snapshot.Hat);
			return Task.CompletedTask;
		});
		Assert.That(peakRaw, Is.GreaterThan(0.4f), "the raw envelope must show the vowel onsets");
		Assert.That(peakHit, Is.Zero, "the percussive envelope must stay dark on held vowels");
		Assert.That(peakHatHit, Is.Zero);
	}

	[Test]
	public async Task Alternate_beat_pulses_ride_the_same_grid_as_the_full_beat_pulse()
	{
		var clock = new ManualTimeProvider(Epoch);
		var source = new FakeSource();
		var feed = new UiState<PulseSnapshot>(PulseSnapshot.Waiting);
		await using var engine = new PulseEngine(feed, () => source, clock, Log.Logger);
		engine.Start();
		var maxFull = 0f;
		var maxOdd = 0f;
		var maxEven = 0f;
		var alternateWithoutFull = 0;
		var counting = false;
		await EngineDriver.PlayAsync(source, clock, KickTrack(11), () =>
		{
			var snapshot = feed.Peek();
			if (snapshot.Status == PulseStatus.Locked) counting = true;
			if (!counting) return Task.CompletedTask;
			maxFull = Math.Max(maxFull, snapshot.Beat);
			maxOdd = Math.Max(maxOdd, snapshot.OddBeat);
			maxEven = Math.Max(maxEven, snapshot.EvenBeat);
			if (snapshot.OddBeat > snapshot.Beat + 0.02f || snapshot.EvenBeat > snapshot.Beat + 0.02f) alternateWithoutFull++;
			return Task.CompletedTask;
		});
		Assert.That(maxFull, Is.GreaterThan(0.8f), "the full beat pulse fires after lock");
		Assert.That(maxOdd, Is.GreaterThan(0.8f), "the odd-beat pulse fires once the grid locks");
		Assert.That(maxEven, Is.GreaterThan(0.8f), "the even-beat pulse fires once the grid locks");
		Assert.That(alternateWithoutFull, Is.Zero, "an alternating-beat flash always coincides with a full beat flash");
	}
}
