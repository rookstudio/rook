using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using Re.Abi;
using Re.Product;

var options = Options.Parse(args);
if (options.Error is { Length: > 0 } error)
{
    Console.Error.WriteLine(error);
    return 2;
}

var assemblies = LoadAssemblies();
var moduleError = LoadModuleAssemblies(options.ModuleDirectories, assemblies, out var moduleAssemblies);
if (moduleError is { Length: > 0 })
{
    Console.Error.WriteLine(moduleError);
    return 1;
}
var types = assemblies
    .Concat(moduleAssemblies)
    .SelectMany(Loadable)
    .GroupBy(type => type.FullName, StringComparer.Ordinal)
    .Select(group => group.First())
    .OrderBy(type => type.FullName, StringComparer.Ordinal)
    .ToArray();

var declared = new SortedDictionary<string, Type>(StringComparer.Ordinal);
foreach (var type in types)
{
    var payload = type.GetCustomAttribute<PayloadAttribute>()?.PayloadType;
    if (payload is null)
        continue;

    if (declared.TryGetValue(payload.Name, out var existing) && existing != payload)
    {
        Console.Error.WriteLine(
            $"payload name '{payload.Name}' is claimed by both '{Describe(existing)}' "
            + $"and '{Describe(payload)}'");
        return 1;
    }
    declared[payload.Name] = payload;
}

static string Describe(Type type) => type.FullName ?? type.Name;

if (declared.Count == 0)
{
    Console.Error.WriteLine("no command declares a typed payload");
    return 1;
}

var models = CollectModels(declared.Values);
var dart = EmitDart(declared, models);
var schema = EmitSchema(declared, models);

if (options.Check)
{
    var dartChanged = Compare(options.DartPath, dart);
    var schemaChanged = Compare(options.SchemaPath, schema);
    if (dartChanged || schemaChanged)
    {
        if (dartChanged)
            Console.Error.WriteLine($"out of date: {options.DartPath}");
        if (schemaChanged)
            Console.Error.WriteLine($"out of date: {options.SchemaPath}");
        Console.Error.WriteLine("run scripts/check-gui-payloads.sh --write to regenerate");
        return 1;
    }
    Console.WriteLine(
        $"payload contracts OK: {declared.Count} roots, {models.Count} models");
    return 0;
}

Write(options.DartPath, dart);
Write(options.SchemaPath, schema);
Console.WriteLine(
    $"wrote {declared.Count} payload roots, {models.Count} models");
return 0;

static Assembly[] LoadAssemblies()
{
    var result = new List<Assembly>();
    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var path in Directory.GetFiles(AppContext.BaseDirectory, "*.dll"))
    {
        try
        {
            var name = AssemblyName.GetAssemblyName(path);
            if (name.Name is not { Length: > 0 } assemblyName || !seen.Add(assemblyName))
                continue;
            result.Add(Assembly.LoadFrom(path));
        }
        catch (BadImageFormatException)
        {
            // Native dependency; not a managed payload assembly.
        }
        catch (FileLoadException)
        {
            // Already loaded from the same path through the default context.
        }
    }
    return [.. result];
}

