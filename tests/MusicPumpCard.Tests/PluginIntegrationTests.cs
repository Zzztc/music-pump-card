using MacroDeck.Plugin.Testing;
using MacroDeck.Plugin.Testing.Fakes;
using MacroDeck.Ui.Runtime;
using MusicPumpCard.Audio;
using NUnit.Framework;
using Serilog;

namespace MusicPumpCard.Tests;

[TestFixture]
public sealed class PluginIntegrationTests
{
	private static readonly DateTimeOffset Epoch = new(2026, 1, 8, 12, 0, 0, TimeSpan.Zero);

	private static async Task<(PluginIntegration Plugin, FakeIntegrationContext Host, string Type)> StartAsync(Func<IAudioSource>? source = null, ManualTimeProvider? clock = null)
	{
		var host = new FakeIntegrationContext();
		var plugin = new PluginIntegration(clock ?? new ManualTimeProvider(Epoch), Log.Logger, source ?? (() => new FakeSource()));
		await plugin.InitializeAsync(host.WidgetTypes, default);
		return (plugin, host, host.WidgetTypes.Calls[^1].WidgetTypeId);
	}

	[Test]
	public async Task Registers_the_widget_in_the_expected_catalog()
	{
		await using var harness = PluginTestHarness.Create(b => b.UseLocalization(Strings.LocalizationCatalog).RegisterIntegration<PluginIntegration>());
		await harness.InitializeIntegrationsAsync();
		Assert.That(Strings.LocalizationCatalog.Scope, Is.EqualTo("plugin:com.tens.music-pump-card"));
		Assert.That(Strings.LocalizationCatalog.KeysOf("zh-Hans"), Does.Contain("Status.Waiting"));
		Assert.That(Strings.LocalizationCatalog.KeysOf("en"), Does.Contain("Card.Palette"));
		Assert.That(harness.Declared, Is.Not.Empty);
	}

	[Test]
	public async Task Sample_preview_shows_the_beat_and_never_touches_audio()
	{
		var created = 0;
		var (plugin, _, type) = await StartAsync(() => { created++; return new FakeSource(); });
		await using (plugin)
		{
			await using var view = (await plugin.CreateSessionAsync(TestSurface.Surface("preview", type, new { showBpm = true, showMeters = true, showTitle = true }, sample: true), default))!;
			Assert.That(TestSurface.Text(view, "value"), Is.EqualTo("128"));
			Assert.That(TestSurface.LocalizedKey(view, "title"), Is.EqualTo("Widget.Title"));
			Assert.That(TestSurface.LocalizedKey(view, "status"), Is.EqualTo("Status.Sample"));
			var expected = PulseReading.From(WidgetView.Example(), new());
			Assert.That(TestSurface.Node(view, "pulse").Properties["background"].GetString(), Is.EqualTo(expected.Background));
			Assert.That(TestSurface.Node(view, "value").Properties["color"].GetString(), Is.EqualTo(expected.Ink));
			Assert.That(TestSurface.Node(view, "kick").Properties["end"].GetDouble(), Is.EqualTo(expected.Kick).Within(1e-9));
			Assert.That(created, Is.Zero, "previews use sample data and must not open audio capture");
		}
	}

