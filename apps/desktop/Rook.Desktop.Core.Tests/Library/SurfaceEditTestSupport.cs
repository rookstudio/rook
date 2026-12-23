using System.Reflection;
using System.Runtime.ExceptionServices;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Library;

/// <summary>Combined application API and surface capability for library surface-edit tests.</summary>
public interface ISurfaceScriptedApplicationApi : IApplicationApi, ISurfaceApi
{
}

/// <summary>Forwards ordinary application calls to a <see cref="ScriptedApplicationApi"/> and
/// handles <see cref="ISurfaceApi.EditSurfaceAsync"/> with a supplied test delegate so the large
/// scripted double can also be observed as a surface provider without duplicating the API.</summary>
public class ScriptedSurfaceProxy : DispatchProxy
{
    private ScriptedApplicationApi _inner = null!;
    private Func<SurfaceEdit, CancellationToken, Task<ModuleSurface>>? _edit;

    /// <summary>Creates a combined proxy over the scripted API and edit delegate.</summary>
    internal static ISurfaceScriptedApplicationApi Create(
        ScriptedApplicationApi inner,
        Func<SurfaceEdit, CancellationToken, Task<ModuleSurface>> edit)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(edit);
        var api = DispatchProxy.Create<ISurfaceScriptedApplicationApi, ScriptedSurfaceProxy>();
        var proxy = (ScriptedSurfaceProxy)(object)api;
        proxy._inner = inner;
        proxy._edit = edit;
        return api;
    }

    /// <inheritdoc />
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        if (targetMethod.DeclaringType == typeof(ISurfaceApi))
        {
            var edit = (SurfaceEdit)args![0]!;
            var ct = (CancellationToken)args[1]!;
            return _edit!(edit, ct);
        }
        try
        {
            return targetMethod.Invoke(_inner, args);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }
}
