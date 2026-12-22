namespace MusicPumpCard.Audio;

internal enum Band
{
	Low = 0,
	Mid = 1,
	High = 2
}

/// <summary>
/// One detected onset: which band, how strong (0..1) and the frame-center time in stream seconds.
/// <c>Delayed</c> marks a hit that was confirmed after the look-ahead window, so its time lies in the past.
/// </summary>
internal readonly record struct Onset(Band Band, float Strength, double TimeSeconds, bool Delayed = false);

internal sealed record BeatDetectorSettings
{
	internal double WindowSeconds { get; init; } = 0.085;
	internal double LowMinHz { get; init; } = 30;
	internal double LowMaxHz { get; init; } = 150;
	internal double MidMinHz { get; init; } = 250;
	internal double MidMaxHz { get; init; } = 2000;
	internal double HighMinHz { get; init; } = 3000;
	internal double HighMaxHz { get; init; } = 6000;
	/// <summary>Onset threshold in standard deviations above the adaptive mean flux.</summary>
	internal double Threshold { get; init; } = 1.0;
	internal double AdaptiveSeconds { get; init; } = 1.4;
	internal double LowRefractorySeconds { get; init; } = 0.12;
	internal double MidRefractorySeconds { get; init; } = 0.095;
	internal double HighRefractorySeconds { get; init; } = 0.075;
	/// <summary>Gain applied to bin magnitudes before log compression; raises quiet detail without clipping loud detail.</summary>
	internal double LogGain { get; init; } = 200;
	/// <summary>Absolute floor of the relative flux so silence and dither never count as an onset.</summary>
	internal double MinFlux { get; init; } = 0.008;
	/// <summary>
	/// A band reports onsets only while it carries at least this share of the frame's total spectral energy.
	/// Without it a broadband snare burst, which has a little energy everywhere, would also read as a kick.
	/// </summary>
	internal double LowMinShare { get; init; } = 0.3;
	internal double MidMinShare { get; init; } = 0.02;
	internal double HighMinShare { get; init; } = 0.00003;
	/// <summary>The mid band only fires when it carries most of the onset, so hi-hats and kick clicks do not light it.</summary>
	internal double MidFluxRatio { get; init; } = 0.45;
	/// <summary>A band fires only when its energy jumps above its recent running mean; a held note or a note release does not.</summary>
	internal double EnergyRise { get; init; } = 1.5;
	internal double EnergyTauSeconds { get; init; } = 0.04;
	/// <summary>Energy jump in one hop that marks a percussive attack when the spectrum is also noise-like.</summary>
	internal double SteepJump { get; init; } = 4;
	/// <summary>
	/// Spectral flatness (0..1) needed for an immediate hit. Noise bursts sit near 0.8; a vowel onset frame
	/// reaches only 0.3-0.45 because its envelope splatter is transient, so the threshold stays above that.
	/// </summary>
	internal double FlatMin { get; init; } = 0.6;
	/// <summary>How long a tonal or gentle candidate waits for the decay test before it is accepted as a hit.</summary>
	internal double LookaheadSeconds { get; init; } = 0.12;
	/// <summary>
	/// A pending candidate is confirmed when band energy fell back close to the level it had before the onset:
	/// above the pre-onset baseline by at most this fraction of the rise. A held tone never falls back.
	/// </summary>
	internal double DecayResidual { get; init; } = 0.4;
	/// <summary>Energy held at this fraction of the recent peak for SustainSeconds marks a sustained note.</summary>
	internal double SustainSeconds { get; init; } = 0.12;
	internal double SustainFraction { get; init; } = 0.5;
	/// <summary>Falling below this fraction of the peak ends the sustained state.</summary>
	internal double SustainRelease { get; init; } = 0.35;
	/// <summary>During a sustained note only candidates this strong and this sharp may schedule a decay test.</summary>
	internal double StrongHit { get; init; } = 0.8;
	internal double SustainJump { get; init; } = 1.5;
	/// <summary>Band energy below this floor is silence or dither and never counts as a held note.</summary>
	internal double SustainFloor { get; init; } = 1e-5;
}

