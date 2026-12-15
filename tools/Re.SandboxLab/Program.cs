using Re.SandboxLab;

try
{
    switch (args)
    {
        case ["seed", var path, var count]:
            Catalog.Publish(path, int.Parse(count));
            break;
        case ["read", var path]:
            Catalog.Read(path, once: true);
            break;
        case ["serve", var path]:
            Catalog.Read(path, once: false);
            break;
        case ["worker" or "primed"]:
            SortExperiment.Run(prime: args[0] == "primed");
            break;
        case ["reference", var size]:
            SortExperiment.Reference(int.Parse(size));
            break;
        default:
            return 2;
    }
    return 0;
}
catch (Exception error) when (error is InvalidDataException or EndOfStreamException
    or System.Text.Json.JsonException or Microsoft.Data.Sqlite.SqliteException)
{
    Console.Error.WriteLine(error.GetType().Name);
    return 1;
}
