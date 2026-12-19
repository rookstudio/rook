using System.Runtime.CompilerServices;

// The module entry contract moved to Re.Module.Contracts. These forwards keep a module built
// against the previous assembly layout source-compatible at the type level; the pre-load PE check
// still refuses a module whose Re.Module.Contracts reference is not contract 5.
[assembly: TypeForwardedTo(typeof(Re.Module.Sdk.ModuleContract))]
[assembly: TypeForwardedTo(typeof(Re.Module.Sdk.ModuleKind))]
[assembly: TypeForwardedTo(typeof(Re.Module.Sdk.ModuleKinds))]
[assembly: TypeForwardedTo(typeof(Re.Module.Sdk.LauncherModuleContractAttribute))]
[assembly: TypeForwardedTo(typeof(Re.Module.Sdk.ModuleCommandGroup))]
[assembly: TypeForwardedTo(typeof(Re.Module.Sdk.ModuleOptions))]
[assembly: TypeForwardedTo(typeof(Re.Module.Sdk.ILauncherModule))]
[assembly: TypeForwardedTo(typeof(Re.Module.Sdk.IModuleConfiguration))]
[assembly: TypeForwardedTo(typeof(Re.Module.Sdk.ModuleServices))]
[assembly: TypeForwardedTo(typeof(Re.Module.Sdk.ModuleConformanceIssue))]
[assembly: TypeForwardedTo(typeof(Re.Module.Sdk.ModuleConformanceReport))]
[assembly: TypeForwardedTo(typeof(Re.Module.Sdk.ModuleConformance))]
