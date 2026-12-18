using Runic.Core.Contracts;

namespace Runic.Modules.DebugStatusModule;

/// <summary>
/// Phase 0 catalog marker for the sole foundation proof-of-life module.
/// Full static clock + hover-expand RAM/FPS implementation arrives in Phase 4.
/// </summary>
public static class DebugStatusModuleDescriptor
{
    public const string ModuleId = "debug.status";
    public const string DisplayName = "Debug Status (Proof-of-Life)";
    public static Type ContractType => typeof(IRunicModule);
}