static string? LoadModuleAssemblies(
    IReadOnlyList<string> directories,
    IEnumerable<Assembly> baseAssemblies,
    out List<Assembly> loadedModules)
{
    loadedModules = [];
    if (directories.Count == 0)
        return null;

    var ordered = directories
        .Select(Path.GetFullPath)
        .Distinct(StringComparer.Ordinal)
        .OrderBy(path => path, StringComparer.Ordinal)
        .ToArray();
    var probes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var directory in ordered)
    {
        if (!Directory.Exists(directory))
            return $"module directory does not exist: {directory}";
        foreach (var path in Directory.GetFiles(directory, "*.dll"))
        {
            try
            {
                var name = AssemblyName.GetAssemblyName(path).Name;
                if (name is { Length: > 0 })
                    probes.TryAdd(name, path);
            }
            catch (BadImageFormatException)
            {
                // Native dependency; not a managed reference.
            }
            catch (FileLoadException)
            {
                // Already represented by an assembly with the same identity.
            }
        }
    }

    var loadedByName = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
    foreach (var assembly in baseAssemblies)
    {
        if (assembly.GetName().Name is { Length: > 0 } name)
            loadedByName.TryAdd(name, assembly);
    }
    foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
    {
        if (assembly.GetName().Name is { Length: > 0 } name)
            loadedByName.TryAdd(name, assembly);
    }

    AssemblyLoadContext.Default.Resolving += (context, name) =>
    {
        if (name.Name is { Length: > 0 } simple && probes.TryGetValue(simple, out var path))
        {
            if (loadedByName.TryGetValue(simple, out var existing))
                return existing;
            var resolved = context.LoadFromAssemblyPath(path);
            loadedByName[simple] = resolved;
            return resolved;
        }
        return null;
    };

    var moduleIds = new HashSet<string>(StringComparer.Ordinal);
    var moduleAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var directory in ordered)
    {
        var manifestPath = Path.Combine(directory, "module.json");
        if (!File.Exists(manifestPath))
            return $"module directory has no module.json: {directory}";
        JsonDocument manifest;
        try
        {
            manifest = JsonDocument.Parse(File.ReadAllBytes(manifestPath));
        }
        catch (JsonException exception)
        {
            return $"{manifestPath}: invalid JSON: {exception.Message}";
        }
        using (manifest)
        {
            var root = manifest.RootElement;
            var id = root.TryGetProperty("id", out var idValue) ? idValue.GetString() : null;
            var assemblyName = root.TryGetProperty("assembly", out var assemblyValue)
                ? assemblyValue.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(assemblyName))
                return $"{manifestPath}: module manifest needs id and assembly";
            if (!moduleIds.Add(id))
                return $"{manifestPath}: module id '{id}' is duplicated in the module set";
            var assemblyPath = Path.Combine(directory, assemblyName);
            if (!File.Exists(assemblyPath))
                return $"{manifestPath}: declared assembly '{assemblyName}' was not found";
            var name = AssemblyName.GetAssemblyName(assemblyPath);
            var simpleName = name.Name;
            if (string.IsNullOrWhiteSpace(simpleName))
                return $"module '{id}' has an unnamed assembly at '{assemblyPath}'";
            if (!moduleAssemblies.Add(simpleName))
                return $"{manifestPath}: assembly '{simpleName}' is declared by more than one module";
            if (loadedByName.TryGetValue(simpleName, out var existing))
            {
                loadedModules.Add(existing);
                continue;
            }
            var loaded = Assembly.LoadFrom(assemblyPath);
            loadedByName[simpleName] = loaded;
            loadedModules.Add(loaded);
        }
    }
    return null;
}

static IEnumerable<Type> Loadable(Assembly assembly)
{
    try
    {
        return assembly.GetTypes();
    }
    catch (ReflectionTypeLoadException exception)
    {
        return exception.Types.OfType<Type>();
    }
}

static SortedDictionary<string, Model> CollectModels(IEnumerable<Type> roots)
{
    var models = new SortedDictionary<string, Model>(StringComparer.Ordinal);
    var queue = new Queue<Type>();
    foreach (var root in roots)
        queue.Enqueue(root);
    while (queue.Count > 0)
    {
        var type = Unwrap(queue.Dequeue());
        if (IsCollection(type, out _, out var element))
        {
            queue.Enqueue(element);
            continue;
        }
        if (!IsModelCandidate(type))
            continue;
        if (models.TryGetValue(type.Name, out var existingModel))
        {
            if (existingModel.Type != type)
            {
                throw new InvalidOperationException(
                    $"payload model name '{type.Name}' is shared by '{Describe(existingModel.Type)}' "
                    + $"and '{Describe(type)}'");
            }
            continue;
        }
        var model = new Model(type.Name, type);
        models[type.Name] = model;
        foreach (var property in Properties(type))
            queue.Enqueue(property.PropertyType);
    }
    return models;
}

static IEnumerable<PropertyInfo> Properties(Type type) =>
    type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(property => property.GetMethod is not null)
        .Where(property => property.GetIndexParameters().Length == 0)
        .Where(property => property.GetMethod!.IsPublic)
        .Where(property => !IsIgnored(property));