	[Test]
	public async Task Default_widget_is_just_the_flashing_tile()
	{
		var defaults = CardOptions.Read(TestSurface.Data(new { }));
		Assert.That((defaults.ShowTitle, defaults.ShowStatus, defaults.ShowBpm, defaults.ShowMeters), Is.EqualTo((false, false, false, false)));
		Assert.That((defaults.ShowBorder, defaults.BorderColor, defaults.BorderWidth), Is.EqualTo((true, "#2fd8ff", 2)));
		Assert.That(defaults.SuppressVocals, Is.True, "held vocal notes are suppressed by default");
		Assert.That(defaults.BorderRate, Is.EqualTo("beat"));
		Assert.That((defaults.FadeMs, CardOptions.Read(TestSurface.Data(new { fadeMs = 5 })).FadeMs, CardOptions.Read(TestSurface.Data(new { fadeMs = 9000 })).FadeMs),
			Is.EqualTo((140, 60, 600)), "fade time defaults to 140 ms and clamps to 60-600");
		var clock = new ManualTimeProvider(Epoch);
		var source = new FakeSource();
		var (plugin, _, type) = await StartAsync(() => source, clock);
		await using (plugin)
		{
			await using var view = (await plugin.CreateSessionAsync(TestSurface.Surface("widget", type, new { }), default))!;
			Assert.That(TestSurface.Node(view, "pulse").Properties["background"].GetString(), Is.EqualTo("#12141a"));
			var modifiers = TestSurface.Node(view, "pulse").Properties["modifiers"];
			Assert.That(modifiers.GetProperty("borderColor").GetString(), Is.EqualTo("#125261"), "the frame is faintly lit while idle");
			Assert.That(modifiers.GetProperty("borderLine").GetString(), Is.EqualTo("solid"));
			Assert.That(modifiers.GetProperty("borderWidth").GetProperty("maxOfCell").GetDouble(), Is.EqualTo(2.0 / 120).Within(1e-9),
				"the default border is 2 px regardless of tile size");
			Assert.That(modifiers.GetProperty("radius").GetProperty("basis").GetDouble(), Is.EqualTo(0.165), "the frame follows the tile corner");
			foreach (var hidden in new[] { "title", "header", "bpm", "value", "status", "meters" })
				Assert.That(TestSurface.Find(view, hidden), Is.Null, $"default cards hide {hidden}");
			// Frame checks run while the shared feed is still idle so the expected colours are deterministic.
			await using var wide = (await plugin.CreateSessionAsync(TestSurface.Surface("widget", type, new { borderWidth = 5, borderColor = "#ff8800" }), default))!;
			var wideModifiers = TestSurface.Node(wide, "pulse").Properties["modifiers"];
			Assert.That(wideModifiers.GetProperty("borderColor").GetString(),
				Is.EqualTo(PulseReading.From(PulseSnapshot.Waiting, new(BorderColor: "#ff8800")).Border), "the custom color is scaled by the tempo pulse");
			Assert.That(wideModifiers.GetProperty("borderWidth").GetProperty("maxOfCell").GetDouble(), Is.EqualTo(5.0 / 120).Within(1e-9));
			await using var bare = (await plugin.CreateSessionAsync(TestSurface.Surface("widget", type, new { showBorder = false, borderColor = "#ff8800" }), default))!;
			var bareButton = TestSurface.Node(bare, "pulse");
			Assert.That(bareButton.Properties["modifiers"].GetProperty("borderColor").GetString(),
				Is.EqualTo(bareButton.Properties["background"].GetString()), "a hidden frame mirrors the tile background");
			var flashed = false;
			var samples = Drums.Render(3.2, track => { for (var i = 0; i < 6; i++) track.Kick(0.4 + i * 0.5); });
			await EngineDriver.PlayAsync(source, clock, samples, () =>
			{
				if (TestSurface.Node(view, "pulse").Properties["background"].GetString() != "#12141a") flashed = true;
				return Task.CompletedTask;
			});
			Assert.That(flashed, Is.True, "the bare tile still flashes on kicks");
			Assert.That(TestSurface.Find(view, "value"), Is.Null, "no readout appears even after audio locks");
		}
	}

	[Test]
	public async Task Waiting_widget_is_dim_and_says_waiting_for_audio()
	{
		var clock = new ManualTimeProvider(Epoch);
		var (plugin, _, type) = await StartAsync(clock: clock);
		await using (plugin)
		{
			await using var view = (await plugin.CreateSessionAsync(TestSurface.Surface("widget", type, new { showStatus = true, showBpm = true }), default))!;
			Assert.That(TestSurface.Text(view, "value"), Is.EqualTo("--"));
			Assert.That(TestSurface.LocalizedKey(view, "status"), Is.EqualTo("Status.Waiting"));
			var expected = PulseReading.From(PulseSnapshot.Waiting, new());
			Assert.That(TestSurface.Node(view, "pulse").Properties["background"].GetString(), Is.EqualTo(expected.Background));
			Assert.That(TestSurface.Node(view, "status").Properties["color"].GetString(), Is.EqualTo(expected.InkMuted));
		}
	}

