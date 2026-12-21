using Runic.Core.Contracts;

namespace Runic.Modules.DebugStatusModule;

/// <summary>
/// Catalog marker for the sole foundation proof-of-life module.
/// </summary>
public static class DebugStatusModuleDescriptor
{
    public const string ModuleId = DebugStatusModule.ModuleId;
    public const string DisplayName = "Debug Status (Clock / Hover Metrics)";
    public static Type ContractType => typeof(IRunicModule);
    public static Type ImplementationType => typeof(DebugStatusModule);
}
