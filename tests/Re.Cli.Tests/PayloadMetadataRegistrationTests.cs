using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using FluentAssertions;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Host;
using Re.Product;
using Respect.CommandLine;

namespace Re.Cli.Tests;

/// <summary>Public module payload metadata registration: direct source-generated contexts, no
/// reflection bridge, idempotent duplicates, fail-closed conflicts and built-in shared coverage.</summary>
public sealed partial class PayloadMetadataRegistrationTests
{
    public sealed record ModulePayload(string Name, int Count, ModulePayloadMode Mode);

    public enum ModulePayloadMode
    {
        Fast,
        Slow,
    }

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UseStringEnumConverter = true)]
    [JsonSerializable(typeof(ModulePayload))]
    internal sealed partial class ModulePayloadJsonContext : JsonSerializerContext;

    public sealed record LateRegisteredPayload(string Value);

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UseStringEnumConverter = true)]
    [JsonSerializable(typeof(LateRegisteredPayload))]
    internal sealed partial class LateRegisteredPayloadJsonContext : JsonSerializerContext;

    public sealed record DuplicatePayload(string Value);

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UseStringEnumConverter = true)]
    [JsonSerializable(typeof(DuplicatePayload))]
    internal sealed partial class DuplicatePayloadJsonContext : JsonSerializerContext;

    public sealed record ContextInstanceConflictPayload(string Value);

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UseStringEnumConverter = true)]
    [JsonSerializable(typeof(ContextInstanceConflictPayload))]
    internal sealed partial class ContextInstanceConflictJsonContext : JsonSerializerContext;

    public sealed record ConflictingPayload(string FirstName);

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UseStringEnumConverter = true)]
    [JsonSerializable(typeof(ConflictingPayload))]
    internal sealed partial class CamelConflictJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
        UseStringEnumConverter = true)]
    [JsonSerializable(typeof(ConflictingPayload))]
    internal sealed partial class SnakeConflictJsonContext : JsonSerializerContext;

    public sealed record ReverseConflictingPayload(string FirstName);

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UseStringEnumConverter = true)]
    [JsonSerializable(typeof(ReverseConflictingPayload))]
    internal sealed partial class CamelReverseConflictJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
        UseStringEnumConverter = true)]
    [JsonSerializable(typeof(ReverseConflictingPayload))]
    internal sealed partial class SnakeReverseConflictJsonContext : JsonSerializerContext;

    public sealed record CompatiblePayload(string FirstName);

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UseStringEnumConverter = true)]
    [JsonSerializable(typeof(CompatiblePayload))]
    internal sealed partial class CompatiblePayloadAJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UseStringEnumConverter = true)]
    [JsonSerializable(typeof(CompatiblePayload))]
    internal sealed partial class CompatiblePayloadBJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UseStringEnumConverter = true)]
    [JsonSerializable(typeof(LauncherJavaRuntimeList))]
    [JsonSerializable(typeof(LauncherInstanceList))]
    internal sealed partial class SharedSurfaceOverlapJsonContext : JsonSerializerContext;

    public enum CollectionEnumMode
    {
        Fast,
        Slow,
    }

    public sealed record CollectionEnumListPayload(IReadOnlyList<CollectionEnumMode> Values);

    public sealed record CollectionEnumArrayPayload(CollectionEnumMode[] Values);

    public sealed record CollectionEnumDictionaryPayload(
        IReadOnlyDictionary<string, CollectionEnumMode> Values);

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UseStringEnumConverter = true)]
    [JsonSerializable(typeof(CollectionEnumListPayload))]
    [JsonSerializable(typeof(CollectionEnumArrayPayload))]
    [JsonSerializable(typeof(CollectionEnumDictionaryPayload))]
    internal sealed partial class StringEnumCollectionJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(CollectionEnumListPayload))]
    [JsonSerializable(typeof(CollectionEnumArrayPayload))]
    [JsonSerializable(typeof(CollectionEnumDictionaryPayload))]
    internal sealed partial class NumberEnumCollectionJsonContext : JsonSerializerContext;

    public enum ReverseCollectionEnumMode
    {
        Fast,
        Slow,
    }

    public sealed record ReverseCollectionEnumListPayload(
        IReadOnlyList<ReverseCollectionEnumMode> Values);

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UseStringEnumConverter = true)]
    [JsonSerializable(typeof(ReverseCollectionEnumListPayload))]
    internal sealed partial class ReverseStringEnumCollectionJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(ReverseCollectionEnumListPayload))]
    internal sealed partial class ReverseNumberEnumCollectionJsonContext : JsonSerializerContext;

    public enum PropertyEnumMode
    {
        Fast,
        Slow,
    }

    public sealed record PropertyEnumPayload(PropertyEnumMode Mode);

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UseStringEnumConverter = true)]
    [JsonSerializable(typeof(PropertyEnumPayload))]
    internal sealed partial class StringEnumPropertyJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(PropertyEnumPayload))]
    internal sealed partial class NumberEnumPropertyJsonContext : JsonSerializerContext;

    public enum CompatibleEnumMode
    {
        Fast,
        Slow,
    }

    public sealed record CompatibleEnumPayload(
        CompatibleEnumMode Mode,
        IReadOnlyList<CompatibleEnumMode> Values);

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UseStringEnumConverter = true)]
    [JsonSerializable(typeof(CompatibleEnumPayload))]
    internal sealed partial class CompatibleEnumAJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UseStringEnumConverter = true)]
    [JsonSerializable(typeof(CompatibleEnumPayload))]
    internal sealed partial class CompatibleEnumBJsonContext : JsonSerializerContext;

    public enum ReverseCompatibleEnumMode
    {
        Fast,
        Slow,
    }

    public sealed record ReverseCompatibleEnumPayload(ReverseCompatibleEnumMode Mode);

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UseStringEnumConverter = true)]
    [JsonSerializable(typeof(ReverseCompatibleEnumPayload))]
    internal sealed partial class ReverseCompatibleEnumAJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UseStringEnumConverter = true)]
    [JsonSerializable(typeof(ReverseCompatibleEnumPayload))]
    internal sealed partial class ReverseCompatibleEnumBJsonContext : JsonSerializerContext;

    public sealed record NestedDetail(int Value);

    public sealed record NullNestedPayload(string Name, NestedDetail Detail);

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UseStringEnumConverter = true)]
    [JsonSerializable(typeof(NullNestedPayload))]
    internal sealed partial class NullNestedRealJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UseStringEnumConverter = true)]
    [JsonSerializable(typeof(NullNestedPayload))]
    internal sealed partial class NullNestedDonorJsonContext : JsonSerializerContext;

    internal sealed class NullNestedMetadataContext : JsonSerializerContext
    {
        private static readonly JsonSerializerOptions SerializerOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };

        public NullNestedMetadataContext()
            : base(SerializerOptions)
        {
        }

        protected override JsonSerializerOptions GeneratedSerializerOptions => SerializerOptions;

        public override JsonTypeInfo GetTypeInfo(Type type) =>
            type == typeof(NullNestedPayload) || type == typeof(string)
                ? NullNestedDonorJsonContext.Default.GetTypeInfo(type)!
                : null!;
    }

    public enum NullElementMode
    {
        Fast,
        Slow,
    }

    public sealed record NullElementPayload(IReadOnlyList<NullElementMode> Values);

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UseStringEnumConverter = true)]
    [JsonSerializable(typeof(NullElementPayload))]
    internal sealed partial class NullElementRealJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UseStringEnumConverter = true)]
    [JsonSerializable(typeof(NullElementPayload))]
    internal sealed partial class NullElementDonorJsonContext : JsonSerializerContext;

    internal sealed class NullElementMetadataContext : JsonSerializerContext
    {
        private static readonly JsonSerializerOptions SerializerOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };

        public NullElementMetadataContext()
            : base(SerializerOptions)
        {
        }

        protected override JsonSerializerOptions GeneratedSerializerOptions => SerializerOptions;

        public override JsonTypeInfo GetTypeInfo(Type type) =>
            type == typeof(NullElementPayload)
                || type == typeof(IReadOnlyList<NullElementMode>)
                ? NullElementDonorJsonContext.Default.GetTypeInfo(type)!
                : null!;
    }

    internal sealed class PrefixStringConverter(string prefix) : JsonConverter<string>
    {
        public override string Read(
            ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.GetString()![prefix.Length..];

        public override void Write(
            Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
            writer.WriteStringValue(prefix + value);
    }

    internal sealed class SuffixStringConverter(string suffix) : JsonConverter<string>
    {
        public override string Read(
            ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.GetString()![..^suffix.Length];

        public override void Write(
            Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value + suffix);
    }

    internal sealed class OpaqueStringConverter : JsonConverter<string>
    {
        public override string Read(
            ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.GetString()!;

        public override void Write(
            Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value);
    }

    public sealed record OptionsSameForwardPayload(string Name);
    public sealed record OptionsSameReversePayload(string Name);
    public sealed record OptionsDifferentForwardPayload(string Name);
    public sealed record OptionsDifferentReversePayload(string Name);
    public sealed record OptionsUnknownPayload(string Name);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(OptionsSameForwardPayload))]
    internal sealed partial class OptionsSameForwardAJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(OptionsSameForwardPayload))]
    internal sealed partial class OptionsSameForwardBJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(OptionsSameReversePayload))]
    internal sealed partial class OptionsSameReverseAJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(OptionsSameReversePayload))]
    internal sealed partial class OptionsSameReverseBJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(OptionsDifferentForwardPayload))]
    internal sealed partial class OptionsDifferentForwardAJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(OptionsDifferentForwardPayload))]
    internal sealed partial class OptionsDifferentForwardBJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(OptionsDifferentReversePayload))]
    internal sealed partial class OptionsDifferentReverseAJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(OptionsDifferentReversePayload))]
    internal sealed partial class OptionsDifferentReverseBJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(OptionsUnknownPayload))]
    internal sealed partial class OptionsUnknownAJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(OptionsUnknownPayload))]
    internal sealed partial class OptionsUnknownBJsonContext : JsonSerializerContext;

    public sealed record OptionsUnknownReversePayload(string Name);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(OptionsUnknownReversePayload))]
    internal sealed partial class OptionsUnknownReverseAJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(OptionsUnknownReversePayload))]
    internal sealed partial class OptionsUnknownReverseBJsonContext : JsonSerializerContext;

    public class CustomConverterPayloadBase
    {
        public string Value { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;
    }

    public sealed class RootSameForwardPayload : CustomConverterPayloadBase;

    public sealed class RootSameReversePayload : CustomConverterPayloadBase;

    public sealed class RootDifferentForwardPayload : CustomConverterPayloadBase;

    public sealed class RootDifferentReversePayload : CustomConverterPayloadBase;

    public sealed class RootUnknownForwardPayload : CustomConverterPayloadBase;

    public sealed class RootUnknownReversePayload : CustomConverterPayloadBase;

    public sealed class PropertySameForwardPayload : CustomConverterPayloadBase;

    public sealed class PropertySameReversePayload : CustomConverterPayloadBase;

    public sealed class PropertyDifferentForwardPayload : CustomConverterPayloadBase;

    public sealed class PropertyDifferentReversePayload : CustomConverterPayloadBase;

    public sealed class PropertyUnknownForwardPayload : CustomConverterPayloadBase;

    public sealed class PropertyUnknownReversePayload : CustomConverterPayloadBase;

    internal sealed class ConverterTagA;

    internal sealed class ConverterTagB;

    internal sealed class PrefixPayloadConverter<TPayload>(string prefix)
        : JsonConverter<TPayload>
        where TPayload : CustomConverterPayloadBase, new()
    {
        public override TPayload Read(
            ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            new() { Value = reader.GetString()![prefix.Length..] };

        public override void Write(
            Utf8JsonWriter writer, TPayload value, JsonSerializerOptions options) =>
            writer.WriteStringValue(prefix + value.Value);
    }

    internal sealed class SuffixPayloadConverter<TPayload>(string suffix)
        : JsonConverter<TPayload>
        where TPayload : CustomConverterPayloadBase, new()
    {
        public override TPayload Read(
            ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            new() { Value = reader.GetString()![..^suffix.Length] };

        public override void Write(
            Utf8JsonWriter writer, TPayload value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.Value + suffix);
    }

    internal sealed class OpaquePayloadConverter<TPayload> : JsonConverter<TPayload>
        where TPayload : CustomConverterPayloadBase, new()
    {
        public override TPayload Read(
            ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            new() { Value = reader.GetString()! };

        public override void Write(
            Utf8JsonWriter writer, TPayload value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.Value);
    }

    internal sealed class ManualRootContext<TPayload, TTag> : JsonSerializerContext
        where TPayload : CustomConverterPayloadBase
    {
        private readonly JsonTypeInfo _info;

        public ManualRootContext(JsonConverter<TPayload> converter)
            : base(new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })
        {
            _info = JsonMetadataServices.CreateValueInfo<TPayload>(Options, converter);
        }

        protected override JsonSerializerOptions GeneratedSerializerOptions => Options;

        public override JsonTypeInfo GetTypeInfo(Type type) =>
            type == typeof(TPayload) ? _info : null!;
    }

    internal sealed class ManualPropertyContext<TPayload, TTag> : JsonSerializerContext
        where TPayload : CustomConverterPayloadBase, new()
    {
        private readonly JsonTypeInfo _info;

        public ManualPropertyContext(JsonConverter<string> propertyConverter)
            : base(new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })
        {
            var stringInfo = JsonMetadataServices.CreateValueInfo<string>(Options, propertyConverter);
            var property = JsonMetadataServices.CreatePropertyInfo(
                Options,
                new JsonPropertyInfoValues<string>
                {
                    IsProperty = true,
                    IsPublic = true,
                    DeclaringType = typeof(TPayload),
                    PropertyName = "Name",
                    JsonPropertyName = "name",
                    Getter = obj => ((CustomConverterPayloadBase)obj!).Name,
                    Setter = (obj, value) => ((CustomConverterPayloadBase)obj!).Name = value!,
                    PropertyTypeInfo = stringInfo,
                    Converter = propertyConverter,
                });
            _info = JsonMetadataServices.CreateObjectInfo(
                Options,
                new JsonObjectInfoValues<TPayload>
                {
                    ObjectCreator = () => new TPayload(),
                    PropertyMetadataInitializer = _ => [property],
                });
        }

        protected override JsonSerializerOptions GeneratedSerializerOptions => Options;

        public override JsonTypeInfo GetTypeInfo(Type type) =>
            type == typeof(TPayload) ? _info : null!;
    }

    public sealed record ConcurrentPayload(string Value);

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UseStringEnumConverter = true)]
    [JsonSerializable(typeof(ConcurrentPayload))]
    internal sealed partial class ConcurrentPayloadJsonContext : JsonSerializerContext;

    public sealed record MalformedPayload(string Value);

    internal sealed class MalformedPayloadContext : JsonSerializerContext
    {
        private static readonly JsonSerializerOptions SerializerOptions = new();

        public MalformedPayloadContext()
            : base(SerializerOptions)
        {
        }

        protected override JsonSerializerOptions GeneratedSerializerOptions => SerializerOptions;

        public override JsonTypeInfo GetTypeInfo(Type type) =>
            type == typeof(MalformedPayload)
                ? throw new InvalidOperationException("malformed context metadata")
                : null!;
    }

    public sealed record RegisteredPluginPayload(string Message, int Value);

    public sealed record RegisteredPluginInput(
        [property: Argument("message")] string Message);

    [Command("test.payload", Summary = "Return a module-registered payload")]
    internal sealed class RegisteredPluginCommand
        : ICommand<RegisteredPluginInput, RegisteredPluginPayload>
    {
        public Task<RegisteredPluginPayload> HandleAsync(
            RegisteredPluginInput input, IExecutionContext context, CancellationToken ct) =>
            Task.FromResult(new RegisteredPluginPayload(input.Message, 7));
    }

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UseStringEnumConverter = true)]
    [JsonSerializable(typeof(RegisteredPluginPayload))]
    internal sealed partial class RegisteredPluginPayloadJsonContext : JsonSerializerContext;

    internal sealed class RegisteredPayloadPlugin : IPlugin
    {
        public static readonly PluginId Id = new("test.payload.plugin");

        public void Configure(IPluginBuilder builder)
        {
            PayloadMetadata.Register(RegisteredPluginPayloadJsonContext.Default);
            builder.AddCommand<RegisteredPluginCommand, RegisteredPluginInput,
                RegisteredPluginPayload>();
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    public sealed record UnregisteredPluginPayload(string Message);

    public sealed record UnregisteredPluginInput(
        [property: Argument("message")] string Message);

    [Command("test.unregistered", Summary = "Return an unregistered plugin payload")]
    internal sealed class UnregisteredPluginCommand
        : ICommand<UnregisteredPluginInput, UnregisteredPluginPayload>
    {
        public Task<UnregisteredPluginPayload> HandleAsync(
            UnregisteredPluginInput input, IExecutionContext context, CancellationToken ct) =>
            Task.FromResult(new UnregisteredPluginPayload(input.Message));
    }

    internal sealed class UnregisteredPayloadPlugin : IPlugin
    {
        public static readonly PluginId Id = new("test.unregistered.plugin");

        public void Configure(IPluginBuilder builder) =>
            builder.AddCommand<UnregisteredPluginCommand, UnregisteredPluginInput,
                UnregisteredPluginPayload>();

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    [Fact]
    public void DirectContextRegistrationSerializesModulePayloadWithoutReflection()
    {
        var registration = PayloadMetadata.Register(ModulePayloadJsonContext.Default);
        registration.Should().Be(PayloadMetadataRegistration.Registered);

        PayloadJson.HasGeneratedMetadata(typeof(ModulePayload)).Should().BeTrue();
        var payload = new ModulePayload("alpha", 3, ModulePayloadMode.Fast);
        var json = PayloadJson.ToNode(payload, typeof(ModulePayload))!.ToJsonString();
        json.Should().Be("{\"name\":\"alpha\",\"count\":3,\"mode\":\"Fast\"}");
        PayloadJson.ToNode(payload)!.ToJsonString().Should().Be(json);
    }

    [Fact]
    public void MissingFirstPartyMetadataFailsClosed()
    {
        var payload = new DaemonEndpointPathInfo(
            "/runtime", "/runtime/daemon.sock", null, "/runtime/daemon.pid",
            "/runtime/daemon.lock", UsesLoopbackRecord: false);

        PayloadJson.HasGeneratedMetadata(typeof(DaemonEndpointPathInfo)).Should().BeFalse();
        var act = () => PayloadJson.ToNode(payload, typeof(DaemonEndpointPathInfo));
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*no registered source-generated JSON metadata*");
    }

    [Fact]
    public void UnregisteredExternalPayloadFallsBackAndLaterRegistrationTakesEffect()
    {
        var payload = new LateRegisteredPayload("kept");
        PayloadJson.HasGeneratedMetadata(typeof(LateRegisteredPayload)).Should().BeFalse();
        PayloadJson.ToNode(payload, typeof(LateRegisteredPayload))!.ToJsonString()
            .Should().Be("{\"value\":\"kept\"}");

        var registration = PayloadMetadata.Register(LateRegisteredPayloadJsonContext.Default);
        registration.Should().Be(PayloadMetadataRegistration.Registered);
        PayloadJson.HasGeneratedMetadata(typeof(LateRegisteredPayload)).Should().BeTrue();
        PayloadJson.ToNode(payload, typeof(LateRegisteredPayload))!.ToJsonString()
            .Should().Be("{\"value\":\"kept\"}");
    }

    [Fact]
    public void DuplicateRegistrationIsIdempotent()
    {
        PayloadMetadata.Register(DuplicatePayloadJsonContext.Default)
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(DuplicatePayloadJsonContext.Default)
            .Should().Be(PayloadMetadataRegistration.AlreadyRegistered);

        var payload = new DuplicatePayload("once");
        PayloadJson.ToNode(payload, typeof(DuplicatePayload))!.ToJsonString()
            .Should().Be("{\"value\":\"once\"}");
    }

    [Fact]
    public void ConflictingInstanceOfSameContextTypeIsRejected()
    {
        PayloadMetadata.Register(ContextInstanceConflictJsonContext.Default)
            .Should().Be(PayloadMetadataRegistration.Registered);
        var other = new ContextInstanceConflictJsonContext(new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        });

        var act = () => PayloadMetadata.Register(other);
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*already registered with incompatible options*");

        PayloadJson.ToNode(
                new ContextInstanceConflictPayload("stable"),
                typeof(ContextInstanceConflictPayload))!
            .ToJsonString().Should().Be("{\"value\":\"stable\"}");
    }

    [Fact]
    public void IncompatibleContextsForSamePayloadFailClosedInBothRegistrationOrders()
    {
        PayloadMetadata.Register(CamelConflictJsonContext.Default)
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(SnakeConflictJsonContext.Default)
            .Should().Be(PayloadMetadataRegistration.Registered);

        var act = () => PayloadJson.ToNode(
            new ConflictingPayload("Ada Lovelace"), typeof(ConflictingPayload));
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");

        PayloadMetadata.Register(SnakeReverseConflictJsonContext.Default)
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(CamelReverseConflictJsonContext.Default)
            .Should().Be(PayloadMetadataRegistration.Registered);

        var reverse = () => PayloadJson.ToNode(
            new ReverseConflictingPayload("Grace Hopper"), typeof(ReverseConflictingPayload));
        reverse.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");
    }

    [Fact]
    public void CompatibleOverlappingContextsResolveDeterministically()
    {
        PayloadMetadata.Register(CompatiblePayloadAJsonContext.Default)
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(CompatiblePayloadBJsonContext.Default)
            .Should().Be(PayloadMetadataRegistration.Registered);

        var json = PayloadJson.ToNode(new CompatiblePayload("Ada"), typeof(CompatiblePayload))!
            .ToJsonString();
        json.Should().Be("{\"firstName\":\"Ada\"}");

        PayloadMetadata.Register(SharedSurfaceOverlapJsonContext.Default)
            .Should().Be(PayloadMetadataRegistration.Registered);
        var sharedJson = PayloadJson.ToNode(
            new LauncherJavaRuntimeList([
                new LauncherJavaRuntimeView("inst-1", "managed", null, 21, null),
            ]),
            typeof(LauncherJavaRuntimeList))!.ToJsonString();
        sharedJson.Should().Contain("\"runtimes\":[{")
            .And.Contain("\"instanceId\":\"inst-1\"");

        PayloadMetadata.Register(CompatibleEnumAJsonContext.Default)
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(CompatibleEnumBJsonContext.Default)
            .Should().Be(PayloadMetadataRegistration.Registered);
        var enumJson = PayloadJson.ToNode(
            new CompatibleEnumPayload(CompatibleEnumMode.Fast, [CompatibleEnumMode.Slow]),
            typeof(CompatibleEnumPayload))!.ToJsonString();
        enumJson.Should().Be("{\"mode\":\"Fast\",\"values\":[\"Slow\"]}");

        PayloadMetadata.Register(ReverseCompatibleEnumBJsonContext.Default)
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(ReverseCompatibleEnumAJsonContext.Default)
            .Should().Be(PayloadMetadataRegistration.Registered);
        var reverseEnumJson = PayloadJson.ToNode(
            new ReverseCompatibleEnumPayload(ReverseCompatibleEnumMode.Slow),
            typeof(ReverseCompatibleEnumPayload))!.ToJsonString();
        reverseEnumJson.Should().Be("{\"mode\":\"Slow\"}");
    }

    [Fact]
    public void CollectionEnumConverterDifferencesConflictForListsArraysAndDictionariesInBothOrders()
    {
        PayloadMetadata.Register(StringEnumCollectionJsonContext.Default)
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(NumberEnumCollectionJsonContext.Default)
            .Should().Be(PayloadMetadataRegistration.Registered);

        Action listAct = () => _ = PayloadJson.ToNode(
            new CollectionEnumListPayload([CollectionEnumMode.Fast]),
            typeof(CollectionEnumListPayload));
        listAct.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");

        Action arrayAct = () => _ = PayloadJson.ToNode(
            new CollectionEnumArrayPayload([CollectionEnumMode.Fast]),
            typeof(CollectionEnumArrayPayload));
        arrayAct.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");

        Action dictionaryAct = () => _ = PayloadJson.ToNode(
            new CollectionEnumDictionaryPayload(new Dictionary<string, CollectionEnumMode>
            {
                ["key"] = CollectionEnumMode.Fast,
            }),
            typeof(CollectionEnumDictionaryPayload));
        dictionaryAct.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");

        Action enumAct = () => _ = PayloadJson.ToNode(
            CollectionEnumMode.Fast, typeof(CollectionEnumMode));
        enumAct.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");

        PayloadMetadata.Register(ReverseNumberEnumCollectionJsonContext.Default)
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(ReverseStringEnumCollectionJsonContext.Default)
            .Should().Be(PayloadMetadataRegistration.Registered);
        Action reverseAct = () => _ = PayloadJson.ToNode(
            new ReverseCollectionEnumListPayload([ReverseCollectionEnumMode.Fast]),
            typeof(ReverseCollectionEnumListPayload));
        reverseAct.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");
    }

    [Fact]
    public void PropertyLevelEffectiveEnumConverterConflicts()
    {
        PayloadMetadata.Register(StringEnumPropertyJsonContext.Default)
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(NumberEnumPropertyJsonContext.Default)
            .Should().Be(PayloadMetadataRegistration.Registered);

        Action act = () => _ = PayloadJson.ToNode(
            new PropertyEnumPayload(PropertyEnumMode.Fast),
            typeof(PropertyEnumPayload));
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");
    }

    [Fact]
    public void UnresolvedNestedMetadataFailsClosed()
    {
        PayloadMetadata.Register(NullNestedRealJsonContext.Default)
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(new NullNestedMetadataContext())
            .Should().Be(PayloadMetadataRegistration.Registered);
        Action propertyAct = () => _ = PayloadJson.ToNode(
            new NullNestedPayload("name", new NestedDetail(1)),
            typeof(NullNestedPayload));
        propertyAct.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");

        PayloadMetadata.Register(NullElementRealJsonContext.Default)
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(new NullElementMetadataContext())
            .Should().Be(PayloadMetadataRegistration.Registered);
        Action elementAct = () => _ = PayloadJson.ToNode(
            new NullElementPayload([NullElementMode.Fast]),
            typeof(NullElementPayload));
        elementAct.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");
    }

    [Fact]
    public async Task ConcurrentRegistrationIsThreadSafeAndIdempotent()
    {
        var runs = await Task.WhenAll(Enumerable.Range(0, 64).Select(_ => Task.Run(() =>
        {
            var registration = PayloadMetadata.Register(ConcurrentPayloadJsonContext.Default);
            var json = PayloadJson.ToNode(
                new ConcurrentPayload("same"), typeof(ConcurrentPayload))!.ToJsonString();
            return (registration, json);
        })));

        runs.Count(run => run.registration == PayloadMetadataRegistration.Registered)
            .Should().Be(1);
        runs.Count(run => run.registration == PayloadMetadataRegistration.AlreadyRegistered)
            .Should().Be(63);
        runs.Select(run => run.json).Should().AllBe("{\"value\":\"same\"}");
    }

    [Fact]
    public void NullAndMalformedRegistrationsFailClosed()
    {
        var nullAct = () => PayloadMetadata.Register(null!);
        nullAct.Should().Throw<ArgumentNullException>();

        var malformed = new MalformedPayloadContext();
        PayloadMetadata.Register(malformed).Should().Be(PayloadMetadataRegistration.Registered);
        var act = () => PayloadJson.ToNode(
            new MalformedPayload("broken"), typeof(MalformedPayload));
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*malformed context metadata*");
    }

    [Fact]
    public async Task RegisteredPluginPayloadSerializesThroughCliMachineEnvelope()
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (RegisteredPayloadPlugin.Id, new RegisteredPayloadPlugin(), TrustLevel.Trusted));

        PayloadJson.HasGeneratedMetadata(typeof(RegisteredPluginPayload)).Should().BeTrue(
            "plugin Configure must register its source-generated context");

        var captured = await harness.RunAsync(["--json", "payload", "hello"]);

        captured.Exit.Should().Be(0, $"stdout: {captured.Written}\nstderr: {captured.Error}");
        using var document = JsonDocument.Parse(captured.Written.Trim());
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("message").GetString().Should().Be("hello");
        data.GetProperty("value").GetInt32().Should().Be(7);
    }

    [Fact]
    public async Task UnregisteredPluginPayloadDoesNotGainGeneratedMetadata()
    {
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (UnregisteredPayloadPlugin.Id, new UnregisteredPayloadPlugin(), TrustLevel.Trusted));

        PayloadJson.HasGeneratedMetadata(typeof(UnregisteredPluginPayload)).Should().BeFalse(
            "only an explicit module or plugin registration may add generated metadata");

        var captured = await harness.RunAsync(["--json", "unregistered", "hello"]);
        captured.Exit.Should().Be(0, $"stdout: {captured.Written}\nstderr: {captured.Error}");
        using var document = JsonDocument.Parse(captured.Written.Trim());
        document.RootElement.GetProperty("data").GetProperty("message").GetString()
            .Should().Be("hello");
    }

    [Fact]
    public void CustomOptionsConvertersConflictInBothRegistrationOrders()
    {
        PayloadMetadata.Register(new OptionsSameForwardAJsonContext(
                OptionsWith(new PrefixStringConverter("a"))))
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(new OptionsSameForwardBJsonContext(
                OptionsWith(new PrefixStringConverter("b"))))
            .Should().Be(PayloadMetadataRegistration.Registered);
        Action sameForward = () => _ = PayloadJson.ToNode(
            new OptionsSameForwardPayload("x"), typeof(OptionsSameForwardPayload));
        sameForward.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");

        PayloadMetadata.Register(new OptionsSameReverseBJsonContext(
                OptionsWith(new PrefixStringConverter("b"))))
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(new OptionsSameReverseAJsonContext(
                OptionsWith(new PrefixStringConverter("a"))))
            .Should().Be(PayloadMetadataRegistration.Registered);
        Action sameReverse = () => _ = PayloadJson.ToNode(
            new OptionsSameReversePayload("x"), typeof(OptionsSameReversePayload));
        sameReverse.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");

        PayloadMetadata.Register(new OptionsDifferentForwardAJsonContext(
                OptionsWith(new PrefixStringConverter("a"))))
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(new OptionsDifferentForwardBJsonContext(
                OptionsWith(new SuffixStringConverter("!"))))
            .Should().Be(PayloadMetadataRegistration.Registered);
        Action differentForward = () => _ = PayloadJson.ToNode(
            new OptionsDifferentForwardPayload("x"), typeof(OptionsDifferentForwardPayload));
        differentForward.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");

        PayloadMetadata.Register(new OptionsDifferentReverseBJsonContext(
                OptionsWith(new SuffixStringConverter("!"))))
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(new OptionsDifferentReverseAJsonContext(
                OptionsWith(new PrefixStringConverter("a"))))
            .Should().Be(PayloadMetadataRegistration.Registered);
        Action differentReverse = () => _ = PayloadJson.ToNode(
            new OptionsDifferentReversePayload("x"), typeof(OptionsDifferentReversePayload));
        differentReverse.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");
    }

    [Fact]
    public void CustomRootConvertersConflictInBothRegistrationOrders()
    {
        PayloadMetadata.Register(new ManualRootContext<RootSameForwardPayload, ConverterTagA>(
                new PrefixPayloadConverter<RootSameForwardPayload>("a")))
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(new ManualRootContext<RootSameForwardPayload, ConverterTagB>(
                new PrefixPayloadConverter<RootSameForwardPayload>("b")))
            .Should().Be(PayloadMetadataRegistration.Registered);
        Action sameForward = () => _ = PayloadJson.ToNode(
            new RootSameForwardPayload { Value = "x" }, typeof(RootSameForwardPayload));
        sameForward.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");

        PayloadMetadata.Register(new ManualRootContext<RootSameReversePayload, ConverterTagA>(
                new PrefixPayloadConverter<RootSameReversePayload>("b")))
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(new ManualRootContext<RootSameReversePayload, ConverterTagB>(
                new PrefixPayloadConverter<RootSameReversePayload>("a")))
            .Should().Be(PayloadMetadataRegistration.Registered);
        Action sameReverse = () => _ = PayloadJson.ToNode(
            new RootSameReversePayload { Value = "x" }, typeof(RootSameReversePayload));
        sameReverse.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");

        PayloadMetadata.Register(new ManualRootContext<RootDifferentForwardPayload, ConverterTagA>(
                new PrefixPayloadConverter<RootDifferentForwardPayload>("a")))
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(new ManualRootContext<RootDifferentForwardPayload, ConverterTagB>(
                new SuffixPayloadConverter<RootDifferentForwardPayload>("!")))
            .Should().Be(PayloadMetadataRegistration.Registered);
        Action differentForward = () => _ = PayloadJson.ToNode(
            new RootDifferentForwardPayload { Value = "x" },
            typeof(RootDifferentForwardPayload));
        differentForward.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");

        PayloadMetadata.Register(new ManualRootContext<RootDifferentReversePayload, ConverterTagA>(
                new SuffixPayloadConverter<RootDifferentReversePayload>("!")))
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(new ManualRootContext<RootDifferentReversePayload, ConverterTagB>(
                new PrefixPayloadConverter<RootDifferentReversePayload>("a")))
            .Should().Be(PayloadMetadataRegistration.Registered);
        Action differentReverse = () => _ = PayloadJson.ToNode(
            new RootDifferentReversePayload { Value = "x" },
            typeof(RootDifferentReversePayload));
        differentReverse.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");
    }

    [Fact]
    public void CustomPropertyConvertersConflictInBothRegistrationOrders()
    {
        PayloadMetadata.Register(new ManualPropertyContext<PropertySameForwardPayload, ConverterTagA>(
                new PrefixStringConverter("a")))
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(new ManualPropertyContext<PropertySameForwardPayload, ConverterTagB>(
                new PrefixStringConverter("b")))
            .Should().Be(PayloadMetadataRegistration.Registered);
        Action sameForward = () => _ = PayloadJson.ToNode(
            new PropertySameForwardPayload { Name = "x" },
            typeof(PropertySameForwardPayload));
        sameForward.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");

        PayloadMetadata.Register(new ManualPropertyContext<PropertySameReversePayload, ConverterTagA>(
                new PrefixStringConverter("b")))
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(new ManualPropertyContext<PropertySameReversePayload, ConverterTagB>(
                new PrefixStringConverter("a")))
            .Should().Be(PayloadMetadataRegistration.Registered);
        Action sameReverse = () => _ = PayloadJson.ToNode(
            new PropertySameReversePayload { Name = "x" },
            typeof(PropertySameReversePayload));
        sameReverse.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");

        PayloadMetadata.Register(new ManualPropertyContext<PropertyDifferentForwardPayload, ConverterTagA>(
                new PrefixStringConverter("a")))
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(new ManualPropertyContext<PropertyDifferentForwardPayload, ConverterTagB>(
                new SuffixStringConverter("!")))
            .Should().Be(PayloadMetadataRegistration.Registered);
        Action differentForward = () => _ = PayloadJson.ToNode(
            new PropertyDifferentForwardPayload { Name = "x" },
            typeof(PropertyDifferentForwardPayload));
        differentForward.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");

        PayloadMetadata.Register(new ManualPropertyContext<PropertyDifferentReversePayload, ConverterTagA>(
                new SuffixStringConverter("!")))
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(new ManualPropertyContext<PropertyDifferentReversePayload, ConverterTagB>(
                new PrefixStringConverter("a")))
            .Should().Be(PayloadMetadataRegistration.Registered);
        Action differentReverse = () => _ = PayloadJson.ToNode(
            new PropertyDifferentReversePayload { Name = "x" },
            typeof(PropertyDifferentReversePayload));
        differentReverse.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");
    }

    [Fact]
    public void UnresolvedUnknownConvertersFailClosedInBothRegistrationOrders()
    {
        PayloadMetadata.Register(new OptionsUnknownAJsonContext(
                OptionsWith(new OpaqueStringConverter())))
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(new OptionsUnknownBJsonContext(
                OptionsWith(new OpaqueStringConverter())))
            .Should().Be(PayloadMetadataRegistration.Registered);
        Action optionsAct = () => _ = PayloadJson.ToNode(
            new OptionsUnknownPayload("x"), typeof(OptionsUnknownPayload));
        optionsAct.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");

        PayloadMetadata.Register(new OptionsUnknownReverseBJsonContext(
                OptionsWith(new OpaqueStringConverter())))
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(new OptionsUnknownReverseAJsonContext(
                OptionsWith(new OpaqueStringConverter())))
            .Should().Be(PayloadMetadataRegistration.Registered);
        Action optionsReverseAct = () => _ = PayloadJson.ToNode(
            new OptionsUnknownReversePayload("x"), typeof(OptionsUnknownReversePayload));
        optionsReverseAct.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");

        PayloadMetadata.Register(new ManualRootContext<RootUnknownForwardPayload, ConverterTagA>(
                new OpaquePayloadConverter<RootUnknownForwardPayload>()))
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(new ManualRootContext<RootUnknownForwardPayload, ConverterTagB>(
                new OpaquePayloadConverter<RootUnknownForwardPayload>()))
            .Should().Be(PayloadMetadataRegistration.Registered);
        Action rootForward = () => _ = PayloadJson.ToNode(
            new RootUnknownForwardPayload { Value = "x" }, typeof(RootUnknownForwardPayload));
        rootForward.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");

        PayloadMetadata.Register(new ManualRootContext<RootUnknownReversePayload, ConverterTagA>(
                new OpaquePayloadConverter<RootUnknownReversePayload>()))
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(new ManualRootContext<RootUnknownReversePayload, ConverterTagB>(
                new OpaquePayloadConverter<RootUnknownReversePayload>()))
            .Should().Be(PayloadMetadataRegistration.Registered);
        Action rootReverse = () => _ = PayloadJson.ToNode(
            new RootUnknownReversePayload { Value = "x" }, typeof(RootUnknownReversePayload));
        rootReverse.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");

        PayloadMetadata.Register(new ManualPropertyContext<PropertyUnknownForwardPayload, ConverterTagA>(
                new OpaqueStringConverter()))
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(new ManualPropertyContext<PropertyUnknownForwardPayload, ConverterTagB>(
                new OpaqueStringConverter()))
            .Should().Be(PayloadMetadataRegistration.Registered);
        Action propertyForward = () => _ = PayloadJson.ToNode(
            new PropertyUnknownForwardPayload { Name = "x" },
            typeof(PropertyUnknownForwardPayload));
        propertyForward.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");

        PayloadMetadata.Register(new ManualPropertyContext<PropertyUnknownReversePayload, ConverterTagA>(
                new OpaqueStringConverter()))
            .Should().Be(PayloadMetadataRegistration.Registered);
        PayloadMetadata.Register(new ManualPropertyContext<PropertyUnknownReversePayload, ConverterTagB>(
                new OpaqueStringConverter()))
            .Should().Be(PayloadMetadataRegistration.Registered);
        Action propertyReverse = () => _ = PayloadJson.ToNode(
            new PropertyUnknownReversePayload { Name = "x" },
            typeof(PropertyUnknownReversePayload));
        propertyReverse.Should().Throw<InvalidOperationException>()
            .WithMessage("*conflicts between registered contexts*");
    }

    [Fact]
    public void FirstPartySharedPayloadContextCoversModuleReturnedSurfaceRecords()
    {
        var types = new[]
        {
            typeof(LauncherInstallPlanView),
            typeof(LauncherInstallResult),
            typeof(LauncherInstanceList),
            typeof(LauncherInstanceView),
            typeof(LauncherLaunchResult),
            typeof(LauncherLoaderVersionList),
            typeof(LauncherLoaderVersionView),
            typeof(LauncherModList),
            typeof(LauncherModSearchResult),
            typeof(LauncherPlayView),
            typeof(LauncherVersionList),
            typeof(LauncherVersionView),
            typeof(LauncherJavaInstallView),
            typeof(LauncherJavaRuntimeList),
            typeof(LauncherJavaRuntimeView),
            typeof(LauncherPackExportView),
            typeof(LauncherPackImportView),
            typeof(LauncherPackView),
            typeof(LauncherSaveSnapshotList),
            typeof(LauncherSnapshotDeleteView),
            typeof(LauncherSnapshotList),
            typeof(LauncherSnapshotRestoreView),
            typeof(LauncherSnapshotView),
            typeof(LauncherStoreCollectionView),
            typeof(LocalGameActionResult),
            typeof(LocalGameStatus),
            typeof(PrefixToolResult),
            typeof(LibraryExport),
            typeof(LibraryImportEntry),
            typeof(LibraryImportResult),
        };

        foreach (var type in types)
        {
            PayloadJson.HasGeneratedMetadata(type).Should().BeTrue(
                $"{type.FullName} is a shared first-party payload returned by modules and must "
                + "have built-in source-generated metadata");
        }

        var json = PayloadJson.ToNode(
            new LauncherJavaRuntimeList([
                new LauncherJavaRuntimeView("inst-1", "managed", "/jdk/bin/java", 21, null),
            ]),
            typeof(LauncherJavaRuntimeList))!.ToJsonString();
        json.Should().Contain("\"runtimes\"")
            .And.Contain("\"instanceId\":\"inst-1\"")
            .And.Contain("\"requiredMajor\":21");
    }

    [Fact]
    public void RegistrationSeamAndSharedContextStaySourceGeneratedAndReflectionFree()
    {
        var root = RepoRoot();
        var seam = File.ReadAllText(
            Path.Combine(root, "src", "Re.Product", "PayloadMetadata.cs"));
        seam.Should().Contain("Register(JsonSerializerContext context)");
        seam.Should().Contain("Resolve(Type type)");
        foreach (var forbidden in new[]
                 {
                     "System.Reflection", "GetMethod", "GetProperty", "GetField",
                     "GetCustomAttribute", "Activator", "Assembly.Load", "Type.GetType",
                     "InvokeMember", "DynamicMethod", "GetTypeInfo(\"", "Enum.GetNames",
                     "Enum.GetValues",
                 })
        {
            seam.Should().NotContain(forbidden, $"the public registration seam must not use {forbidden}");
        }

        foreach (Match match in Regex.Matches(seam, @"JsonSerializer\.\w+"))
        {
            var window = seam.Substring(match.Index, Math.Min(240, seam.Length - match.Index));
            window.Should().Contain("info",
                $"the registration seam must pass explicit source-generated metadata at {match.Value}");
        }

        var serializer = File.ReadAllText(
            Path.Combine(root, "src", "Re.Product", "PayloadJson.cs"));
        serializer.Should().Contain("PayloadMetadata.Resolve(type)");
        serializer.Should().NotContain("JsonSerializer.SerializeToNode(value, typeof");

        var shared = File.ReadAllText(
            Path.Combine(root, "src", "Re.Product", "SharedPayloadJsonContext.cs"));
        shared.Should().Contain("PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase")
            .And.Contain("UseStringEnumConverter = true");
        foreach (var type in new[]
                 {
                     "LauncherJavaRuntimeList", "LauncherPackView", "LauncherSnapshotList",
                     "LauncherStoreCollectionView", "LauncherInstallPlanView",
                     "LauncherVersionList", "LauncherPlayView", "LibraryExport",
                     "LocalGameStatus", "LibraryImportResult", "PrefixToolResult",
                 })
        {
            shared.Should().Contain($"JsonSerializable(typeof({type}))");
        }

        var cliContext = File.ReadAllText(
            Path.Combine(root, "src", "Re.Cli", "Presentation", "ReCliJsonContext.cs"));
        foreach (var duplicate in new[]
                 {
                     "LauncherJavaRuntimeList", "LauncherPackView", "LauncherSnapshotList",
                     "LauncherStoreCollectionView", "LauncherInstallPlanView",
                     "LauncherVersionList", "LibraryExport", "LocalGameStatus",
                 })
        {
            cliContext.Should().NotContain(
                $"JsonSerializable(typeof({duplicate}))",
                $"{duplicate} is already covered by the shared product payload context");
        }
    }

    private static JsonSerializerOptions OptionsWith(JsonConverter converter)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };
        options.Converters.Add(converter);
        return options;
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "rook.slnx")))
                return directory.FullName;
            directory = directory.Parent;
        }

        throw new InvalidOperationException("Repository root not found.");
    }
}
