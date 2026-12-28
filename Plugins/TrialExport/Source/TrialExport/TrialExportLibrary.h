#pragma once

#include "Kismet/BlueprintFunctionLibrary.h"
#include "TrialExportLibrary.generated.h"

class UTexture2D;

UCLASS()
class TRIALEXPORT_API UTrialExportLibrary : public UBlueprintFunctionLibrary
{
    GENERATED_BODY()

public:
    /** Call once on entry to Feedback. Keep Session on the trial manager across trials. */
    UFUNCTION(BlueprintCallable, Category="Experiment|Export")
    static bool AppendDotProbeTrial(UPARAM(ref) FString& Session, FString Series,
        int64 CurrentTrialIndex, UTexture2D* LeftPhotoTexture, UTexture2D* RightPhotoTexture,
        int64 TargetPosition, int64 ResponsePosition, bool IsResponded, double ReactionTimeMs,
        double ReactionTimeMsMin, double ReactionTimeMsMax, double FixationPointTime,
        double Interval1Ms, double CueTime, double Interval2Ms, double TargetTime, double FeedbackTime);
};
