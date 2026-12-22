namespace MusicPumpCard.Audio;

/// <summary>Which alternating grid beat a fired beat is: odd = first, third, fifth...; even = second, fourth...</summary>
internal enum BeatSlot
{
	Odd,
	Even
}

/// <summary>
/// Estimates tempo from the full-band onset envelope by scoring harmonic combs on a fine BPM grid,
/// then maintains a predicted beat grid so the card can flash on the beat instead of after it.
/// The last accepted tempo survives a Reset as a sticky hint, so the grid relocks on the first agreeing
/// update after a pause instead of waiting for a second confirmation.
/// The phase of the grid comes from kick and snare accents when there are some, so hi-hats that dominate
/// the flux envelope cannot pull the beats onto the off-beats.
/// </summary>
internal sealed class TempoTracker
{
	private const int Capacity = 512;
	private const int CandidateCount = 281;
	private const double MinBpm = 60, MaxBpm = 200, CandidateStep = 0.5;
	private const double UpdateSeconds = 0.5, WindowSeconds = 6.0, WarmupSeconds = 1.8;
	private const double MinEnergy = 0.4, MinConfidence = 1.6, MinPurity = 0.4, SwitchTolerance = 0.035, PriorOctaves = 0.85;

	private readonly double[] _times = new double[Capacity];
	private readonly float[] _values = new float[Capacity];
	private const int AccentCapacity = 128;
	private const double AccentWindowSeconds = 4.0, AccentMinConcentration = 0.3, AccentMinWeight = 1.0;
	private readonly double[] _scores = new double[CandidateCount];
	private readonly double[] _accentTimes = new double[AccentCapacity];
	private readonly float[] _accentWeights = new float[AccentCapacity];
	private int _accentHead, _accentCount;
	private int _count, _head;
	private double _baseline, _firstTime = double.NaN, _lastTime = double.NegativeInfinity, _lastUpdate = double.NegativeInfinity;
	private double _bpm, _period, _offset, _confidence, _purity, _pendingBpm, _stickyBpm;
	private int _pending, _beatCount;
	private bool _locked;

	internal double Bpm => _locked ? _bpm : 0;
	internal double Confidence => _confidence;
	internal double Purity => _purity;
	internal bool Locked => _locked;
	internal double Period => _period;

	/// <summary>Adds one envelope hop. Values are high-passed against a one-second baseline.</summary>
	internal void AddEnvelope(double time, float flux)
	{
		if (double.IsNaN(_firstTime))
		{
			_firstTime = time;
			_baseline = flux;
		}
		if (time < _lastTime) Reset();
		var dt = time - _lastTime;
		if (dt is > 0 and < 1)
		{
			var alpha = dt / (dt + 1.0);
			_baseline += (flux - _baseline) * alpha;
		}
		var x = MathF.Max(0f, flux - (float)_baseline);
		_times[_head] = time;
		_values[_head] = x;
		_head = (_head + 1) % Capacity;
		if (_count < Capacity) _count++;
		_lastTime = time;
	}