	[Test]
	public async Task Custom_palette_styles_resolve_per_card_and_bad_hex_falls_back()
	{
		var options = CardOptions.Read(TestSurface.Data(new
		{
			palette = "custom", kickColor = "#112233", snareColor = "nope", hatColor = "#fff", baseColor = "#000000", gain = 3.5, glow = "warp", title = "  Mine  ", subtitle = " Live "
		}));
		Assert.That(options.Colors, Is.EqualTo(("#112233", "#2fd8ff", "#ffc53d")));
		Assert.That(options.BaseColor, Is.EqualTo("#000000"));
		Assert.That(options.Gain, Is.EqualTo(2.5));
		Assert.That(options.Glow, Is.EqualTo("standard"));
		Assert.That(options.Title, Is.EqualTo("Mine"));
		Assert.That(options.Subtitle, Is.EqualTo("Live"));

		var (plugin, _, type) = await StartAsync(clock: new ManualTimeProvider(Epoch));
		await using (plugin)
		{
			await using var view1 = (await plugin.CreateSessionAsync(TestSurface.Surface("widget", type, new { palette = "sunset", showMeters = true }), default))!;
			await using var view2 = (await plugin.CreateSessionAsync(TestSurface.Surface("widget", type, new { palette = "ice", title = "EDM", showBpm = false, showMeters = true, showTitle = true }), default))!;
			Assert.That(TestSurface.Node(view1, "snare").Properties["endColor"].GetString(), Is.EqualTo("#ffb52e"));
			Assert.That(TestSurface.Node(view2, "snare").Properties["endColor"].GetString(), Is.EqualTo("#9ff3ff"));
			Assert.That(TestSurface.Text(view2, "title"), Is.EqualTo("EDM"));
			Assert.That(TestSurface.Find(view2, "bpm"), Is.Null, "showBpm=false hides the BPM readout");
		}
	}

