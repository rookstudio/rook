namespace Re.Abi;

/// <summary>Identifies a plugin instance. Convention: reverse-DNS, lower-case, dots and hyphens
/// only (e.g. <c>acme.minecraft</c>). In production the value comes from the plugin manifest.</summary>
public readonly record struct PluginId(string Value);

/// <summary>Identifies an extension point. Convention: <c>owner/name</c> (e.g.
/// <c>acme.minecraft/loader.provider</c>). Address-based, never interface-matching.</summary>
public readonly record struct ExtensionPointId(string Value);

/// <summary>Identifies a command (e.g. <c>instance.create</c>).</summary>
public readonly record struct CommandId(string Value);

/// <summary>Address of a stored entity. Deliberately opaque to the ABI so the component store
/// stays game-agnostic: the bridge between <c>Kind</c> and domain meaning lives in a
/// contract package, not here.</summary>
public readonly record struct EntityRef(string Kind, string Id);

/// <summary>Identifies a background job.</summary>
public readonly record struct JobId(string Value);

/// <summary>Opaque handle to a stored secret. The value is never handed to a plugin.</summary>
public readonly record struct SecretRef(string Value);

/// <summary>Identifies a permission, expressed in reverse-DNS (e.g. <c>re.process.spawn</c>).</summary>
public readonly record struct PermissionId(string Value);