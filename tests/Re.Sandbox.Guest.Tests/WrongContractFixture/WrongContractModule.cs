using Re.Module.Sdk;

[assembly: LauncherModuleContract(ModuleContract.Version + 1)]

namespace Re.Sandbox.Guest.WrongContractFixture;

/// <summary>Valid module shape with a future contract stamp; the guest loader must refuse it.</summary>
public sealed class WrongContractModule : ILauncherModule
{
    public string Id => "fixture-wrong-contract";

    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    public void Configure(IModuleConfiguration builder)
    {
    }
}
