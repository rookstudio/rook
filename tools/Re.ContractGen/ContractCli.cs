namespace Re.ContractGen;

internal static class ContractCli
{
    private const string Usage =
        "usage: Re.ContractGen validate <schema.json>\n"
        + "       Re.ContractGen generate csharp <schema.json> <output-dir>\n"
        + "       Re.ContractGen generate wit <schema.json> <output-dir>\n"
        + "       Re.ContractGen generate dart <schema.json> <output-dir>\n"
        + "       Re.ContractGen generate descriptor <schema.json> <output-dir>\n"
        + "       Re.ContractGen signing-payload <manifest.json> <files.json> "
        + "[--signature-version 6] [--publisher VALUE] [--output FILE]";

    internal static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 0)
        {
            error.WriteLine(Usage);
            return 2;
        }

        switch (args[0])
        {
            case "validate":
                if (args.Length != 2)
                {
                    error.WriteLine(Usage);
                    return 2;
                }

                return Validate(args[1], output, error);
            case "generate":
                if (args.Length != 4 || !IsGenerateTarget(args[1]))
                {
                    error.WriteLine(Usage);
                    return 2;
                }

                return Generate(args[1], args[2], args[3], output, error);
            case "signing-payload":
                return ContractSigningPayload.Run(args[1..], output, error);
            default:
                error.WriteLine($"unknown command: {args[0]}");
                error.WriteLine(Usage);
                return 2;
        }
    }

    private static bool IsGenerateTarget(string value) =>
        value is "csharp" or "wit" or "dart" or "descriptor";

    private static int Validate(string schemaPath, TextWriter output, TextWriter error)
    {
        try
        {
            var schema = ContractSchemaParser.Load(schemaPath);
            var descriptor = schema.Descriptor is null
                ? string.Empty
                : $" descriptorDigest={ContractDescriptorGenerator.Digest(schema)}";
            var extensionPoints = schema.ExtensionPoints.Count == 0
                ? string.Empty
                : $" extensionPoints={schema.ExtensionPoints.Count}";
            output.WriteLine(
                $"schema OK: id={schema.Id} digest={schema.Digest} "
                + $"types={schema.Types.Count} operations={schema.Operations.Count}"
                + $"{descriptor}{extensionPoints}");
            return 0;
        }
        catch (ContractSchemaException exception)
        {
            error.WriteLine($"error: {exception.Message}");
            return 1;
        }
    }

    private static int Generate(
        string target,
        string schemaPath,
        string outputDirectory,
        TextWriter output,
        TextWriter error)
    {
        try
        {
            var schema = ContractSchemaParser.Load(schemaPath);
            IReadOnlyList<GeneratedFile> files = target switch
            {
                "csharp" => ContractCodeGenerator.Render(schema),
                "wit" => WitContractGenerator.Render(schema),
                "dart" => DartContractGenerator.Render(schema),
                "descriptor" => ContractDescriptorGenerator.Render(schema),
                _ => throw new InvalidOperationException($"unknown generate target: {target}"),
            };
            ContractOutput.Write(outputDirectory, files);
            output.WriteLine(
                $"generated {files.Count} files: id={schema.Id} digest={schema.Digest}");
            return 0;
        }
        catch (ContractSchemaException exception)
        {
            error.WriteLine($"error: {exception.Message}");
            return 1;
        }
    }
}
