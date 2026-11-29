using System.Runtime.CompilerServices;

// The module entry contract moved to Re.Module.Contracts. These forwards keep an already-built
// module (including the packages published as registry-2026-11-29.2) loadable against the new host:
// its assembly reference to Re.Module.Sdk resolves to the same types in the contracts assembly.
[assembly: TypeForwardedTo(typeof(Re.Module.Sdk.ModuleContract))]
[assembly: TypeForwardedTo(typeof(Re.Module.Sdk.ModuleKind))]
[assembly: TypeForwardedTo(typeof(Re.Module.Sdk.ModuleKinds))]
[assembly: TypeForwardedTo(typeof(Re.Module.Sdk.LauncherModuleContractAttribute))]
[assembly: TypeForwardedTo(typeof(Re.Module.Sdk.ModuleCommandGroup))]
[assembly: TypeForwardedTo(typeof(Re.Module.Sdk.ModuleOptions))]
[assembly: TypeForwardedTo(typeof(Re.Module.Sdk.ILauncherModule))]
[assembly: TypeForwardedTo(typeof(Re.Module.Sdk.IModuleBuilder))]
[assembly: TypeForwardedTo(typeof(Re.Module.Sdk.ModuleServices))]
[assembly: TypeForwardedTo(typeof(Re.Module.Sdk.ModuleConformanceIssue))]
[assembly: TypeForwardedTo(typeof(Re.Module.Sdk.ModuleConformanceReport))]
[assembly: TypeForwardedTo(typeof(Re.Module.Sdk.ModuleConformance))]
