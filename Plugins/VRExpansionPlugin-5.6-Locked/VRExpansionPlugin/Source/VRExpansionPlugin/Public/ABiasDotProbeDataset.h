#pragma once

#include "ABiasDatasetLibrary.h"
#include "Math/RandomStream.h"
#include "Subsystems/WorldSubsystem.h"
#include "ABiasDotProbeDataset.generated.h"

class UTexture2D;

UCLASS()
class VREXPANSIONPLUGIN_API UABiasDotProbeDataset : public UWorldSubsystem
{
	GENERATED_BODY()

public:
	void ResolveTrial(int64 TrialNumber, UTexture2D*& Left, UTexture2D*& Right, int64& Target);

	/** Exposed via UPROPERTY for decoupled reflection by TrialExport without cross-plugin dependency. */
	UPROPERTY(Transient)
	int64 LastResolvedTrialNumber = 0;

	UPROPERTY(Transient)
	int32 LastResolvedCsvLine = 0;

	UPROPERTY(Transient)
	FString LastDatasetId;

	UPROPERTY(Transient)
	int32 LastDatasetVersion = 0;

	UPROPERTY(Transient)
	FString LastLeftImagePath;

	UPROPERTY(Transient)
	FString LastRightImagePath;

	UPROPERTY(Transient)
	FString LastCongruentFlag;

	UPROPERTY(Transient)
	TArray<FString> LastExtraHeaders;

	UPROPERTY(Transient)
	TArray<FString> LastExtraValues;

	UPROPERTY(Transient)
	FString LastOrderMode;

	UPROPERTY(Transient)
	int32 LastRandomSeed = 0;

	UPROPERTY(Transient)
	int32 LastPlannedTrialCount = 0;

private:
	friend class UABiasDotProbeLibrary;

	void LoadSelectedDataset();
	bool TryLoadDataset(const FString& Directory, const FString& DatasetId, int32 Version);
	void BuildTrialSchedule(bool bRandomOrder, bool bLoopEnabled, int32 LoopCount, bool bAvoidAdjacentRepeat, int32 Seed);
	void AppendTrialRound();

	UPROPERTY(Transient)
	TMap<FString, TObjectPtr<UTexture2D>> Textures;

	FABiasTrialTable Table;
	TArray<int64> Targets;
	TArray<int32> TrialSchedule;
	// Extra playback rounds must not move the configured completion boundary.
	int32 PlannedTrialCount = 0;
	FRandomStream ScheduleStream;
	bool bActiveLoopEnabled = false;
	bool bActiveRandomOrder = false;
	bool bActiveAvoidAdjacentRepeat = true;
	FString OrderMode;
	int32 EffectiveSeed = 0;
	FString LoadedDatasetId;
	int32 LoadedDatasetVersion = 0;
	bool bTriedToLoad = false;
};

UCLASS()
class VREXPANSIONPLUGIN_API UABiasDotProbeLibrary : public UBlueprintFunctionLibrary
{
	GENERATED_BODY()

public:
	/** Selects the current CSV trial. The existing textures and target are used when no pack is configured. */
	UFUNCTION(BlueprintCallable, Category = "ABias|Dot Probe", meta = (WorldContext = "WorldContextObject", DefaultToSelf = "WorldContextObject"))
	static void ResolveDotProbeTrial(const UObject* WorldContextObject, int64 TrialNumber,
		UTexture2D* DefaultLeft, UTexture2D* DefaultRight, int64 DefaultTarget,
		UTexture2D*& LeftTexture, UTexture2D*& RightTexture, int64& TargetPosition);

	/** Rebuild the current schedule. A zero seed requests a fresh seed. */
	UFUNCTION(BlueprintCallable, Category = "ABias|Dot Probe", meta = (WorldContext = "WorldContextObject", DefaultToSelf = "WorldContextObject"))
	static void ConfigureDotProbePlayback(const UObject* WorldContextObject, bool bRandomOrder, bool bLoopEnabled,
		int32 LoopCount, bool bAvoidAdjacentRepeat, int32 Seed);

	/** True for a one-based trial beyond the configured rounds of a loaded dataset. */
	UFUNCTION(BlueprintPure, Category = "ABias|Dot Probe", meta = (WorldContext = "WorldContextObject", DefaultToSelf = "WorldContextObject"))
	static bool IsDotProbeScheduleCompleted(const UObject* WorldContextObject, int64 TrialNumber);

	/** Returns the effective plan, loading the selected dataset on first use. */
	UFUNCTION(BlueprintCallable, Category = "ABias|Dot Probe", meta = (WorldContext = "WorldContextObject", DefaultToSelf = "WorldContextObject"))
	static void GetDotProbeScheduleInfo(const UObject* WorldContextObject, FString& OutDatasetId, int32& OutVersion,
		FString& OutOrderMode, int32& OutPlannedTrials, int32& OutSeed);
};
