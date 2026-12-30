#pragma once

#include "Kismet/BlueprintFunctionLibrary.h"
#include "ProbeTimingLibrary.generated.h"

UCLASS()
class TRIALEXPORT_API UProbeTimingLibrary : public UBlueprintFunctionLibrary
{
    GENERATED_BODY()
public:
    /** Run the visibility check after the elevator and camera have moved for this frame. */
    UFUNCTION(BlueprintCallable, Category="Experiment|Timing", meta=(DefaultToSelf="Manager"))
    static void ConfigureProbeTick(AActor* Manager);

    /** One sample per waiting frame. The caller latches the first clear chest ray. */
    UFUNCTION(BlueprintPure, Category="Experiment|Timing")
    static bool IsProbeChestVisible(AActor* Enemy, AActor* LeftDoor, AActor* RightDoor,
        double OpeningStartTime, int64 TrialIndex);

    UFUNCTION(BlueprintPure, Category="Experiment|Timing", meta=(WorldContext="WorldContextObject"))
    static bool IsProbeResponseOpen(const UObject* WorldContextObject, bool WaitingForChest,
        double TargetStartTime, double TargetTime);

    /** Internal helper for TrialExportLibrary to read the latched UTC target onset timestamp without clearing it. */
    static bool PeekLatchedTargetOnsetUtc(int64 TrialIndex, FDateTime& OutOnsetUtc);

    /** Internal helper for TrialExportLibrary to clear the latched timestamp after the row has been written. */
    static void ClearLatchedTargetOnsetUtc(int64 TrialIndex);
};