	[Test]
	public void Pulse_reading_mixes_band_colors_over_the_idle_tile()
	{
		var card = new CardOptions();
		var dark = PulseReading.From(PulseSnapshot.Waiting, card);
		Assert.That(dark.Background, Is.EqualTo("#12141a"));
		Assert.That(dark.Ink, Is.EqualTo("#ffffff"));
		Assert.That(dark.Bpm, Is.EqualTo("--"));
		var kickHit = PulseReading.From(new PulseSnapshot(1f, 0f, 0f, 0f, 128, PulseStatus.Locked), card);
		Assert.That(kickHit.Background, Is.EqualTo("#ff4387"));
		Assert.That(kickHit.Bpm, Is.EqualTo("128"));
		Assert.That(kickHit.Ink, Is.EqualTo("#0d0f14"), "dark ink has the better contrast on a full pink flash");
		Assert.That(kickHit.Border, Is.EqualTo("#125261"), "band hits no longer move the frame");
		var onBeat = PulseReading.From(new PulseSnapshot(0f, 0f, 0f, 1f, 128, PulseStatus.Locked), card);
		Assert.That(onBeat.Border, Is.EqualTo("#2fd8ff"), "the frame lights to the custom border color on the tempo grid");
		// An even grid beat: the full pulse fires, the odd-beat pulse does not.
		var evenBeat = new PulseSnapshot(0f, 0f, 0f, 1f, 128, PulseStatus.Locked, 0f, 0f, 0f, OddBeat: 0f, EvenBeat: 1f);
		var oddBeat = evenBeat with { OddBeat = 1f, EvenBeat = 0f };
		Assert.That(PulseReading.From(evenBeat, new CardOptions(BorderRate: "even")).Border, Is.EqualTo("#2fd8ff"), "even mode lights on even beats");
		Assert.That(PulseReading.From(evenBeat, new CardOptions(BorderRate: "odd")).Border, Is.EqualTo("#125261"), "odd mode stays idle on an even beat");
		Assert.That(PulseReading.From(evenBeat, new CardOptions(BorderRate: "half")).Border, Is.EqualTo("#125261"), "legacy half value behaves as odd beats");
		Assert.That(PulseReading.From(oddBeat, new CardOptions(BorderRate: "odd")).Border, Is.EqualTo("#2fd8ff"), "odd mode lights on odd beats");
		Assert.That(PulseReading.From(oddBeat, new CardOptions(BorderRate: "even")).Border, Is.EqualTo("#125261"), "even mode stays idle on an odd beat");
		Assert.That(PulseReading.From(oddBeat, card).Border, Is.EqualTo("#2fd8ff"), "every-beat mode ignores the alternating pulses");
		var noBeatPulse = new PulseSnapshot(0f, 0f, 0f, 0f, 128, PulseStatus.Locked, 0f, 0f, 0f, OddBeat: 1f, EvenBeat: 1f);
		Assert.That(PulseReading.From(noBeatPulse, card).Border, Is.EqualTo("#125261"), "every-beat mode ignores the alternating pulses");
		// Drum mode: kick and snare hits light the frame, hi-hat hits alone never do.
		var kickAndHat = PulseSnapshot.Plain(1f, 0f, 1f, 0f, 128);
		Assert.That(PulseReading.From(kickAndHat, new CardOptions(BorderRate: "drums")).Border, Is.EqualTo("#2fd8ff"), "a kick lights the drum-driven frame");
		var hatOnly = PulseSnapshot.Plain(0f, 0f, 1f, 0f, 128);
		Assert.That(PulseReading.From(hatOnly, new CardOptions(BorderRate: "drums")).Border, Is.EqualTo("#125261"), "hi-hats alone never light the drum-driven frame");
		var snareWithBeat = PulseSnapshot.Plain(0f, 1f, 0f, 1f, 128) with { OddBeat = 1f, EvenBeat = 1f };
		Assert.That(PulseReading.From(snareWithBeat, new CardOptions(BorderRate: "drums")).Border, Is.EqualTo("#2fd8ff"), "a snare lights the drum-driven frame");
		var beatOnlyDrums = PulseSnapshot.Plain(0f, 0f, 0f, 1f, 128) with { OddBeat = 1f, EvenBeat = 1f };
		Assert.That(PulseReading.From(beatOnlyDrums, new CardOptions(BorderRate: "drums")).Border, Is.EqualTo("#125261"), "drum mode ignores the bare tempo pulse");
		Assert.That(CardOptions.Read(TestSurface.Data(new { borderRate = "half" })).BorderRate, Is.EqualTo("odd"), "saved half values migrate to odd");
		Assert.That(CardOptions.Read(TestSurface.Data(new { borderRate = "bogus" })).BorderRate, Is.EqualTo("beat"));
		Assert.That(dark.Border, Is.EqualTo("#125261"), "idle border is 38% of the border color");
		var custom = PulseReading.From(PulseSnapshot.Waiting, new CardOptions(BorderColor: "#ff8800", ShowBorder: false));
		Assert.That(custom.Border, Is.EqualTo(custom.Background), "a hidden border matches the tile background");
		var full = PulseReading.From(new PulseSnapshot(1f, 1f, 1f, 1f, 174, PulseStatus.Locked), card);
		Assert.That(full.Ink, Is.EqualTo("#0d0f14"), "text flips to dark ink on a washed-out flash");
		var sung = PulseSnapshot.Plain(0f, 0f, 0f, 0.5f, 120) with { AllSnare = 0.9f, AllHat = 0.6f };
		Assert.That(PulseReading.From(sung, card).Snare, Is.Zero, "suppression hides held vocal notes by default");
		Assert.That(PulseReading.From(sung, new CardOptions(SuppressVocals: false)).Snare, Is.EqualTo(0.9), "suppression off falls back to raw onsets");
		Assert.That(PulseReading.From(sung, new CardOptions(SuppressVocals: false)).Hat, Is.EqualTo(0.6));
		Assert.That(PulseReading.From(sung with { Hat = 0.2f }, card).Hat, Is.EqualTo(0.2), "real percussion still shows on the suppressed path");
		var dim = PulseSnapshot.Plain(0.25f, 0f, 0f, 0.25f, 128);
		Assert.That(PulseReading.From(dim, card).Kick, Is.EqualTo(0.25).Within(0.01), "the default 140 ms fade keeps the engine curve untouched");
		Assert.That(PulseReading.From(dim, new CardOptions(FadeMs: 280)).Kick, Is.EqualTo(0.5).Within(0.01), "a longer fade leaves the same moment brighter");
		Assert.That(PulseReading.From(dim, new CardOptions(FadeMs: 70)).Kick, Is.EqualTo(0.0625).Within(0.005), "a shorter fade drops faster");
		var slowBorder = PulseReading.From(PulseSnapshot.Plain(0f, 0f, 0f, 0.25f, 128), new CardOptions(FadeMs: 280)).Border;
		Assert.That(slowBorder, Is.EqualTo(Rgb.Scale(Rgb.Parse("#2fd8ff", default), (float)(0.38 + 0.62 * 0.5)).Hex), "fade time stretches the border pulse too");
		var soft = PulseReading.From(new PulseSnapshot(0.3f, 0f, 0f, 0f, 0, PulseStatus.Listening), new CardOptions(Glow: "soft"));
		var sharp = PulseReading.From(new PulseSnapshot(0.3f, 0f, 0f, 0f, 0, PulseStatus.Listening), new CardOptions(Glow: "sharp"));
		Assert.That(soft.Kick, Is.GreaterThan(0.3));
		Assert.That(sharp.Kick, Is.LessThan(0.3));
		Assert.That(soft.Bpm, Is.EqualTo("--"));
	}

