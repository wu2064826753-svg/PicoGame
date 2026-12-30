#pragma once

#include "Kismet/BlueprintFunctionLibrary.h"
#include "TrialExportLibrary.generated.h"

class UTexture2D;

UCLASS()
class TRIALEXPORT_API UTrialExportLibrary : public UBlueprintFunctionLibrary
{
    GENERATED_BODY()

public:
    /** Optional: set subject identity (can also be aligned later in desktop tool). */
    UFUNCTION(BlueprintCallable, Category="Experiment|Export")
    static void SetSubjectInfo(FString SubjectUID, FString StudentId, FString Phone, FString Group);

    /** Optional: set current module (PreTest/Train/PostTest) and phase (Practice/Formal). */
    UFUNCTION(BlueprintCallable, Category="Experiment|Export")
    static void SetExperimentStage(FString Module, FString Phase);

    /** Optional: attach eye-tracking summary/reference for the upcoming trial export. */
    UFUNCTION(BlueprintCallable, Category="Experiment|Export")
    static void SetNextTrialEyeData(FString EyeDataPayload);

    /** Optional: configure desktop wireless receiver URL and 4-digit pair code. */
    UFUNCTION(BlueprintCallable, Category="Experiment|Export")
    static void ConfigureWirelessSync(FString ServerUrl, FString PairCode, bool bSaveToDevice);

    /** Optional: trigger non-blocking wireless upload of all local CSV files to desktop receiver. */
    UFUNCTION(BlueprintCallable, Category="Experiment|Export")
    static void SyncAllTrialsToDesktop();

    /** Call once on entry to Feedback. Keep Session on the trial manager across trials. */
    UFUNCTION(BlueprintCallable, Category="Experiment|Export")
    static bool AppendDotProbeTrial(UPARAM(ref) FString& Session, FString Series,
        int64 CurrentTrialIndex, UTexture2D* LeftPhotoTexture, UTexture2D* RightPhotoTexture,
        int64 TargetPosition, int64 ResponsePosition, bool IsResponded, double ReactionTimeMs,
        double ReactionTimeMsMin, double ReactionTimeMsMax, double FixationPointTime,
        double Interval1Ms, double CueTime, double Interval2Ms, double TargetTime, double FeedbackTime);

    /** Future-ready 4-image visual search export (positions: 1=TopLeft, 2=TopRight, 3=BottomLeft, 4=BottomRight). */
    UFUNCTION(BlueprintCallable, Category="Experiment|Export")
    static bool AppendVisualSearchTrial(UPARAM(ref) FString& Session, FString Series,
        int64 CurrentTrialIndex, FString TopLeftImage, FString TopRightImage,
        FString BottomLeftImage, FString BottomRightImage,
        int64 TargetPosition, int64 ResponsePosition, bool IsResponded, double ReactionTimeMs,
        double ReactionTimeMsMin, double ReactionTimeMsMax, double FixationPointTime,
        double IntervalMs, double TargetTime, double FeedbackTime,
        FString TargetOnsetIsoUtc, FString ResponseIsoUtc,
        const TArray<FString>& ExtraHeaders, const TArray<FString>& ExtraValues);
};
