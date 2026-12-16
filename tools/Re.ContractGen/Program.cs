namespace Re.ContractGen;

internal static class Program
{
    private static int Main(string[] args) => ContractCli.Run(args, Console.Out, Console.Error);
}