static bool IsIgnored(PropertyInfo property)
{
    var ignore = property.GetCustomAttributes()
        .FirstOrDefault(attribute => attribute.GetType().Name == "JsonIgnoreAttribute");
    if (ignore is null)
        return false;
    var condition = ignore.GetType().GetProperty("Condition")?.GetValue(ignore);
    var text = condition?.ToString();
    return text is null or "Always";
}

static bool IsModelCandidate(Type type)
{
    if (type.IsGenericTypeDefinition || type.IsAbstract || type.IsInterface)
        return false;
    if (!type.IsClass)
        return false;
    var ns = type.Namespace ?? string.Empty;
    return ns.StartsWith("Re.", StringComparison.Ordinal)
        || ns.StartsWith("Launcher", StringComparison.Ordinal);
}

static Type Unwrap(Type type) =>
    Nullable.GetUnderlyingType(type) ?? type;

static bool IsCollection(Type type, out Type collection, out Type element)
{
    if (type.IsArray)
    {
        collection = type;
        element = type.GetElementType()!;
        return true;
    }
    if (type.IsGenericType)
    {
        var definition = type.GetGenericTypeDefinition();
        if (definition == typeof(IReadOnlyList<>)
            || definition == typeof(IList<>)
            || definition == typeof(List<>)
            || definition == typeof(ICollection<>)
            || definition == typeof(IEnumerable<>))
        {
            collection = type;
            element = type.GetGenericArguments()[0];
            return true;
        }
    }
    collection = type;
    element = type;
    return false;
}

static string EmitDart(
    IReadOnlyDictionary<string, Type> roots,
    IReadOnlyDictionary<string, Model> models)
{
    var builder = new StringBuilder();
    builder.AppendLine("// GENERATED CODE - DO NOT EDIT BY HAND.");
    builder.AppendLine("// Regenerate with scripts/check-gui-payloads.sh --write.");
    builder.AppendLine("// ignore_for_file: constant_identifier_names, unused_element, avoid_init_to_null");
    builder.AppendLine();
    builder.AppendLine("/// Decodes one declared payload by its contract name.");
    builder.AppendLine("Object? decodeTypedPayload(String type, Map<String, dynamic> json) {");
    builder.AppendLine("  switch (type) {");
    foreach (var (name, type) in roots)
    {
        builder.AppendLine($"    case '{name}':");
        builder.AppendLine($"      return {type.Name}.fromJson(json);");
    }
    builder.AppendLine("    default:");
    builder.AppendLine("      return null;");
    builder.AppendLine("  }");
    builder.AppendLine("}");
    builder.AppendLine();
    builder.AppendLine("/// The schema version each payload root declares.");
    builder.AppendLine("const Map<String, int> payloadSchemaVersions = {");
    foreach (var name in roots.Keys)
        builder.AppendLine($"  '{name}': {LauncherContract.Version},");
    builder.AppendLine("};");
    builder.AppendLine();

    foreach (var model in models.Values)
    {
        builder.AppendLine($"class {model.Name} {{");
        var properties = Properties(model.Type).Select(PropertyModel.Create).ToArray();
        builder.Append($"  const {model.Name}(");
        if (properties.Length == 0)
        {
            builder.AppendLine(");");
        }
        else
        {
            builder.AppendLine("{");
            foreach (var property in properties)
            {
                var defaultText = property.Default;
                builder.AppendLine(
                    defaultText.Length == 0
                        ? $"    required this.{property.Name},"
                        : $"    this.{property.Name} = {defaultText},");
            }
            builder.AppendLine("  });");
        }
        foreach (var property in properties)
            builder.AppendLine($"  final {property.DartType} {property.Name};");
        builder.AppendLine();
        builder.AppendLine($"  factory {model.Name}.fromJson(Map<String, dynamic> json) =>");
        builder.Append($"      {model.Name}(");
        if (properties.Length == 0)
        {
            builder.AppendLine(");");
        }
        else
        {
            builder.AppendLine();
            foreach (var property in properties)
                builder.AppendLine($"        {property.Name}: {property.Decode},");
            builder.AppendLine("      );");
        }
        builder.AppendLine();
        builder.AppendLine("  Map<String, dynamic> toJson() => {");
        foreach (var property in properties)
            builder.AppendLine($"        '{property.WireName}': {property.Encode},");
        builder.AppendLine("      };");
        builder.AppendLine("}");
        builder.AppendLine();
    }

    builder.AppendLine("String _string(Object? value) => value is String ? value : value?.toString() ?? '';");
    builder.AppendLine("String? _stringOrNull(Object? value) => value is String ? value : value?.toString();");
    builder.AppendLine("int _int(Object? value) => value is int ? value : value is num ? value.toInt() : int.tryParse(value?.toString() ?? '') ?? 0;");
    builder.AppendLine("int? _intOrNull(Object? value) => value is int ? value : value is num ? value.toInt() : int.tryParse(value?.toString() ?? '');");
    builder.AppendLine("double _double(Object? value) => value is double ? value : value is num ? value.toDouble() : double.tryParse(value?.toString() ?? '') ?? 0;");
    builder.AppendLine("double? _doubleOrNull(Object? value) => value is double ? value : value is num ? value.toDouble() : double.tryParse(value?.toString() ?? '');");
    builder.AppendLine("bool _bool(Object? value) => value is bool ? value : value?.toString().toLowerCase() == 'true';");
    builder.AppendLine("bool? _boolOrNull(Object? value) => value is bool ? value : value == null ? null : value.toString().toLowerCase() == 'true';");
    builder.AppendLine("Map<String, dynamic> _object(Object? value) => value is Map<String, dynamic> ? value : value is Map ? Map<String, dynamic>.from(value) : <String, dynamic>{};");
    builder.AppendLine("List<T> _list<T>(Object? value, T Function(Object?) convert) => value is List ? [for (final item in value) convert(item)] : <T>[];");
    builder.AppendLine("Map<String, T> _map<T>(Object? value, T Function(Object?) convert) => value is Map ? {for (final entry in value.entries) entry.key.toString(): convert(entry.value)} : <String, T>{};");
    // A generated contract is committed text: its bytes must not depend on the host's newline.
    return builder.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
}

