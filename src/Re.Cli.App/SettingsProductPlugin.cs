using Re.LauncherHost;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>Surfaces the durable product settings. Read-only commands are safe to refresh a form;
/// <c>set</c> writes one validated value and returns the same resolved view a later <c>get</c>
/// would, so a GUI never has to guess what was stored.</summary>
internal sealed class SettingsProductPlugin(ISettingsService settings) : IPlugin
{
    internal static readonly PluginId Id = new("re.settings");

    public void Configure(IPluginBuilder builder)
    {
        builder.Component<ProductSettingsRecord>();
        builder.Export<ISettingsService>(_ => settings);
        builder.AddCommand<SettingsListCommand, SettingsListInput, ProductCommandResult>();
        builder.AddCommand<SettingsGetCommand, SettingsGetInput, ProductCommandResult>();
        builder.AddCommand<SettingsSetCommand, SettingsSetInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Input for listing every setting.</summary>
public sealed record SettingsListInput();

/// <summary>Input for reading one setting.</summary>
/// <param name="Key">The stable setting key.</param>
public sealed record SettingsGetInput(
    [property: Argument("key", help: "The setting key, for example modules.trust-mode.")]
    string Key);

/// <summary>Input for storing one setting.</summary>
/// <param name="Key">The stable setting key.</param>
/// <param name="Value">The new value.</param>
public sealed record SettingsSetInput(
    [property: Argument("key", position: 0, help: "The setting key.")]
    string Key,
    [property: Argument("value", position: 1, help: "The new value.")]
    string Value);

/// <summary>Lists every setting with its effective value and source.</summary>
[Payload(typeof(LauncherSettingsList))]
[Command("re.settings/settings.list", Summary = "List product settings",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Every durable setting with its effective value, source (environment, store or default), "
        + "default and allowed values. Environment overrides are visible instead of flattened.",
    Examples = new[] { "rl settings list", "rl --json settings list" })]
internal sealed class SettingsListCommand(ISettingsService settings)
    : ICommand<SettingsListInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        SettingsListInput input, IExecutionContext context, CancellationToken ct)
    {
        var list = await settings.ListAsync(ct);
        var fields = list.Settings
            .Select(item => new ResultField(
                item.Key, $"{item.Value} ({item.Source})"))
            .ToArray();
        var sections = list.Settings.GroupBy(item => item.Source)
            .OrderBy(group => group.Key switch { "environment" => 0, "store" => 1, _ => 2 })
            .Select(group => (PresentationSection)new FieldsSection(group.Select(item =>
                PresentedField.Of(item.Key, SettingDisplay.Value(item.Value))).ToArray())
            {
                Title = group.Key switch
                {
                    "environment" => "Environment overrides",
                    "store" => "Saved settings",
                    "default" => "Defaults",
                    _ => group.Key,
                },
            }).ToArray();
        return new RichProductResult(true, fields, new PresentationView(sections), list);
    }
}

/// <summary>Reads one setting by key.</summary>
[Payload(typeof(LauncherSettingView))]
[Command("re.settings/settings.get", Summary = "Read one product setting",
    Execution = CommandExecution.ReadOnly,
    Description = "Resolves one setting with the same environment-over-store-over-default precedence.",
    Examples = new[] { "rl settings get modules.trust-mode", "rl --json settings get registry.url" })]
internal sealed class SettingsGetCommand(ISettingsService settings)
    : ICommand<SettingsGetInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        SettingsGetInput input, IExecutionContext context, CancellationToken ct)
    {
        try
        {
            var value = await settings.GetAsync(input.Key, ct);
            return SettingDisplay.Detail(value, saved: false);
        }
        catch (ProductSettingException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
    }
}

/// <summary>Stores one validated setting value.</summary>
[Payload(typeof(LauncherSettingView))]
[Command("re.settings/settings.set", Summary = "Store one product setting",
    Execution = CommandExecution.Standard,
    Description =
        "Validates a setting's closed set and stores it in product.db. An environment variable "
        + "still takes precedence, so the returned source says which value is effective.",
    Examples = new[] { "rl settings set modules.trust-mode pinned", "rl settings set updates.channel beta" })]
internal sealed class SettingsSetCommand(ISettingsService settings)
    : ICommand<SettingsSetInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        SettingsSetInput input, IExecutionContext context, CancellationToken ct)
    {
        try
        {
            var value = await settings.SetAsync(input.Key, input.Value, ct);
            return SettingDisplay.Detail(value, saved: true);
        }
        catch (ProductSettingException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
    }
}

internal static class SettingDisplay
{
    internal static string Value(string text) => text.Length == 0 ? "(empty)" : text;

    internal static ProductCommandResult Detail(LauncherSettingView item, bool saved)
    {
        var overridden = item.Source == "environment";
        var details = new List<PresentedField>
        {
            PresentedField.Of("Effective", Value(item.Value), Emphasis.Accent),
            PresentedField.Of("Source", item.Source, overridden ? Emphasis.Warning : Emphasis.Neutral),
        };
        if (item.Source != "default")
            details.Add(PresentedField.Of("Default", Value(item.Default), Emphasis.Muted));
        if (item.Allowed.Count > 0)
            details.Add(PresentedField.Of("Allowed", string.Join(", ", item.Allowed)));
        if (!string.IsNullOrWhiteSpace(item.Description))
            details.Add(PresentedField.Of("", item.Description));
        if (saved && overridden)
            details.Add(PresentedField.Of("", "Saved. The environment still takes precedence.", Emphasis.Warning));
        return new RichProductResult(true,
            [new ResultField(item.Key, item.Value), new ResultField("Source", item.Source)],
            PresentationView.Detail(item.Key, details), item);
    }
}
