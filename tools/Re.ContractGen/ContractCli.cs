namespace Re.ContractGen;

internal static class ContractCli
{
    private const string Usage =
        "usage: Re.ContractGen validate <schema.json>\n"
        + "       Re.ContractGen generate csharp <schema.json> <output-dir>";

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
                if (args.Length != 4 || args[1] != "csharp")
                {
                    error.WriteLine(Usage);
                    return 2;
                }

                return Generate(args[2], args[3], output, error);
            default:
                error.WriteLine($"unknown command: {args[0]}");
                error.WriteLine(Usage);
                return 2;
        }
    }

    private static int Validate(string schemaPath, TextWriter output, TextWriter error)
    {
        try
        {
            var schema = ContractSchemaParser.Load(schemaPath);
            output.WriteLine(
                $"schema OK: id={schema.Id} digest={schema.Digest} "
                + $"types={schema.Types.Count} operations={schema.Operations.Count}");
            return 0;
        }
        catch (ContractSchemaException exception)
        {
            error.WriteLine($"error: {exception.Message}");
            return 1;
        }
    }

    private static int Generate(
        string schemaPath,
        string outputDirectory,
        TextWriter output,
        TextWriter error)
    {
        try
        {
            var schema = ContractSchemaParser.Load(schemaPath);
            var files = ContractCodeGenerator.Render(schema);
            ContractCodeGenerator.Write(schema, outputDirectory);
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