static string EmitSchema(
    IReadOnlyDictionary<string, Type> roots,
    IReadOnlyDictionary<string, Model> models)
{
    var payloads = new SortedDictionary<string, object?>(StringComparer.Ordinal);
    foreach (var (name, type) in roots)
    {
        payloads[name] = new
        {
            schemaVersion = LauncherContract.Version,
            properties = Properties(type)
                .Select(PropertyModel.Create)
                .ToDictionary(property => property.WireName, property => property.Schema),
        };
    }
    var document = new
    {
        generatedBy = "tools/Re.PayloadGen",
        schemaVersion = LauncherContract.Version,
        payloads,
    };
    return JsonSerializer.Serialize(document, new JsonSerializerOptions
    {
        WriteIndented = true,
    }).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
}

static bool Compare(string path, string content)
{
    if (!File.Exists(path))
        return true;
    return !string.Equals(
        File.ReadAllText(path), content, StringComparison.Ordinal);
}

static void Write(string path, string content)
{
    var directory = Path.GetDirectoryName(Path.GetFullPath(path));
    if (directory is { Length: > 0 })
        Directory.CreateDirectory(directory);
    File.WriteAllText(path, content);
}

internal sealed record Model(string Name, Type Type);

internal sealed record PropertyModel(
    string Name,
    string WireName,
    string DartType,
    string Default,
    string Decode,
    string Encode,
    object Schema)
{
    public static PropertyModel Create(PropertyInfo property)
    {
        var type = LocalUnwrap(property.PropertyType);
        var nullability = new NullabilityInfoContext().Create(property);
        var isNullable = nullability.ReadState == NullabilityState.Nullable
            || Nullable.GetUnderlyingType(property.PropertyType) is not null;
        var name = Escape(JsonNamingPolicy.CamelCase.ConvertName(property.Name));
        var wire = ReadWireName(property);
        if (LocalIsMap(type, out var mapValue))
        {
            var value = DartProperty(mapValue, false);
            var dart = isNullable ? $"Map<String, {value.DartType}>?" : $"Map<String, {value.DartType}>";
            var mapDecode = isNullable
                ? $"json['{wire}'] == null ? null : _map(json['{wire}'], {value.Convert})"
                : $"_map(json['{wire}'], {value.Convert})";
            var mapEncode = value.IsClass
                ? (isNullable
                    ? $"{name}?.map((key, value) => MapEntry(key, value.toJson()))"
                    : $"{name}.map((key, value) => MapEntry(key, value.toJson()))")
                : name;
            return new PropertyModel(
                name, wire, dart, isNullable ? "null" : "const {}",
                mapDecode, mapEncode,
                new { type = "object", additionalProperties = value.Schema, nullable = isNullable });
        }
        if (LocalIsCollection(type, out _, out var element))
        {
            var item = DartProperty(element, false);
            var dart = isNullable
                ? $"List<{item.DartType}>?"
                : $"List<{item.DartType}>";
            var listDecode = isNullable
                ? $"json['{wire}'] == null ? null : _list(json['{wire}'], {item.Convert})"
                : $"_list(json['{wire}'], {item.Convert})";
            var listEncode = item.IsClass
                ? (isNullable
                    ? $"[for (final item in {name} ?? const []) item.toJson()]"
                    : $"[for (final item in {name}) item.toJson()]")
                : name;
            return new PropertyModel(
                name, wire, dart, isNullable ? "null" : "const []",
                listDecode, listEncode,
                new
                {
                    type = "array",
                    items = item.Schema,
                    nullable = isNullable,
                });
        }
        var scalar = DartProperty(type, isNullable);
        var defaultValue = isNullable ? "null" : scalar.Default;
        var decode = isNullable
            ? scalar.NullableDecode.Replace("@", $"json['{wire}']")
            : scalar.Decode.Replace("@", $"json['{wire}']");
        var encode = scalar.IsClass
            ? (isNullable ? $"{name}?.toJson()" : $"{name}.toJson()")
            : name;
        return new PropertyModel(
            name, wire, scalar.DartType, defaultValue, decode, encode, scalar.Schema);
    }

