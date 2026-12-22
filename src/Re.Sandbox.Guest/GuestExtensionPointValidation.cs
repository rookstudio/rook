using System.Text;
using System.Text.Json;
using Re.Abi;
using Re.Host;

namespace Re.Sandbox.Guest;

/// <summary>Validation for the module-defined contract extension-point lane crossing the guest
/// boundary. Every check is shape and bound based; no point id or operation id is allowlisted.</summary>
internal static class GuestExtensionPointValidation
{
    internal static string? ValidatePlugin(GuestPluginSnapshot plugin)
    {
        if (plugin is null)
            return "plugin snapshot is missing";
        if (!ExtensionContractValidation.IsValidPluginId(
                new PluginId(plugin.Id ?? string.Empty)))
        {
            return $"plugin id '{plugin.Id}' is not a bounded stable id";
        }
        if (plugin.ContractPoints is null)
            return "plugin contract point declarations are missing";
        if (plugin.ContractContributions is null)
            return "plugin contract contributions are missing";
        if (plugin.ContractPoints.Count > ExtensionContractRules.MaxPointsPerPlugin)
            return $"plugin declares more than {ExtensionContractRules.MaxPointsPerPlugin} contract points";
        if (plugin.ContractContributions.Count > ExtensionContractRules.MaxContributionsPerPlugin)
            return $"plugin declares more than {ExtensionContractRules.MaxContributionsPerPlugin} "
                + "contract contributions";

        var pointIds = new HashSet<string>(StringComparer.Ordinal);
        var declaredPoints = new HashSet<string>(StringComparer.Ordinal);
        foreach (var declaration in plugin.ContractPoints)
        {
            if (declaration is null)
                return "plugin contract point declaration is missing";
            if (ValidatePoint(declaration) is { } pointError)
                return pointError;
            if (!declaredPoints.Add(declaration.Point))
                return $"plugin declares contract point '{declaration.Point}' more than once";
            pointIds.Add(declaration.Point);
        }

        var contributionKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var contribution in plugin.ContractContributions)
        {
            if (contribution is null)
                return "plugin contract contribution is missing";
            if (ValidateContributionForPlugin(plugin.Id ?? string.Empty, contribution)
                is { } contributionError)
            {
                return contributionError;
            }
            var key = contribution.Point + "\0" + contribution.Key;
            if (!contributionKeys.Add(key))
            {
                return $"plugin declares contract contribution '{contribution.Key}' on point "
                    + $"'{contribution.Point}' more than once";
            }
        }

