using System.IO;
using UnrealBuildTool;

public class TrialExport : ModuleRules
{
    public TrialExport(ReadOnlyTargetRules Target) : base(Target)
    {
        PCHUsage = PCHUsageMode.UseExplicitOrSharedPCHs;
        PublicDependencyModuleNames.AddRange(new[] { "Core", "CoreUObject", "Engine" });
        PrivateDependencyModuleNames.AddRange(new[] { "UMG", "HTTP", "Sockets", "Networking", "Json", "JsonUtilities" });

        if (Target.Platform == UnrealTargetPlatform.Android)
        {
            AdditionalPropertiesForReceipt.Add("AndroidPlugin", Path.Combine(PluginDirectory, "TrialExport_UPL.xml"));
        }
    }
}