/// <summary>
/// Streaming three-band onset detector. Feed it contiguous mono samples at the capture rate; it frames the
/// stream, computes positive relative spectral flux per band and reports two onset streams:
/// <c>onOnset</c> gets every raw onset (all bands, used by cards that do not suppress vocals) and <c>onHit</c>
/// gets percussive hits only, where mid/high candidates must either be steep and noise-like (immediate) or
/// decay quickly after a short look-ahead (delayed). Held tones such as sung notes never reach <c>onHit</c>.
/// </summary>
internal sealed class BeatDetector
{
	private readonly BeatDetectorSettings _settings;
	private readonly int _rate, _window, _hop, _half, _bins, _mask;
	private readonly double _hopSeconds;
	private readonly Fft _fft;
	private readonly float[] _ring, _frame, _magnitudes, _previous, _hann;
	private readonly OnsetTrack[] _tracks;
	private readonly Action<double, float>? _onHop;
	private readonly Action<Onset>? _onOnset;
	private readonly Action<Onset>? _onHit;
	private long _seen, _lastAnalysis;
	private int _ringPosition;
	private bool _primed;

	internal BeatDetector(int sampleRate, Action<double, float>? onHop = null, Action<Onset>? onOnset = null,
		BeatDetectorSettings? settings = null, Action<Onset>? onHit = null)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, 8000);
		_settings = settings ?? new BeatDetectorSettings();
		_rate = sampleRate;
		_window = CalculateWindow(sampleRate, _settings.WindowSeconds);
		_hop = Math.Max(1, _window / 4);
		_hopSeconds = (double)_hop / sampleRate;
		_half = _window / 2;
		_bins = _window / 2 + 1;
		_mask = _window - 1;
		_fft = new Fft(_window);
		_hann = new float[_window];
		for (var i = 0; i < _window; i++) _hann[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / _window));
		_ring = new float[_window];
		_frame = new float[_window];
		_magnitudes = new float[_bins];
		_previous = new float[_bins];
		_onHop = onHop;
		_onOnset = onOnset;
		_onHit = onHit;
		var binHz = (double)sampleRate / _window;
		var history = Math.Max(8, (int)Math.Round(_settings.AdaptiveSeconds * sampleRate / _hop));
		var alpha = _hopSeconds / (_settings.EnergyTauSeconds + _hopSeconds);
		_tracks =
		[
			new(Band.Low, Bins(binHz, _settings.LowMinHz, _settings.LowMaxHz), _settings, history, alpha, _hopSeconds, _settings.LowMinShare, 0, 1f, false),
			new(Band.Mid, Bins(binHz, _settings.MidMinHz, _settings.MidMaxHz), _settings, history, alpha, _hopSeconds, _settings.MidMinShare, _settings.MidFluxRatio, 1f, true),
			new(Band.High, Bins(binHz, _settings.HighMinHz, _settings.HighMaxHz), _settings, history, alpha, _hopSeconds, _settings.HighMinShare, 0, 0.8f, true)
		];
	}

	internal int SampleRate => _rate;
	internal int WindowSize => _window;
	internal int HopSize => _hop;

	/// <summary>Appends mono samples at the capture rate and analyzes every completed hop.</summary>
	internal void Process(ReadOnlySpan<float> samples)
	{
		foreach (var sample in samples)
		{
			_ring[_ringPosition] = sample;
			_ringPosition = (_ringPosition + 1) & _mask;
			_seen++;
			if (_seen >= _window && (_lastAnalysis == 0 || _seen - _lastAnalysis >= _hop)) Analyze();
		}
	}

	private void Analyze()
	{
		_lastAnalysis = _seen;
		for (var i = 0; i < _window; i++) _frame[i] = _ring[(_ringPosition + i) & _mask] * _hann[i];
		_fft.Magnitudes(_frame, _magnitudes);
		var scale = 4f / _window;
		for (var k = 0; k < _bins; k++) _magnitudes[k] *= scale;

		var totalEnergy = 0f;
		for (var k = 1; k < _bins; k++) totalEnergy += _magnitudes[k] * _magnitudes[k];

		Span<float> bandFlux = stackalloc float[_tracks.Length];
		Span<float> bandEnergy = stackalloc float[_tracks.Length];
		Span<float> bandFlatness = stackalloc float[_tracks.Length];
		for (var t = 0; t < _tracks.Length; t++)
		{
			var track = _tracks[t];
			var flux = 0f;
			var energy = 0f;
			var magnitudeSum = 0f;
			var logSum = 0f;
			for (var k = track.FirstBin; k <= track.LastBin; k++)
			{
				var magnitude = _magnitudes[k];
				energy += magnitude * magnitude;
				magnitudeSum += magnitude;
				logSum += MathF.Log(magnitude + 1e-9f);
				var value = MathF.Log(1f + (float)_settings.LogGain * magnitude);
				var delta = value - _previous[k];
				if (_primed && delta > 0) flux += delta / (1f + value);
				_previous[k] = value;
			}
			var count = track.BinCount;
			bandFlux[t] = _primed ? flux / count : 0f;
			bandEnergy[t] = energy;
			// Geometric over arithmetic mean: near zero for vowels and pitched notes, around 0.4-0.6 for noise bursts.
			bandFlatness[t] = magnitudeSum > 1e-12f ? MathF.Exp(logSum / count) / (magnitudeSum / count) : 0f;
		}
		_primed = true;

		var time = (_seen - _half) / (double)_rate;
		var fullFlux = 0f;
		for (var t = 0; t < _tracks.Length; t++)
		{
			var track = _tracks[t];
			var share = totalEnergy > 0 ? bandEnergy[t] / totalEnergy : 0f;
			var other = 0f;
			for (var o = 0; o < _tracks.Length; o++)
				if (o != t && bandFlux[o] > other) other = bandFlux[o];
			fullFlux += bandFlux[t] * track.Weight;
			var decision = track.Decide(bandFlux[t], share, bandEnergy[t], bandFlatness[t], other, time);
			if (decision.Raw) _onOnset?.Invoke(new Onset(track.Band, decision.Strength, time));
			if (decision.Immediate) _onHit?.Invoke(new Onset(track.Band, decision.Strength, time));
			if (decision.Delayed) _onHit?.Invoke(new Onset(track.Band, decision.DelayedStrength, decision.DelayedTime, true));
		}
		_onHop?.Invoke(time, fullFlux);
	}

	private (int First, int Last) Bins(double binHz, double minHz, double maxHz)
	{
		var first = Math.Clamp((int)Math.Ceiling(minHz / binHz), 1, _bins - 1);
		var last = Math.Clamp((int)Math.Floor(maxHz / binHz), first, _bins - 1);
		return (first, last);
	}

	private static int CalculateWindow(int sampleRate, double seconds)
	{
		var target = sampleRate * seconds;
		var size = 256;
		while (size < target) size <<= 1;
		return size;
	}

	internal readonly record struct HitDecision(bool Raw, float Strength, bool Immediate, bool Delayed, double DelayedTime, float DelayedStrength);

	private sealed class OnsetTrack
	{
		private readonly Band _band;
		private readonly (int First, int Last) _bins;
		private readonly BeatDetectorSettings _settings;
		private readonly float[] _history;
		private readonly double _alpha, _minShare, _fluxRatio, _hopSeconds;
		private readonly float _peakDecay;
		private readonly float _weight;
		private readonly bool _classify;
		private int _count, _next;
		private double _lastOnset = double.NegativeInfinity;
		private float _slowEnergy, _lastEnergy, _peakEnergy;
		private double _sustainTime;
		private bool _pending;
		private double _pendingTime, _pendingLeft;
		private float _pendingStrength, _pendingEnergy, _pendingBaseline, _pendingPeak;

		internal OnsetTrack(Band band, (int First, int Last) bins, BeatDetectorSettings settings, int historyLength,
			double alpha, double hopSeconds, double minShare, double fluxRatio, float weight, bool classify)
		{
			_band = band;
			_bins = bins;
			_settings = settings;
			_history = new float[historyLength];
			_alpha = alpha;
			_hopSeconds = hopSeconds;
			_peakDecay = (float)Math.Pow(0.5, hopSeconds / 0.25);
			_minShare = minShare;
			_fluxRatio = fluxRatio;
			_weight = weight;
			_classify = classify;
		}

		internal Band Band => _band;
		internal int FirstBin => _bins.First;
		internal int LastBin => _bins.Last;
		internal int BinCount => _bins.Last - _bins.First + 1;
		internal float Weight => _weight;

		internal HitDecision Decide(float flux, float share, float energy, float flatness, float otherFlux, double time)
		{
			// Thresholds live in log space so that one loud snare does not hide the quiet hi-hats around it.
			var compressed = MathF.Log(MathF.Max(flux, 1e-5f));
			double sum = 0, sumSquares = 0;
			for (var i = 0; i < _count; i++)
			{
				double value = _history[i];
				sum += value;
				sumSquares += value * value;
			}
			var mean = _count == 0 ? 0 : sum / _count;
			var deviation = _count == 0 ? 0 : Math.Sqrt(Math.Max(0, sumSquares / _count - mean * mean));
			var settled = _count >= 8;
			_history[_next] = compressed;
			_next = (_next + 1) % _history.Length;
			if (_count < _history.Length) _count++;
			var slow = _slowEnergy;
			_slowEnergy = (float)(slow + (energy - slow) * _alpha);

			var raw = false;
			var strength = 0f;
			if (settled && flux >= _settings.MinFlux && share >= _minShare && flux >= _fluxRatio * otherFlux
				&& energy >= _settings.EnergyRise * slow && compressed > mean + _settings.Threshold * deviation
				&& time - _lastOnset >= Refractory)
			{
				var z = (compressed - mean) / Math.Max(deviation, 1e-6);
				strength = (float)Math.Clamp(0.35 + 0.65 * (z - _settings.Threshold) / (2 * _settings.Threshold), 0, 1);
				_lastOnset = time;
				raw = true;
			}

			if (!_classify)
			{
				_lastEnergy = energy;
				return raw ? new HitDecision(true, strength, true, false, 0, 0f) : default;
			}

			// Sustained-note tracking: energy that stays near the recent peak for a while means a held tone.
			_peakEnergy = MathF.Max(energy, _peakEnergy * _peakDecay);
			if (energy < _settings.SustainFloor || energy < _settings.SustainRelease * _peakEnergy)
			{
				_peakEnergy = energy;
				_sustainTime = 0;
			}
			else if (energy >= _settings.SustainFraction * _peakEnergy)
			{
				_sustainTime += _hopSeconds;
			}
			var sustaining = _sustainTime >= _settings.SustainSeconds;

			var delayed = false;
			double delayedTime = 0;
			var delayedStrength = 0f;
			if (_pending)
			{
				_pendingLeft -= _hopSeconds;
				if (energy > _pendingPeak) _pendingPeak = energy;
				if (_pendingLeft <= 0)
				{
					var rise = MathF.Max(_pendingPeak - _pendingBaseline, 1e-9f);
					if (energy - _pendingBaseline <= _settings.DecayResidual * rise)
					{
						delayed = true;
						delayedTime = _pendingTime;
						delayedStrength = _pendingStrength;
					}
					_pending = false;
				}
			}

			var immediate = false;
			if (raw)
			{
				var jump = energy / MathF.Max(_lastEnergy, 1e-9f);
				if (jump >= _settings.SteepJump && flatness >= _settings.FlatMin)
				{
					immediate = true;
				}
				else if (!_pending && (!sustaining || (strength >= _settings.StrongHit && jump >= _settings.SustainJump)))
				{
					_pending = true;
					_pendingTime = time;
					_pendingStrength = strength;
					_pendingEnergy = energy;
					_pendingPeak = energy;
					_pendingBaseline = _lastEnergy;
					_pendingLeft = _settings.LookaheadSeconds;
				}
			}
			_lastEnergy = energy;
			return new HitDecision(raw, strength, immediate, delayed, delayedTime, delayedStrength);
		}

		private double Refractory => _band switch
		{
			Band.Low => _settings.LowRefractorySeconds,
			Band.Mid => _settings.MidRefractorySeconds,
			_ => _settings.HighRefractorySeconds
		};
	}
}
