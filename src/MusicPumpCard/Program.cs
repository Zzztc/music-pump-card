using MacroDeck.Plugin.Hosting;
using MacroDeck.Plugin.Serilog;
using MusicPumpCard;

var builder = MacroDeckPlugin.CreatePlugin(args)
    .UseMacroDeckLogging()
    .UseLocalization(Strings.LocalizationCatalog)
    .RegisterIntegration<PluginIntegration>();
await builder.Build().RunAsync();