	/// <summary>Re-runs the tempo search when enough new envelope has arrived.</summary>
	internal void MaybeUpdate(double now)
	{
		if (now - _lastUpdate < UpdateSeconds - 1e-9) return;
		_lastUpdate = now;
		if (double.IsNaN(_firstTime) || now - _firstTime < WarmupSeconds) return;

		// Copy the recent window newest first, so t values are relative to now.
		Span<double> ts = stackalloc double[Capacity];
		Span<float> xs = stackalloc float[Capacity];
		var m = 0;
		var energy = 0.0;
		for (var i = 0; i < _count; i++)
		{
			var index = ((_head - 1 - i) % Capacity + Capacity) % Capacity;
			if (now - _times[index] > WindowSeconds) break;
			ts[m] = _times[index] - now;
			xs[m] = _values[index];
			energy += xs[m];
			m++;
		}
		if (m < 32 || energy < MinEnergy) return;

		var bestIndex = 0;
		var bestScore = 0.0;
		var bestComb = 0.0;
		for (var c = 0; c < CandidateCount; c++)
		{
			var bpm = MinBpm + c * CandidateStep;
			var comb = Comb(ts, xs, m, bpm / 60.0);
			var prior = Math.Exp(-0.5 * Math.Pow(Math.Log2(bpm / 120.0) / PriorOctaves, 2));
			var score = comb * prior;
			_scores[c] = score;
			if (score > bestScore)
			{
				bestScore = score;
				bestIndex = c;
				bestComb = comb;
			}
		}
		var median = Median();
		var confidence = median > 1e-9 ? bestScore / median : 0;
		_confidence = confidence;
		_purity = bestScore / Math.Max(energy, 1e-9);
		if (confidence < MinConfidence || _purity < MinPurity)
		{
			_pending = 0;
			return;
		}
		var best = MinBpm + bestIndex * CandidateStep;
		// A pulse train above 140 BPM whose half speed is just as periodic reads as the half tempo;
		// alternating strong-weak accents keep the faster metre because their half speed is weaker.
		if (best > 140 && best / 2 >= MinBpm)
		{
			var half = best / 2;
			if (Comb(ts, xs, m, half / 60.0) >= 0.9 * bestComb && Magnitude(ts, xs, m, half / 60.0) >= 0.85 * Magnitude(ts, xs, m, best / 60.0))
				best = half;
		}
		bool relocked;
		if (_locked && Math.Abs(best - _bpm) <= _bpm * SwitchTolerance)
		{
			_pending = 0;
			_bpm = 0.8 * _bpm + 0.2 * best;
			_stickyBpm = _bpm;
			relocked = false;
		}
		else if (!_locked && _stickyBpm > 0 && Math.Abs(best - _stickyBpm) <= _stickyBpm * SwitchTolerance)
		{
			// The tempo heard before a pause is back: lock on this first agreeing update instead of waiting
			// for a second one, so a short silence does not cost seconds of dark border afterwards.
			_bpm = best;
			_locked = true;
			_period = 60.0 / _bpm;
			_pending = 0;
			_pendingBpm = 0;
			_stickyBpm = _bpm;
			relocked = true;
		}
		else if (_pending > 0 && Math.Abs(best - _pendingBpm) <= _pendingBpm * SwitchTolerance)
		{
			_pending++;
			_pendingBpm = best;
			if (_pending < 2) return;
			_bpm = best;
			_locked = true;
			_pending = 0;
			_pendingBpm = 0;
			_stickyBpm = _bpm;
			relocked = true;
		}
		else
		{
			_pending = 1;
			_pendingBpm = best;
			return;
		}
		var period = 60.0 / _bpm;
		var accentOffset = AccentOffset(now, period);
		var next = now + (accentOffset ?? Offset(ts, xs, m, 1.0 / period));
		if (relocked || _period <= 0)
		{
			_period = period;
			_offset = Wrap(next, _period);
		}
		else
		{
			_period = 0.75 * _period + 0.25 * period;
			_offset = Wrap(_offset + 0.4 * Signed(next - _offset, _period), _period);
		}
	}

	/// <summary>Records a kick or snare hit that may anchor the beat phase (hi-hats must not be fed here).</summary>
	internal void AddAccent(double time, float weight)
	{
		_accentTimes[_accentHead] = time;
		_accentWeights[_accentHead] = weight;
		_accentHead = (_accentHead + 1) % AccentCapacity;
		if (_accentCount < AccentCapacity) _accentCount++;
	}

	/// <summary>True when a predicted beat falls in (from, to].</summary>
	internal bool ConsumeBeat(double from, double to) => ConsumeBeat(from, to, out _);

	/// <summary>
	/// True when a predicted beat falls in (from, to]; <paramref name="slot"/> tells whether that beat is an
	/// odd or an even grid beat (first, third, fifth... versus second, fourth, sixth...) so callers can drive
	/// every-beat, odd-beat and even-beat pulses from the same grid.
	/// </summary>
	internal bool ConsumeBeat(double from, double to, out BeatSlot slot)
	{
		slot = BeatSlot.Odd;
		if (!_locked || _period <= 0 || to <= from) return false;
		var index = Math.Floor((to - _offset) / _period);
		var beat = _offset + index * _period;
		if (beat <= from || beat > to) return false;
		_beatCount++;
		slot = (_beatCount & 1) == 1 ? BeatSlot.Odd : BeatSlot.Even;
		return true;
	}