    private static Scalar DartProperty(Type type, bool nullable)
    {
        var suffix = nullable ? "?" : "";
        if (type == typeof(string))
            return new Scalar($"String{suffix}", nullable ? "null" : "''",
                nullable ? "_stringOrNull(@)" : "_string(@)",
                new { type = "string", nullable });
        if (type == typeof(bool))
            return new Scalar($"bool{suffix}", nullable ? "null" : "false",
                nullable ? "_boolOrNull(@)" : "_bool(@)",
                new { type = "boolean", nullable });
        if (type == typeof(int) || type == typeof(long) || type == typeof(short)
            || type == typeof(ushort) || type == typeof(byte) || type == typeof(sbyte)
            || type == typeof(uint) || type == typeof(ulong))
            return new Scalar($"int{suffix}", nullable ? "null" : "0",
                nullable ? "_intOrNull(@)" : "_int(@)",
                new { type = "integer", nullable });
        if (type == typeof(double) || type == typeof(float) || type == typeof(decimal))
            return new Scalar($"double{suffix}", nullable ? "null" : "0",
                nullable ? "_doubleOrNull(@)" : "_double(@)",
                new { type = "number", nullable });
        if (type == typeof(DateTimeOffset) || type == typeof(DateTime) || type == typeof(Guid)
            || type.IsEnum)
            return new Scalar($"String{suffix}", nullable ? "null" : "''",
                nullable ? "_stringOrNull(@)" : "_string(@)",
                new { type = "string", nullable, format = type.IsEnum ? "enum" : null });
        if (type == typeof(object))
            return new Scalar("Object?", "null", "@", new { nullable = true });
        if (LocalIsModelCandidate(type))
        {
            var className = type.Name;
            return new Scalar(
                nullable ? className + "?" : className,
                nullable ? "null" : "",
                nullable
                    ? $"@ == null ? null : {className}.fromJson(_object(@))"
                    : $"{className}.fromJson(_object(@))",
                new { @ref = className, nullable },
                IsClass: true);
        }
        return new Scalar("Object?", "null", "@", new { nullable = true });
    }

