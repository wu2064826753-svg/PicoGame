using UnrealBuildTool;

public class TrialPause : ModuleRules
{
    public TrialPause(ReadOnlyTargetRules Target) : base(Target)
    {
        PCHUsage = PCHUsageMode.UseExplicitOrSharedPCHs;
        PrivateDependencyModuleNames.AddRange(new[] {
            "Core", "CoreUObject", "Engine", "EnhancedInput", "InputCore", "UMG", "Slate", "SlateCore", "Niagara", "HeadMountedDisplay"
        });
    }
}
