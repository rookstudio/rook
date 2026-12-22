using System.Text.Json.Serialization;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon.Protocol;

/// <summary>Closed typed union of every registered <see cref="OperationResultContracts"/>
/// terminal result. The JSON discriminator is the contract id suffix, so an unknown contract
/// remains an explicit gap rather than an untyped string payload on the wire.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(GameTargetValue), "game-target")]
[JsonDerivedType(typeof(GameTargetCheckpointValue), "game-target-checkpoint")]
[JsonDerivedType(typeof(GameTargetCheckpointRestoreValue), "game-target-checkpoint-restore")]
[JsonDerivedType(typeof(LaunchOutcomeValue), "launch-outcome")]
[JsonDerivedType(typeof(ContentApplyOutcomeValue), "content-apply-outcome")]
[JsonDerivedType(typeof(ContentDeploymentResultValue), "content-deployment-result")]
[JsonDerivedType(typeof(ContentDeploymentIngestResultValue), "content-deployment-ingest-result")]
[JsonDerivedType(typeof(ContentPackResultValue), "content-pack-result")]
[JsonDerivedType(typeof(ContentUpdateResultValue), "content-update-result")]
[JsonDerivedType(typeof(ContentUpdateCheckOutcomeValue), "content-update-check-outcome")]
[JsonDerivedType(typeof(AccountLoginOutcomeValue), "account-login-outcome")]
[JsonDerivedType(typeof(AccountRefreshOutcomeValue), "account-refresh-outcome")]
[JsonDerivedType(typeof(AccountRemoveOutcomeValue), "account-remove-outcome")]
[JsonDerivedType(typeof(ModuleInstallOutcomeValue), "module-install-outcome")]
[JsonDerivedType(typeof(ModuleUnsandboxedOutcomeValue), "module-unsandboxed-outcome")]
[JsonDerivedType(typeof(Int32Value), "int32")]
[JsonDerivedType(typeof(Int64Value), "int64")]
[JsonDerivedType(typeof(BooleanValue), "boolean")]
[JsonDerivedType(typeof(StringValue), "string")]
public abstract record OperationResultValue;

/// <summary>Typed game target result.</summary>
public sealed record GameTargetValue([property: JsonRequired] GameTarget Value) : OperationResultValue;

/// <summary>Typed game target checkpoint result.</summary>
public sealed record GameTargetCheckpointValue(
    [property: JsonRequired] GameTargetCheckpoint Value) : OperationResultValue;

/// <summary>Typed game target checkpoint restore result.</summary>
public sealed record GameTargetCheckpointRestoreValue(
    [property: JsonRequired] GameTargetCheckpointRestore Value) : OperationResultValue;

/// <summary>Typed launch outcome result.</summary>
public sealed record LaunchOutcomeValue([property: JsonRequired] LaunchOutcome Value) : OperationResultValue;

/// <summary>Typed content apply outcome result.</summary>
public sealed record ContentApplyOutcomeValue(
    [property: JsonRequired] ContentApplyOutcome Value) : OperationResultValue;

/// <summary>Typed content deployment result.</summary>
public sealed record ContentDeploymentResultValue(
    [property: JsonRequired] ContentDeploymentResult Value) : OperationResultValue;

/// <summary>Typed content deployment ingest result.</summary>
public sealed record ContentDeploymentIngestResultValue(
    [property: JsonRequired] ContentDeploymentIngestResult Value) : OperationResultValue;

/// <summary>Typed content pack result.</summary>
public sealed record ContentPackResultValue(
    [property: JsonRequired] ContentPackResult Value) : OperationResultValue;

/// <summary>Typed content update result.</summary>
public sealed record ContentUpdateResultValue(
    [property: JsonRequired] ContentUpdateResult Value) : OperationResultValue;

/// <summary>Typed content update check outcome result.</summary>
public sealed record ContentUpdateCheckOutcomeValue(
    [property: JsonRequired] ContentUpdateCheckOutcome Value) : OperationResultValue;

/// <summary>Typed account login outcome result.</summary>
public sealed record AccountLoginOutcomeValue(
    [property: JsonRequired] AccountLoginOutcome Value) : OperationResultValue;

/// <summary>Typed account refresh outcome result.</summary>
public sealed record AccountRefreshOutcomeValue(
    [property: JsonRequired] AccountRefreshOutcome Value) : OperationResultValue;

/// <summary>Typed account removal outcome result.</summary>
public sealed record AccountRemoveOutcomeValue(
    [property: JsonRequired] AccountRemoveOutcome Value) : OperationResultValue;

/// <summary>Typed module install outcome result.</summary>
public sealed record ModuleInstallOutcomeValue(
    [property: JsonRequired] ModuleInstallOutcome Value) : OperationResultValue;

/// <summary>Typed unsandboxed grant/revocation outcome result.</summary>
public sealed record ModuleUnsandboxedOutcomeValue(
    [property: JsonRequired] ModuleUnsandboxedOutcome Value) : OperationResultValue;

/// <summary>Typed 32-bit integer result.</summary>
public sealed record Int32Value([property: JsonRequired] int Value) : OperationResultValue;

/// <summary>Typed 64-bit integer result.</summary>
public sealed record Int64Value([property: JsonRequired] long Value) : OperationResultValue;

/// <summary>Typed boolean result.</summary>
public sealed record BooleanValue([property: JsonRequired] bool Value) : OperationResultValue;

/// <summary>Typed string result.</summary>
public sealed record StringValue([property: JsonRequired] string Value) : OperationResultValue;
