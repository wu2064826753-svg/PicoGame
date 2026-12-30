#pragma once

#include "ABiasDatasetLibrary.h"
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

private:
	void LoadSelectedDataset();

	UPROPERTY(Transient)
	TMap<FString, TObjectPtr<UTexture2D>> Textures;

	FABiasTrialTable Table;
	TArray<int64> Targets;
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
};
