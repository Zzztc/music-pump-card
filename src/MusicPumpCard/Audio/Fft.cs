namespace MusicPumpCard.Audio;

/// <summary>Iterative radix-2 FFT with precomputed tables for one analysis window size.</summary>
internal sealed class Fft
{
	private readonly int _size;
	private readonly int[] _bitReversed;
	private readonly float[] _cosine, _sine, _real, _imaginary;

	internal Fft(int size)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(size, 4);
		if ((size & (size - 1)) != 0) throw new ArgumentOutOfRangeException(nameof(size), "The FFT size must be a power of two.");
		_size = size;
		_bitReversed = new int[size];
		_cosine = new float[size / 2];
		_sine = new float[size / 2];
		_real = new float[size];
		_imaginary = new float[size];
		var reversed = 0;
		for (var i = 0; i < size; i++)
		{
			_bitReversed[i] = reversed;
			var bit = size >> 1;
			while ((reversed & bit) != 0) { reversed ^= bit; bit >>= 1; }
			reversed |= bit;
		}
		for (var i = 0; i < size / 2; i++)
		{
			var angle = -2 * Math.PI * i / size;
			_cosine[i] = (float)Math.Cos(angle);
			_sine[i] = (float)Math.Sin(angle);
		}
	}

	/// <summary>Writes the magnitude of bins <c>0..size/2</c> (inclusive) for a real frame of <c>size</c> samples.</summary>
	internal void Magnitudes(ReadOnlySpan<float> samples, Span<float> magnitudes)
	{
		var n = _size;
		for (var i = 0; i < n; i++)
		{
			var target = _bitReversed[i];
			_real[target] = samples[i];
			_imaginary[target] = 0f;
		}
		for (var length = 2; length <= n; length <<= 1)
		{
			var half = length >> 1;
			var step = n / length;
			for (var start = 0; start < n; start += length)
			{
				for (var k = 0; k < half; k++)
				{
					var wr = _cosine[k * step];
					var wi = _sine[k * step];
					var a = start + k;
					var b = a + half;
					var tr = _real[b] * wr - _imaginary[b] * wi;
					var ti = _real[b] * wi + _imaginary[b] * wr;
					_real[b] = _real[a] - tr;
					_imaginary[b] = _imaginary[a] - ti;
					_real[a] += tr;
					_imaginary[a] += ti;
				}
			}
		}
		for (var k = 0; k <= n / 2; k++) magnitudes[k] = MathF.Sqrt(_real[k] * _real[k] + _imaginary[k] * _imaginary[k]);
	}
}
