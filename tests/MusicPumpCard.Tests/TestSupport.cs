using System.Text.Json;
using MacroDeck.Plugin.Testing;
using MacroDeck.Plugin.Testing.Fakes;
using MacroDeck.Sdk.Ui;
using MacroDeck.Ui.Model.Nodes;
using MacroDeck.Ui.Model.Surfaces;
using MusicPumpCard.Audio;

namespace MusicPumpCard.Tests;

internal static class TestSurface
{
	internal static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

	internal static JsonElement Data(object value) => JsonSerializer.SerializeToElement(value, Web);

	internal static UiSessionRequest Surface(string kind, string type, object data, bool sample = false)
	{
		var attributes = new Dictionary<string, JsonElement>
		{
			["widgetType"] = Data(type), ["data"] = Data(data), ["widgetData"] = Data(data),
			["entryPoint"] = Data("widget-config"), ["sample"] = Data(sample)
		};
		return new UiSessionRequest
		{
			UiModelVersion = 1,
			Surface = new UiSurface { Kind = kind, SessionMode = kind == "config" ? "exclusive" : "shared", Attributes = attributes }
		};
	}

	internal static IEnumerable<UiNode> Nodes(UiNode node) => new[] { node }.Concat(node.Children.SelectMany(Nodes));

	internal static UiNode? Find(IUiSession view, string id)
		=> Nodes(view.BuildTree().Root).SingleOrDefault(n => n.Id == id || n.Id.EndsWith("." + id, StringComparison.Ordinal));

	internal static UiNode Node(IUiSession view, string id)
		=> Find(view, id) ?? throw new InvalidOperationException($"Missing {id}. IDs: {string.Join(", ", Nodes(view.BuildTree().Root).Select(n => n.Id))}");

	internal static string Text(IUiSession view, string id) => Node(view, id).Properties["text"].GetString() ?? "";

	internal static string LocalizedKey(IUiSession view, string id)
	{
		var property = Node(view, id).Properties["text"];
		return property.ValueKind == JsonValueKind.Object && property.TryGetProperty("$localized", out var localized)
			? localized.GetProperty("key").GetString() ?? "" : "";
	}
}

/// <summary>Audio source double: the test pushes synthetic mono chunks and faults by hand.</summary>
internal sealed class FakeSource : IAudioSource
{
	internal bool Started, Disposed, FailOnStart;

	public event Action<float[], int, int>? Audio;

	public event Action<AudioFault>? Fault;

	public void Start()
	{
		Started = true;
		if (FailOnStart) throw new InvalidOperationException("capture unavailable");
	}

	public void Dispose() => Disposed = true;

	internal void Emit(float[] samples, int offset, int count)
	{
		var chunk = samples.AsSpan(offset, count).ToArray();
		Audio?.Invoke(chunk, count, Drums.Rate);
	}

	internal void Fail(AudioFault fault) => Fault?.Invoke(fault);
}

internal static class EngineDriver
{
	/// <summary>Streams 10 ms chunks while advancing the manual clock and yielding so the render loop can tick.</summary>
	internal static async Task PlayAsync(FakeSource source, ManualTimeProvider clock, float[] samples, Func<Task>? observe = null)
	{
		const int chunk = 480;
		for (var offset = 0; offset < samples.Length; offset += chunk)
		{
			source.Emit(samples, offset, Math.Min(chunk, samples.Length - offset));
			clock.Advance(TimeSpan.FromMilliseconds(10));
			await Task.Yield();
			if (observe != null) await observe();
		}
	}

	internal static async Task SettleAsync(ManualTimeProvider clock, int steps = 6)
	{
		for (var i = 0; i < steps; i++)
		{
			clock.Advance(TimeSpan.FromMilliseconds(20));
			await Task.Yield();
		}
	}
}
