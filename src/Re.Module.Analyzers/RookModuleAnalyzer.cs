using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Re.Module.Analyzers;

/// <summary>The v1 opt-in analyzer for external Rook modules. It shifts the errors the host only
/// raises at registration or load time to the compiler:</summary>
/// <list type="bullet">
/// <item><description><c>ROOK1001</c>: a command registered through <c>IPluginBuilder.AddCommand</c>
/// has no <c>[Command]</c> attribute.</description></item>
/// <item><description><c>ROOK1002</c>: a <c>[Command]</c> id fails the host's <c>CommandIdRules</c>
/// grammar.</description></item>
/// <item><description><c>ROOK1010</c>: an <c>ILauncherModule</c> implementation exists but the
/// assembly lacks a matching <c>[assembly: LauncherModuleContract(...)]</c> stamp.</description></item>
/// <item><description><c>ROOK2001</c>: when <c>RookSandboxGuest=true</c>, a sandboxed guest module
/// references an ambient filesystem, network, process or registry API instead of declaring a
/// sandbox grant and using the host broker.</description></item>
/// </list>
/// <para>The forbidden host-reference rule (<c>ROOK0001</c>) is an MSBuild target in the same
/// package, because Roslyn cannot distinguish a direct reference from a transitive one.</para>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RookModuleAnalyzer : DiagnosticAnalyzer
{
    private const string SandboxGuestOption = "build_property.RookSandboxGuest";

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(
            RookDiagnostics.MissingCommandAttribute,
            RookDiagnostics.InvalidCommandId,
            RookDiagnostics.ContractStamp,
            RookDiagnostics.AmbientApiInGuestModule);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var symbols = new RookSymbols(start.Compilation);
            var reported = new ConcurrentDictionary<string, byte>();

            start.RegisterOperationAction(
                operation => AnalyzeInvocation(operation, symbols),
                OperationKind.Invocation);
            start.RegisterSyntaxNodeAction(
                node => AnalyzeCommandType(node, symbols, reported),
                SyntaxKind.ClassDeclaration,
                SyntaxKind.RecordDeclaration);
            start.RegisterCompilationEndAction(end => AnalyzeContractStamp(end, symbols));

            if (!IsSandboxGuest(start.Options))
                return;

            var reportedAmbient = new ConcurrentDictionary<string, byte>();
            start.RegisterOperationAction(
                operation => AnalyzeAmbientApi(operation, reportedAmbient),
                OperationKind.ObjectCreation,
                OperationKind.Invocation,
                OperationKind.PropertyReference,
                OperationKind.FieldReference,
                OperationKind.TypeOf);
        });
    }

    private static bool IsSandboxGuest(AnalyzerOptions options)
    {
        if (!options.AnalyzerConfigOptionsProvider.GlobalOptions
                .TryGetValue(SandboxGuestOption, out var raw)
            || raw is null)
        {
            return false;
        }

        var value = raw.Trim();
        return string.Equals(value, "true", System.StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "1", System.StringComparison.Ordinal);
    }

    private static void AnalyzeAmbientApi(
        OperationAnalysisContext context,
        ConcurrentDictionary<string, byte> reported)
    {
        var type = context.Operation switch
        {
            IObjectCreationOperation creation => creation.Type,
            IInvocationOperation invocation => invocation.TargetMethod.ContainingType,
            IPropertyReferenceOperation property => property.Property.ContainingType,
            IFieldReferenceOperation field => field.Field.ContainingType,
            ITypeOfOperation typeOf => typeOf.TypeOperand,
            _ => null,
        };
        if (!RookSymbols.IsForbiddenAmbientType(type))
            return;

        var location = context.Operation.Syntax.GetLocation();
        if (!reported.TryAdd(LocationKey(location), 0))
            return;

        context.ReportDiagnostic(Diagnostic.Create(
            RookDiagnostics.AmbientApiInGuestModule,
            location,
            type!.ToDisplayString()));
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context, RookSymbols symbols)
    {
        if (context.Operation is not IInvocationOperation invocation)
            return;

        var method = invocation.TargetMethod;
        if (method.Name != "AddCommand"
            || method.TypeArguments.Length != 3
            || !symbols.IsPluginBuilder(method.ContainingType))
        {
            return;
        }

        var commandType = method.TypeArguments[0];
        if (commandType.TypeKind == TypeKind.Error || commandType.TypeKind == TypeKind.TypeParameter)
            return;
        if (symbols.HasCommandAttribute(commandType))
            return;

        var location = TypeArgumentLocation(invocation) ?? invocation.Syntax.GetLocation();
        context.ReportDiagnostic(Diagnostic.Create(
            RookDiagnostics.MissingCommandAttribute,
            location,
            commandType.ToDisplayString()));
    }

    private static Location? TypeArgumentLocation(IInvocationOperation invocation)
    {
        if (invocation.Syntax is not InvocationExpressionSyntax syntax)
            return null;

        return syntax.Expression switch
        {
            GenericNameSyntax generic => generic.TypeArgumentList.Arguments.Count == 3
                ? generic.TypeArgumentList.Arguments[0].GetLocation()
                : null,
            MemberAccessExpressionSyntax
            {
                Name: GenericNameSyntax { TypeArgumentList.Arguments.Count: 3 } generic,
            } => generic.TypeArgumentList.Arguments[0].GetLocation(),
            _ => null,
        };
    }

    private static void AnalyzeCommandType(
        SyntaxNodeAnalysisContext context,
        RookSymbols symbols,
        ConcurrentDictionary<string, byte> reported)
    {
        var declaration = (TypeDeclarationSyntax)context.Node;
        var symbol = context.SemanticModel.GetDeclaredSymbol(declaration, context.CancellationToken);
        if (symbol is null)
            return;

        foreach (var attribute in symbol.GetAttributes())
        {
            if (!symbols.IsCommandAttribute(attribute.AttributeClass))
                continue;

            var id = attribute.ConstructorArguments.Length == 0
                ? null
                : attribute.ConstructorArguments[0].Value as string;
            if (CommandIdGrammar.IsValid(id))
                continue;

            var location = attribute.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken)
                    .GetLocation()
                ?? symbol.Locations.FirstOrDefault()
                ?? Location.None;
            if (!reported.TryAdd(LocationKey(location), 0))
                continue;

            context.ReportDiagnostic(Diagnostic.Create(
                RookDiagnostics.InvalidCommandId,
                location,
                symbol.ToDisplayString(),
                id ?? string.Empty));
        }
    }

    private static void AnalyzeContractStamp(CompilationAnalysisContext context, RookSymbols symbols)
    {
        if (symbols.LauncherModule is null)
            return;

        var implementation = FirstImplementation(context.Compilation.Assembly, symbols.LauncherModule);
        if (implementation is null)
            return;

        var fallbackLocation = implementation.Locations.FirstOrDefault(location => location.IsInSource)
            ?? Location.None;
        var assemblyName = context.Compilation.AssemblyName ?? "(anonymous)";
        var stampType = symbols.LauncherModuleContractAttribute;
        if (stampType is null)
            return;

        var stamp = context.Compilation.Assembly.GetAttributes()
            .FirstOrDefault(attribute =>
                SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, stampType));
        if (stamp is null)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                RookDiagnostics.ContractStamp,
                fallbackLocation,
                $"Assembly '{assemblyName}' defines ILauncherModule type "
                + $"'{implementation.ToDisplayString()}' but has no "
                + "[assembly: LauncherModuleContract(ModuleContract.Version)] stamp; the loader "
                + "refuses it before any module type is constructed."));
            return;
        }

        if (symbols.ContractVersion is not int expected)
            return;

        var actual = stamp.ConstructorArguments.Length == 0
            ? null
            : stamp.ConstructorArguments[0].Value;
        if (actual is int version && version == expected)
            return;

        var location = stamp.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken)
                .GetLocation()
            ?? fallbackLocation;
        context.ReportDiagnostic(Diagnostic.Create(
            RookDiagnostics.ContractStamp,
            location,
            $"Assembly '{assemblyName}' stamps module contract version "
            + $"'{actual?.ToString() ?? "missing"}', but the referenced SDK requires {expected}."));
    }

    private static INamedTypeSymbol? FirstImplementation(
        IAssemblySymbol assembly,
        INamedTypeSymbol launcherModule)
    {
        foreach (var type in Types(assembly.GlobalNamespace))
        {
            if (type.TypeKind != TypeKind.Class || type.IsAbstract)
                continue;
            if (type.AllInterfaces.Any(contract =>
                    SymbolEqualityComparer.Default.Equals(contract, launcherModule)))
            {
                return type;
            }
        }

        return null;
    }

    private static IEnumerable<INamedTypeSymbol> Types(INamespaceSymbol container)
    {
        foreach (var member in container.GetMembers())
        {
            if (member is INamespaceSymbol nested)
            {
                foreach (var type in Types(nested))
                    yield return type;
            }
            else if (member is INamedTypeSymbol type)
            {
                foreach (var nestedType in Types(type))
                    yield return nestedType;
            }
        }
    }

    private static IEnumerable<INamedTypeSymbol> Types(INamedTypeSymbol container)
    {
        yield return container;
        foreach (var nested in container.GetTypeMembers())
        {
            foreach (var type in Types(nested))
                yield return type;
        }
    }

    private static string LocationKey(Location location) =>
        string.Concat(
            location.SourceTree?.FilePath ?? string.Empty,
            ":",
            location.SourceSpan.Start.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ":",
            location.SourceSpan.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
}