    private static Type LocalUnwrap(Type type) =>
        Nullable.GetUnderlyingType(type) ?? type;

    private static bool LocalIsCollection(Type type, out Type collection, out Type element)
    {
        if (type.IsArray)
        {
            collection = type;
            element = type.GetElementType()!;
            return true;
        }
        if (type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition();
            if (definition == typeof(IReadOnlyList<>)
                || definition == typeof(IList<>)
                || definition == typeof(List<>)
                || definition == typeof(ICollection<>)
                || definition == typeof(IEnumerable<>))
            {
                collection = type;
                element = type.GetGenericArguments()[0];
                return true;
            }
        }
        collection = type;
        element = type;
        return false;
    }

    private static bool LocalIsMap(Type type, out Type value)
    {
        if (type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition();
            if (definition == typeof(IReadOnlyDictionary<,>)
                || definition == typeof(IDictionary<,>)
                || definition == typeof(Dictionary<,>))
            {
                value = type.GetGenericArguments()[1];
                return true;
            }
        }
        value = type;
        return false;
    }

    private static bool LocalIsModelCandidate(Type type)
    {
        if (type.IsGenericTypeDefinition || type.IsAbstract || type.IsInterface)
            return false;
        if (!type.IsClass)
            return false;
        var ns = type.Namespace ?? string.Empty;
        return ns.StartsWith("Re.", StringComparison.Ordinal)
            || ns.StartsWith("Launcher", StringComparison.Ordinal);
    }

    private static string ReadWireName(PropertyInfo property)
    {
        var attribute = property.GetCustomAttributes()
            .FirstOrDefault(item => item.GetType().Name == "JsonPropertyNameAttribute");
        return attribute?.GetType().GetProperty("Name")?.GetValue(attribute) as string
            ?? JsonNamingPolicy.CamelCase.ConvertName(property.Name);
    }

    private static string Escape(string name) => name switch
    {
        "class" or "switch" or "case" or "default" or "new" or "const" or "final"
            or "var" or "void" or "null" or "true" or "false" or "return" or "if"
            or "else" or "for" or "while" or "do" or "break" or "continue" or "this"
            or "super" or "extends" or "implements" or "with" or "in" or "is" or "as"
            or "throw" or "try" or "catch" or "finally" or "operator" or "static"
            or "abstract" or "dynamic" or "external" or "factory" or "get" or "set"
            or "typedef" or "assert" or "enum" or "export" or "import" or "library"
            or "part" or "show" or "hide" or "deferred" or "async" or "await" or "yield"
            => name + "Value",
        _ => name,
    };

    internal sealed record Scalar(
        string DartType,
        string Default,
        string Decode,
        object Schema,
        bool IsClass = false)
    {
        public string NullableDecode => Decode;
        public string Convert => IsClass
            ? "(item) => " + DartType.TrimEnd('?') + ".fromJson(_object(item))"
            : "(item) => " + Decode.Replace("@", "item");
        public string SchemaValue => Schema.ToString() ?? string.Empty;
    };
}

internal sealed record Options(
    string DartPath,
    string SchemaPath,
    bool Check,
    IReadOnlyList<string> ModuleDirectories,
    string? Error)
{
    public static Options Parse(string[] args)
    {
        string? dart = null;
        string? schema = null;
        var check = false;
        var modules = new List<string>();
        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--dart" when index + 1 < args.Length:
                    dart = args[++index];
                    break;
                case "--schema" when index + 1 < args.Length:
                    schema = args[++index];
                    break;
                case "--module-dir" when index + 1 < args.Length:
                    modules.Add(args[++index]);
                    break;
                case "--check":
                    check = true;
                    break;
                default:
                    return new Options(
                        "", "", false, [], $"unknown argument: {args[index]}");
            }
        }
        if (dart is null || schema is null)
            return new Options("", "", false, [], "--dart and --schema are required");
        return new Options(dart, schema, check, modules, null);
    }
}