	[Test]
	public async Task Widget_config_round_trips_card_options()
	{
		var (plugin, _, type) = await StartAsync(clock: new ManualTimeProvider(Epoch));
		await using (plugin)
		{
			await using var config = (await plugin.CreateSessionAsync(TestSurface.Surface("config", type, new
			{
				palette = "custom", gain = 1.4, glow = "sharp", showBpm = false, showMeters = false, showTitle = false, showStatus = true, title = "Mine", subtitle = "On air",
				borderColor = "#ff8800", showBorder = false, borderWidth = 4, suppressVocals = false, borderRate = "even", fadeMs = 300
			}), default))!;
			var ids = TestSurface.Nodes(config.BuildTree().Root).Select(n => n.Id).ToArray();
			Assert.That(TestSurface.Node(config, "palette").Properties["value"].GetString(), Is.EqualTo("custom"));
			Assert.That(TestSurface.Node(config, "gain").Properties["value"].GetDouble(), Is.EqualTo(1.4));
			Assert.That(TestSurface.Node(config, "glow").Properties["value"].GetString(), Is.EqualTo("sharp"));
			Assert.That(TestSurface.Node(config, "showBpm").Properties["value"].GetBoolean(), Is.False);
			Assert.That(TestSurface.Node(config, "showMeters").Properties["value"].GetBoolean(), Is.False);
			Assert.That(TestSurface.Node(config, "showTitle").Properties["value"].GetBoolean(), Is.False);
			Assert.That(TestSurface.Node(config, "showStatus").Properties["value"].GetBoolean(), Is.True);
			Assert.That(TestSurface.Node(config, "title").Properties["value"].GetString(), Is.EqualTo("Mine"));
			Assert.That(TestSurface.Node(config, "subtitle").Properties["value"].GetString(), Is.EqualTo("On air"));
			Assert.That(TestSurface.Node(config, "kickColor").Properties["value"].GetString(), Is.EqualTo("#ff2f6d"));
			Assert.That(TestSurface.Node(config, "borderColor").Properties["value"].GetString(), Is.EqualTo("#ff8800"));
			Assert.That(TestSurface.Node(config, "showBorder").Properties["value"].GetBoolean(), Is.False);
			Assert.That(TestSurface.Node(config, "borderWidth").Properties["value"].GetDouble(), Is.EqualTo(4));
			Assert.That(TestSurface.Node(config, "suppressVocals").Properties["value"].GetBoolean(), Is.False);
			Assert.That(TestSurface.Node(config, "borderRate").Properties["value"].GetString(), Is.EqualTo("even"));
			Assert.That(TestSurface.Node(config, "fadeMs").Properties["value"].GetDouble(), Is.EqualTo(300));
			Assert.That(ids, Has.None.Contains("accessToken"));
		}
	}

	[Test]
	public async Task Live_widget_locks_to_120_and_shows_the_bpm_through_the_feed()
	{
		var clock = new ManualTimeProvider(Epoch);
		var source = new FakeSource();
		var (plugin, _, type) = await StartAsync(() => source, clock);
		await using (plugin)
		{
			await using var view = (await plugin.CreateSessionAsync(TestSurface.Surface("widget", type, new { subtitle = "On air", showStatus = true, showBpm = true }), default))!;
			await using var second = (await plugin.CreateSessionAsync(TestSurface.Surface("widget", type, new { palette = "ice", showMeters = true }), default))!;
			Assert.That(TestSurface.Text(view, "value"), Is.EqualTo("--"));

			var samples = Drums.Render(10, track =>
			{
				for (var i = 0; i < 18; i++)
				{
					var at = 0.4 + i * 0.5;
					track.Kick(at);
					if (i % 2 == 1) track.Snare(at);
					track.Hat(at, 0.3);
					track.Hat(at + 0.25, 0.3);
				}
			});
			var flashFrames = 0;
			var seen = new List<string>();
			await EngineDriver.PlayAsync(source, clock, samples, () =>
			{
				var background = TestSurface.Node(view, "pulse").Properties["background"].GetString();
				if (background is not (null or "#12141a")) flashFrames++;
				var status = TestSurface.LocalizedKey(view, "status");
				if (seen.Count == 0 || seen[^1] != status) seen.Add(status);
				return Task.CompletedTask;
			});
			await Wait.UntilAsync(() => TestSurface.Text(view, "value") == "120", because: "a 120 BPM groove must lock and show 120");
			Assert.That(seen, Does.Contain("Status.Listening"), string.Join(",", seen));
			Assert.That(flashFrames, Is.GreaterThan(10), "the tile background must flash while music plays");
			Assert.That(TestSurface.LocalizedKey(view, "status"), Is.EqualTo(""),
				"a locked card with a custom subtitle shows the subtitle instead of a status string");
			Assert.That(TestSurface.Text(view, "status"), Is.EqualTo("On air"));
			Assert.That(TestSurface.Node(second, "pulse").Properties["background"].GetString(), Is.Not.EqualTo("#12141a"));
			Assert.That(view.DrainPatches(), Is.Not.Empty, "feed updates must reach the host as patches");
		}
	}
}
