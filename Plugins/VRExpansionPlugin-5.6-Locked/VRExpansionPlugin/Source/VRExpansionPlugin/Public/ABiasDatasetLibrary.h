#pragma once

#include "CoreMinimal.h"
#include "Engine/AssetUserData.h"
#include "Kismet/BlueprintFunctionLibrary.h"
#include "ABiasDatasetLibrary.generated.h"

class UTexture2D;

/** Attached to runtime-decoded stimulus textures so export logs keep the real image path. */
UCLASS()
class VREXPANSIONPLUGIN_API UABiasImageSourceUserData : public UAssetUserData
{
	GENERATED_BODY()

public:
	UPROPERTY()
	FString SourceImagePath;
};

UENUM(BlueprintType)
enum class EABiasExperimentType : uint8
{
	Unknown,
	DotProbe,
	VisualSearch
};

USTRUCT(BlueprintType)
struct FABiasImportIssue
{
	GENERATED_BODY()

	UPROPERTY(BlueprintReadOnly, Category = "ABias")
	int32 CsvLine = 0;

	UPROPERTY(BlueprintReadOnly, Category = "ABias")
	int32 CsvColumn = 0;

	UPROPERTY(BlueprintReadOnly, Category = "ABias")
	FString Message;
};

USTRUCT(BlueprintType)
struct FABiasTrialRow
{
	GENERATED_BODY()

	UPROPERTY(BlueprintReadOnly, Category = "ABias")
	int32 CsvLine = 0;

	UPROPERTY(BlueprintReadOnly, Category = "ABias")
	TArray<FString> Cells;

	UPROPERTY(BlueprintReadOnly, Category = "ABias")
	TArray<FString> ImagePaths;
};

USTRUCT(BlueprintType)
struct FABiasTrialTable
{
	GENERATED_BODY()

	UPROPERTY(BlueprintReadOnly, Category = "ABias")
	EABiasExperimentType ExperimentType = EABiasExperimentType::Unknown;

	UPROPERTY(BlueprintReadOnly, Category = "ABias")
	TArray<FString> Headers;

	UPROPERTY(BlueprintReadOnly, Category = "ABias")
	TArray<FABiasTrialRow> Rows;
};

USTRUCT(BlueprintType)
struct FABiasDatasetVersion
{
	GENERATED_BODY()

	UPROPERTY(BlueprintReadOnly, Category = "ABias")
	FString DatasetId;

	UPROPERTY(BlueprintReadOnly, Category = "ABias")
	int32 Version = 0;

	UPROPERTY(BlueprintReadOnly, Category = "ABias")
	FString CsvFile;

	UPROPERTY(BlueprintReadOnly, Category = "ABias")
	FString ImageDirectory;

	UPROPERTY(BlueprintReadOnly, Category = "ABias")
	int32 TrialCount = 0;

	UPROPERTY(BlueprintReadOnly, Category = "ABias")
	int32 ImageCount = 0;
};

UCLASS()
class VREXPANSIONPLUGIN_API UABiasDatasetLibrary : public UBlueprintFunctionLibrary
{
	GENERATED_BODY()

public:
	/** Directory for incoming and imported experiment materials on this device. */
	UFUNCTION(BlueprintPure, Category = "ABias|Experiment Files")
	static FString GetDatasetRoot();

	/** Parse a Unity-format UTF-8 CSV and return the trial rows and stimulus paths. */
	UFUNCTION(BlueprintCallable, Category = "ABias|Experiment Files")
	static bool ReadCsv(const FString& CsvFile, FABiasTrialTable& Table, TArray<FABiasImportIssue>& Issues);

	/** Decode a PNG or JPEG and create a runtime texture for UI or materials. */
	UFUNCTION(BlueprintCallable, Category = "ABias|Experiment Files")
	static bool LoadImage(const FString& ImageFile, UTexture2D*& Texture, FString& Error);

	/** Check all image references and decode the referenced files without storing a dataset. */
	UFUNCTION(BlueprintCallable, Category = "ABias|Experiment Files")
	static bool ValidateDataset(const FString& CsvFile, const FString& ImageDirectory, FABiasTrialTable& Table,
		TArray<FABiasImportIssue>& Issues);

	/** Publish a new dataset at version 1. Outputs stay empty if any part of the import fails. */
	UFUNCTION(BlueprintCallable, Category = "ABias|Experiment Files")
	static bool ImportDataset(const FString& CsvFile, const FString& ImageDirectory, FABiasDatasetVersion& Dataset,
		TArray<FABiasImportIssue>& Issues);

	/** Load all referenced textures before a trial block. Retain Textures while the block runs. */
	UFUNCTION(BlueprintCallable, Category = "ABias|Experiment Files")
	static bool PreloadImages(const FABiasTrialTable& Table, const FString& ImageDirectory,
		TMap<FString, UTexture2D*>& Textures, TArray<FABiasImportIssue>& Issues);
};