        return null;
    }

    internal static string? ValidateModule(IReadOnlyList<GuestPluginSnapshot> plugins)
    {
        if (plugins is null)
            return "module plugin snapshots are missing";
        var pluginIds = new HashSet<string>(StringComparer.Ordinal);
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        var totalPoints = 0;
        var totalContributions = 0;
        foreach (var plugin in plugins)
        {
            if (plugin is null)
                return "module declares a missing plugin snapshot";
            if (ValidatePlugin(plugin) is { } pluginError)
                return pluginError;
            var pluginId = plugin.Id ?? string.Empty;
            if (!pluginIds.Add(pluginId))
                return $"module declares plugin id '{pluginId}' more than once";
            totalPoints += plugin.ContractPoints.Count;
            totalContributions += plugin.ContractContributions.Count;
            if (totalPoints > ExtensionContractRules.MaxPointsPerModule)
            {
                return $"module declares more than {ExtensionContractRules.MaxPointsPerModule} "
                    + "contract extension points";
            }
            if (totalContributions > ExtensionContractRules.MaxContributionsPerModule)
            {
                return $"module declares more than "
                    + $"{ExtensionContractRules.MaxContributionsPerModule} contract contributions";
            }
            foreach (var declaration in plugin.ContractPoints)
            {
                if (owners.TryGetValue(declaration.Point, out var owner))
                {
                    return $"contract point '{declaration.Point}' is declared by both plugin "
                        + $"'{owner}' and plugin '{pluginId}'";
                }
                owners[declaration.Point] = pluginId;
            }
        }
        return null;
    }

    internal static string? ValidatePointDescriptor(
        string? point,
        string? contractId,
        int version,
        string? digest,
        IReadOnlyList<string>? operations,
        ExtensionPointPolicy? policy)
    {
        if (!ExtensionContractRules.IsValidPointId(new ExtensionPointId(point ?? string.Empty)))
            return "contract point id is not a bounded stable id";
        if (!ExtensionContractRules.IsValidName(contractId))
            return $"contract point '{point}' contract id is not a bounded stable name";
        if (version <= 0)
            return $"contract point '{point}' contract version must be positive";
        if (!ExtensionContractRules.IsValidDigest(digest))
            return $"contract point '{point}' digest is not a bounded token";
        if (operations is null
            || operations.Count == 0
            || operations.Count > ExtensionContractRules.MaxOperations)
        {
            return $"contract point '{point}' must declare between 1 and "
                + $"{ExtensionContractRules.MaxOperations} operations";
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var operation in operations)
        {
            if (!ExtensionContractRules.IsValidName(operation))
                return $"contract point '{point}' declares an invalid operation id";
            if (!seen.Add(operation))
                return $"contract point '{point}' declares operation '{operation}' more than once";
        }
        if (policy is null
            || !Enum.IsDefined(policy.Cardinality)
            || !Enum.IsDefined(policy.Ordering)
            || !Enum.IsDefined(policy.Conflict)
            || !Enum.IsDefined(policy.MinimumTrust)
            || !Enum.IsDefined(policy.Wire))
        {
            return $"contract point '{point}' has an invalid policy";
        }
        return null;
    }

    internal static string? ValidatePoint(GuestContractPointDeclaration declaration) =>
        ValidatePointDescriptor(
            declaration.Point,
            declaration.ContractId,
            declaration.Version,
            declaration.Digest,
            declaration.Operations,
            declaration.Policy);

    internal static string? ValidateContribution(GuestContractContribution contribution)
    {
        if (contribution is null)
            return "contract contribution is missing";
        if (!ExtensionContractRules.IsValidPointId(
                new ExtensionPointId(contribution.Point ?? string.Empty)))
        {
            return "contract contribution point id is not a bounded stable id";
        }
        if (!ExtensionContractValidation.IsValidContributionKey(contribution.Key))
            return $"contract contribution on '{contribution.Point}' has an invalid key";
        if (!ExtensionContractValidation.IsValidDescription(contribution.Description))
            return $"contract contribution '{contribution.Key}' has an invalid description";
        if (ValidateDescriptor(contribution.Descriptor, out var error) is false)
        {
            return $"contract contribution '{contribution.Key}' descriptor is invalid: {error}";
        }
        return null;
    }

    internal static string? ValidateContributionForPlugin(
        string pluginId, GuestContractContribution contribution)
    {
        if (!ExtensionContractValidation.IsValidPluginId(new PluginId(pluginId ?? string.Empty)))
            return $"contract contribution source plugin id '{pluginId}' is not a bounded stable id";
        if (ValidateContribution(contribution) is { } error)
            return error;
        if (!ExtensionContractValidation.TryDeriveContributionId(
                new PluginId(pluginId ?? string.Empty), contribution.Key, out _, out var idError))
        {
            return idError;
        }
        return null;
    }

    internal static bool ValidateDescriptor(string? descriptor, out string? error)
    {
        if (string.IsNullOrEmpty(descriptor))
        {
            error = "descriptor is empty";
            return false;
        }
        int byteCount;
        try
        {
            byteCount = Encoding.UTF8.GetByteCount(descriptor);
        }
        catch (EncoderFallbackException)
        {
            error = "descriptor is not valid UTF-8";
            return false;
        }
        if (byteCount > ExtensionContractRules.MaxDescriptorBytes)
        {
            error = $"descriptor exceeds {ExtensionContractRules.MaxDescriptorBytes} bytes";
            return false;
        }
        try
        {
            using var document = GuestJson.ParseStrict(
                descriptor,
                ExtensionContractRules.MaxDescriptorBytes,
                maxDepth: 32);
            if (GuestJson.FindDuplicateProperty(document.RootElement) is not null)
            {
                error = "descriptor contains a duplicate property";
                return false;
            }
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "descriptor must be a JSON object";
                return false;
            }
        }
        catch (JsonException)
        {
            error = "descriptor is not valid strict JSON";
            return false;
        }
        error = null;
        return true;
    }
}