	/// <summary>Pulls the predicted grid toward a confident onset without letting a stray hit move it far.</summary>
	internal void Nudge(double time)
	{
		if (!_locked || _period <= 0) return;
		var nearest = _offset + Math.Round((time - _offset) / _period) * _period;
		var error = time - nearest;
		if (Math.Abs(error) * 4 > _period) return;
		_offset = Wrap(_offset + 0.12 * error, _period);
	}

	internal void Reset()
	{
		_count = 0;
		_head = 0;
		_firstTime = double.NaN;
		_lastTime = double.NegativeInfinity;
		_lastUpdate = double.NegativeInfinity;
		_baseline = 0;
		_bpm = 0;
		_period = 0;
		_offset = 0;
		_confidence = 0;
		_purity = 0;
		_pendingBpm = 0;
		_pending = 0;
		_beatCount = 0;
		_accentHead = 0;
		_accentCount = 0;
		_locked = false;
	}

	/// <summary>Offset from now to the next grid beat implied by the accents, or null when they are too sparse or scattered.</summary>
	private double? AccentOffset(double now, double period)
	{
		double cosine = 0, sine = 0, total = 0;
		var used = 0;
		for (var i = 0; i < _accentCount; i++)
		{
			var index = ((_accentHead - 1 - i) % AccentCapacity + AccentCapacity) % AccentCapacity;
			double time = _accentTimes[index];
			if (now - time > AccentWindowSeconds) break;
			double weight = _accentWeights[index];
			var angle = 2 * Math.PI * time / period;
			cosine += weight * Math.Cos(angle);
			sine += weight * Math.Sin(angle);
			total += weight;
			used++;
		}
		if (used < 3 || total < AccentMinWeight) return null;
		var magnitude = Math.Sqrt(cosine * cosine + sine * sine);
		if (magnitude / total < AccentMinConcentration) return null;
		var phase = Math.Atan2(sine, cosine) / (2 * Math.PI) * period;
		return Wrap(phase - now, period);
	}

	private double Median()
	{
		var copy = _scores.AsSpan(0, CandidateCount).ToArray();
		Array.Sort(copy);
		return copy[copy.Length / 2];
	}

	private static double Comb(ReadOnlySpan<double> ts, ReadOnlySpan<float> xs, int count, double frequency)
		=> Magnitude(ts, xs, count, frequency) + 0.5 * Magnitude(ts, xs, count, 2 * frequency)
			+ 0.33 * Magnitude(ts, xs, count, 3 * frequency) + 0.25 * Magnitude(ts, xs, count, 4 * frequency);

	private static double Magnitude(ReadOnlySpan<double> ts, ReadOnlySpan<float> xs, int count, double frequency)
	{
		double real = 0, imaginary = 0;
		var w = 2 * Math.PI * frequency;
		for (var i = 0; i < count; i++)
		{
			var value = xs[i];
			if (value == 0f) continue;
			var angle = w * ts[i];
			real += value * Math.Cos(angle);
			imaginary -= value * Math.Sin(angle);
		}
		return Math.Sqrt(real * real + imaginary * imaginary);
	}

	/// <summary>Offset from <paramref name="now"/> (t = now + offset) to the next grid beat, in [0, period).</summary>
	private static double Offset(ReadOnlySpan<double> ts, ReadOnlySpan<float> xs, int count, double frequency)
	{
		double real = 0, imaginary = 0;
		var w = 2 * Math.PI * frequency;
		for (var i = 0; i < count; i++)
		{
			var value = xs[i];
			if (value == 0f) continue;
			var angle = w * ts[i];
			real += value * Math.Cos(angle);
			imaginary -= value * Math.Sin(angle);
		}
		var phase = Math.Atan2(imaginary, real);
		return Wrap(-phase / w, 1.0 / frequency);
	}

	private static double Wrap(double value, double period)
	{
		var wrapped = value % period;
		return wrapped < 0 ? wrapped + period : wrapped;
	}

	private static double Signed(double value, double period)
	{
		var wrapped = Wrap(value, period);
		return wrapped > period / 2 ? wrapped - period : wrapped;
	}
}
