using MacroDeck.Ui.Runtime;
using MusicPumpCard.Audio;
using Serilog;

namespace MusicPumpCard;

/// <summary>
/// Joins audio capture, beat detection and frame pacing. Audio callbacks only feed the detector under a short
/// lock; a render loop at roughly 30 frames per second turns pending onsets and the predicted beat grid into
/// decaying envelope levels and publishes a snapshot when (and only when) the visible result changed.
/// Two envelope sets are kept: percussive hits (held vocal notes removed from the mid and high bands) and raw
/// onsets, so each card can choose with its own option which set it shows.
/// </summary>
internal sealed class PulseEngine(UiState<PulseSnapshot> feed, Func<IAudioSource> createSource, TimeProvider clock, ILogger logger)
	: IAsyncDisposable
{
	private const int FrameMilliseconds = 33;
	private const double SoundFloor = 0.0018;
	private const double SilenceSeconds = 1.5;
	private const double BandDecayMilliseconds = 140;
	private const double BeatDecayMilliseconds = 110;
	private const float OnsetFloor = 0.35f;
	private const float AccentOnset = 0.35f;
	private const float StrongOnset = 0.5f;

	private readonly CancellationTokenSource _stop = new();
	private readonly object _gate = new();
	private readonly float[] _pendingHits = new float[3], _pendingRaw = new float[3];
	private IAudioSource? _source;
	private BeatDetector? _detector;
	private TempoTracker? _tracker;
	private Task _render = Task.CompletedTask;
	private DateTimeOffset _lastSoundAt = DateTimeOffset.MinValue;
	private double _streamSeconds, _checkedSeconds;
	private float _kick, _snare, _hat, _beat, _oddBeat, _evenBeat, _allKick, _allSnare, _allHat;
	private AudioFault? _fault;
	private bool _silent = true, _started, _locked;

	internal void Start()
	{
		lock (_gate)
		{
			if (_started) return;
			_started = true;
			try
			{
				var source = createSource();
				source.Audio += OnAudio;
				source.Fault += OnFault;
				_source = source;
				source.Start();
			}
			catch (Exception ex) when (ex is not OutOfMemoryException)
			{
				_fault = AudioFault.Unavailable;
				logger.Warning("Audio capture could not start ({Category})", ex.GetType().Name);
			}
			_render = RenderAsync(_stop.Token);
		}
	}

	private void OnAudio(float[] buffer, int count, int sampleRate)
	{
		if (count <= 0) return;
		lock (_gate)
		{
			if (_stop.IsCancellationRequested) return;
			if (_detector == null || _detector.SampleRate != sampleRate)
			{
				_detector = new BeatDetector(sampleRate, OnHop, OnRawOnset, null, OnHit);
				// The tracker outlives pauses so its sticky tempo lets the grid relock on the first agreeing update.
				_tracker ??= new TempoTracker();
				_streamSeconds = 0;
				_checkedSeconds = 0;
			}
			if (Loud(buffer, count)) _lastSoundAt = clock.GetUtcNow();
			if (_fault != null)
			{
				_fault = null;
				logger.Information("Audio capture resumed");
			}
			_detector.Process(buffer.AsSpan(0, count));
		}
	}

	private static bool Loud(float[] buffer, int count)
	{
		var squares = 0.0;
		for (var i = 0; i < count; i++) squares += buffer[i] * buffer[i];
		return Math.Sqrt(squares / count) >= SoundFloor;
	}

	private void OnHop(double timeSeconds, float flux)
	{
		_streamSeconds = timeSeconds;
		if (_tracker == null) return;
		_tracker.AddEnvelope(timeSeconds, flux);
		_tracker.MaybeUpdate(timeSeconds);
	}

	private void OnRawOnset(Onset onset)
	{
		var index = (int)onset.Band;
		if (onset.Strength > _pendingRaw[index]) _pendingRaw[index] = onset.Strength;
	}

	private void OnHit(Onset onset)
	{
		var index = (int)onset.Band;
		if (onset.Strength > _pendingHits[index]) _pendingHits[index] = onset.Strength;
		// Delayed confirmations arrive about 120 ms late; only immediate kick and snare hits may phase the
		// tempo grid. Hi-hats never vote on the beat phase, so a bright hat pattern cannot flip the grid.
		if (onset.Delayed || _tracker == null || onset.Band == Band.High) return;
		if (onset.Strength >= AccentOnset) _tracker.AddAccent(onset.TimeSeconds, onset.Strength);
		if (onset.Strength >= StrongOnset && _tracker.Locked) _tracker.Nudge(onset.TimeSeconds);
	}

	private void OnFault(AudioFault fault)
	{
		lock (_gate)
		{
			if (_fault != fault) logger.Warning("Audio capture unavailable ({Category})", fault);
			_fault = fault;
			_detector = null;
			_tracker?.Reset();
			_streamSeconds = 0;
			_checkedSeconds = 0;
		}
	}

	private async Task RenderAsync(CancellationToken token)
	{
		try
		{
			var last = clock.GetTimestamp();
			while (!token.IsCancellationRequested)
			{
				await Task.Delay(TimeSpan.FromMilliseconds(FrameMilliseconds), clock, token).ConfigureAwait(false);
				var now = clock.GetTimestamp();
				var elapsed = clock.GetElapsedTime(last, now);
				last = now;
				Publish(elapsed);
			}
		}
		catch (OperationCanceledException) when (token.IsCancellationRequested) { }
	}

	private void Publish(TimeSpan elapsed)
	{
		PulseSnapshot next;
		lock (_gate)
		{
			var milliseconds = Math.Max(0, elapsed.TotalMilliseconds);
			var bandDecay = (float)Math.Exp(-milliseconds / BandDecayMilliseconds);
			var beatDecay = (float)Math.Exp(-milliseconds / BeatDecayMilliseconds);
			_kick = MathF.Max(_kick * bandDecay, Level(_pendingHits[0]));
			_snare = MathF.Max(_snare * bandDecay, Level(_pendingHits[1]));
			_hat = MathF.Max(_hat * bandDecay, Level(_pendingHits[2]));
			_allKick = MathF.Max(_allKick * bandDecay, Level(_pendingRaw[0]));
			_allSnare = MathF.Max(_allSnare * bandDecay, Level(_pendingRaw[1]));
			_allHat = MathF.Max(_allHat * bandDecay, Level(_pendingRaw[2]));
			_beat *= beatDecay;
			_oddBeat *= beatDecay;
			_evenBeat *= beatDecay;
			Array.Clear(_pendingHits);
			Array.Clear(_pendingRaw);

			var silent = _fault == null && clock.GetUtcNow() - _lastSoundAt > TimeSpan.FromSeconds(SilenceSeconds);
			if (silent && !_silent)
			{
				_detector = null;
				_tracker?.Reset();
				_streamSeconds = 0;
				_checkedSeconds = 0;
				Array.Clear(_pendingHits);
				Array.Clear(_pendingRaw);
				_kick = 0f;
				_snare = 0f;
				_hat = 0f;
				_allKick = 0f;
				_allSnare = 0f;
				_allHat = 0f;
				_beat = 0f;
				_oddBeat = 0f;
				_evenBeat = 0f;
			}
			_silent = silent;

			var status = _fault switch
			{
				AudioFault.NoDevice => PulseStatus.NoDevice,
				AudioFault.Unavailable => PulseStatus.Unavailable,
				_ => silent ? PulseStatus.Waiting : _tracker is { Locked: true } ? PulseStatus.Locked : PulseStatus.Listening
			};
			var locked = status == PulseStatus.Locked;
			if (locked && _tracker != null)
			{
				if (_tracker.ConsumeBeat(_checkedSeconds, _streamSeconds, out var slot))
				{
					_beat = 1f;
					if (slot == BeatSlot.Odd) _oddBeat = 1f;
					else _evenBeat = 1f;
				}
			}
			_checkedSeconds = _streamSeconds;
			if (locked != _locked)
			{
				_locked = locked;
				if (locked) logger.Information("Beat grid locked at {Bpm} BPM", Math.Round(_tracker!.Bpm, 1));
			}

			next = new PulseSnapshot(Round(_kick), Round(_snare), Round(_hat), Round(_beat),
				locked && _tracker != null ? Math.Round(_tracker.Bpm, 1) : 0, status,
				Round(_allKick), Round(_allSnare), Round(_allHat), Round(_oddBeat), Round(_evenBeat));
		}
		if (!next.Equals(feed.Peek())) feed.Value = next;
	}

	private static float Level(float pending) => pending > 0 ? OnsetFloor + (1f - OnsetFloor) * pending : 0f;

	private static float Round(float value) => MathF.Round(Math.Clamp(value, 0f, 1f), 2);

	public async ValueTask DisposeAsync()
	{
		IAudioSource? source;
		Task render;
		lock (_gate)
		{
			source = _source;
			_source = null;
			render = _render;
		}
		await _stop.CancelAsync().ConfigureAwait(false);
		try { await render.ConfigureAwait(false); }
		catch (OperationCanceledException) { }
		if (source != null)
		{
			source.Audio -= OnAudio;
			source.Fault -= OnFault;
			try { source.Dispose(); }
			catch (Exception ex) when (ex is not OutOfMemoryException)
			{
				logger.Warning("Audio capture could not be released ({Category})", ex.GetType().Name);
			}
		}
		_stop.Dispose();
	}
}
