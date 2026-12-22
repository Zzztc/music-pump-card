using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Serilog;

namespace MusicPumpCard.Audio;

/// <summary>
/// Captures whatever Windows is playing on the default output device through WASAPI loopback, which needs
/// no virtual cable and no driver. Rebuilds the capture when the default device changes or stops, and reports
/// faults so the card can show a status instead of pretending to listen.
/// </summary>
internal sealed class LoopbackAudioSource(ILogger logger) : IAudioSource
{
	private const int PollMilliseconds = 250;
	private readonly CancellationTokenSource _stop = new();
	private Task _pump = Task.CompletedTask;
	private bool _disposed;

	public event Action<float[], int, int>? Audio;

	public event Action<AudioFault>? Fault;

	public void Start()
	{
		if (!OperatingSystem.IsWindows())
		{
			Fault?.Invoke(AudioFault.Unavailable);
			return;
		}
		_pump = Task.Run(PumpAsync);
	}

	public void Dispose()
	{
		if (_disposed) return;
		_disposed = true;
		_stop.Cancel();
		try { _pump.Wait(TimeSpan.FromSeconds(3)); }
		catch (AggregateException) { }
		_stop.Dispose();
	}

	private async Task PumpAsync()
	{
		var token = _stop.Token;
		CaptureState? state = null;
		try
		{
			while (!token.IsCancellationRequested)
			{
				try
				{
					using var enumerator = new MMDeviceEnumerator();
					using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
					if (state == null || !state.Alive || !string.Equals(state.DeviceId, device.ID, StringComparison.Ordinal))
					{
						var next = StartCapture(device);
						Release(state);
						state = next;
					}
				}
				catch (Exception ex) when (ex is not OutOfMemoryException)
				{
					Release(state);
					state = null;
					Fault?.Invoke(AudioFault.NoDevice);
					logger.Warning("Default output device is unavailable for capture ({Category})", ex.GetType().Name);
				}
				try { await Task.Delay(PollMilliseconds, token).ConfigureAwait(false); }
				catch (OperationCanceledException) { break; }
			}
		}
		finally
		{
			Release(state);
		}
	}

	private CaptureState StartCapture(MMDevice device)
	{
		var capture = new WasapiLoopbackCapture(device);
		var state = new CaptureState(capture, device.ID, OnData, OnStopped);
		capture.DataAvailable += state.HandleData;
		capture.RecordingStopped += state.HandleStopped;
		try
		{
			capture.StartRecording();
		}
		catch
		{
			state.Detach();
			Release(state);
			throw;
		}
		return state;
	}

	private void OnData(float[] mono, int count, int sampleRate) => Audio?.Invoke(mono, count, sampleRate);

	private void OnStopped(Exception? error)
	{
		if (error == null) return;
		// 0x88890004 (DEVICE_INVALIDATED) usually means the default device changed or the endpoint slept;
		// the pump restarts capture on its next tick, and the reason here tells a real fault from a glitch.
		logger.Warning("Audio capture stopped unexpectedly ({Category}, HRESULT 0x{HResult:X8})", error.GetType().Name, error.HResult);
		Fault?.Invoke(AudioFault.Unavailable);
	}

	private static void Release(CaptureState? state)
	{
		if (state == null) return;
		state.Detach();
		try { state.Capture.StopRecording(); }
		catch (Exception ex) when (ex is not OutOfMemoryException) { }
		try { state.Capture.Dispose(); }
		catch (Exception ex) when (ex is not OutOfMemoryException) { }
	}

	/// <summary>Per-capture callback state; guards conversion buffers that only the capture thread touches.</summary>
	private sealed class CaptureState
	{
		private readonly Action<float[], int, int> _sink;
		private readonly Action<Exception?> _stopped;
		private float[] _frame = new float[4096];
		private volatile bool _alive = true;

		internal CaptureState(WasapiLoopbackCapture capture, string deviceId, Action<float[], int, int> sink, Action<Exception?> stopped)
		{
			Capture = capture;
			DeviceId = deviceId;
			_sink = sink;
			_stopped = stopped;
		}

		internal WasapiLoopbackCapture Capture { get; }

		internal string DeviceId { get; }

		internal bool Alive => _alive;

		internal void HandleData(object? sender, WaveInEventArgs e) => Convert(e.Buffer, e.BytesRecorded);

		internal void HandleStopped(object? sender, StoppedEventArgs e)
		{
			_alive = false;
			_stopped(e.Exception);
		}

		internal void Detach()
		{
			_alive = false;
			Capture.DataAvailable -= HandleData;
			Capture.RecordingStopped -= HandleStopped;
		}

		private void Convert(byte[] buffer, int bytes)
		{
			if (!_alive || bytes <= 0) return;
			var format = Capture.WaveFormat;
			var channels = Math.Max(1, format.Channels);
			var span = buffer.AsSpan(0, bytes);
			if (format.Encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32)
			{
				var samples = MemoryMarshal.Cast<byte, float>(span);
				var frames = samples.Length / channels;
				if (frames == 0) return;
				Ensure(frames);
				if (channels == 1) samples[..frames].CopyTo(_frame);
				else if (channels == 2)
				{
					for (var i = 0; i < frames; i++) _frame[i] = 0.5f * (samples[i * 2] + samples[i * 2 + 1]);
				}
				else
				{
					for (var i = 0; i < frames; i++)
					{
						var sum = 0f;
						for (var c = 0; c < channels; c++) sum += samples[i * channels + c];
						_frame[i] = sum / channels;
					}
				}
				_sink(_frame, frames, format.SampleRate);
			}
			else if (format.Encoding == WaveFormatEncoding.Pcm && format.BitsPerSample == 16)
			{
				var samples = MemoryMarshal.Cast<byte, short>(span);
				var frames = samples.Length / channels;
				if (frames == 0) return;
				Ensure(frames);
				for (var i = 0; i < frames; i++)
				{
					var sum = 0f;
					for (var c = 0; c < channels; c++) sum += samples[i * channels + c] / 32768f;
					_frame[i] = sum / channels;
				}
				_sink(_frame, frames, format.SampleRate);
			}
		}

		private void Ensure(int frames)
		{
			if (_frame.Length < frames) _frame = new float[frames];
		}
	}
}
