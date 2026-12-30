#include "ABiasDotProbeDataset.h"

#include "Dom/JsonObject.h"
#include "Engine/Engine.h"
#include "Engine/Texture2D.h"
#include "Engine/World.h"
#include "Misc/ConfigCacheIni.h"
#include "Misc/FileHelper.h"
#include "Serialization/JsonSerializer.h"

DEFINE_LOG_CATEGORY_STATIC(LogABiasDotProbe, Log, All);

namespace
{
	const TCHAR* const DotProbeSection = TEXT("ABias.DotProbe");

	bool ReadDotProbeManifest(const FString& Directory, const FString& DatasetId, int32 Version)
	{
		FString Json;
		TSharedPtr<FJsonObject> Manifest;
		if (!FFileHelper::LoadFileToString(Json, *(Directory / TEXT("dataset.json"))) ||
			!FJsonSerializer::Deserialize(TJsonReaderFactory<>::Create(Json), Manifest) || !Manifest)
		{
			return false;
		}

		int32 SchemaVersion = 0;
		int32 StoredVersion = 0;
		FString StoredId;
		FString ExperimentType;
		return Manifest->TryGetNumberField(TEXT("schemaVersion"), SchemaVersion) && SchemaVersion == 1 &&
			Manifest->TryGetNumberField(TEXT("version"), StoredVersion) && StoredVersion == Version &&
			Manifest->TryGetStringField(TEXT("datasetId"), StoredId) && StoredId == DatasetId &&
			Manifest->TryGetStringField(TEXT("experimentType"), ExperimentType) && ExperimentType == TEXT("dotProbe");
	}
}

void UABiasDotProbeDataset::LoadSelectedDataset()
{
	bTriedToLoad = true;
	FString DatasetId;
	GConfig->GetString(DotProbeSection, TEXT("DatasetId"), DatasetId, GGameIni);
	if (DatasetId.IsEmpty())
	{
		return;
	}
	int32 Version = 1;
	GConfig->GetInt(DotProbeSection, TEXT("Version"), Version, GGameIni);
	FGuid Id;
	if (!FGuid::ParseExact(DatasetId, EGuidFormats::DigitsWithHyphens, Id) || Version <= 0)
	{
		UE_LOG(LogABiasDotProbe, Warning, TEXT("The selected dot-probe dataset ID or version is invalid."));
		return;
	}
	const FString Directory = UABiasDatasetLibrary::GetDatasetRoot() / DatasetId / FString::FromInt(Version);
	if (!ReadDotProbeManifest(Directory, DatasetId, Version))
	{
		UE_LOG(LogABiasDotProbe, Warning, TEXT("No published dot-probe dataset at %s."), *Directory);
		return;
	}

	FABiasTrialTable Candidate;
	TArray<FABiasImportIssue> Issues;
	if (!UABiasDatasetLibrary::ReadCsv(Directory / TEXT("trials.csv"), Candidate, Issues) ||
		Candidate.ExperimentType != EABiasExperimentType::DotProbe)
	{
		UE_LOG(LogABiasDotProbe, Warning, TEXT("Unable to read a dot-probe CSV at %s."), *Directory);
		for (const auto& Issue : Issues)
		{
			UE_LOG(LogABiasDotProbe, Warning, TEXT("CSV %d:%d %s"), Issue.CsvLine, Issue.CsvColumn, *Issue.Message);
		}
		return;
	}
	TArray<int64> CandidateTargets;
	for (const FABiasTrialRow& Row : Candidate.Rows)
	{
		const FString Position = Row.Cells[2].TrimStartAndEnd();
		if (Position == TEXT("左") || Position == TEXT("Left"))
		{
			CandidateTargets.Add(1);
		}
		else if (Position == TEXT("右") || Position == TEXT("Right"))
		{
			CandidateTargets.Add(2);
		}
		else
		{
			UE_LOG(LogABiasDotProbe, Warning, TEXT("CSV line %d has an invalid probe position: %s."), Row.CsvLine, *Position);
			return;
		}
	}
	TMap<FString, UTexture2D*> CandidateTextures;
	if (!UABiasDatasetLibrary::PreloadImages(Candidate, Directory / TEXT("images"), CandidateTextures, Issues))
	{
		for (const auto& Issue : Issues)
		{
			UE_LOG(LogABiasDotProbe, Warning, TEXT("CSV %d:%d %s"), Issue.CsvLine, Issue.CsvColumn, *Issue.Message);
		}
		return;
	}
	for (const auto& Texture : CandidateTextures)
	{
		Textures.Add(Texture.Key, Texture.Value);
	}
	Targets = MoveTemp(CandidateTargets);
	Table = MoveTemp(Candidate);
	UE_LOG(LogABiasDotProbe, Display, TEXT("Loaded %d dot-probe CSV rows and %d textures from %s."),
		Table.Rows.Num(), Textures.Num(), *Directory);
}

void UABiasDotProbeDataset::ResolveTrial(int64 TrialNumber, UTexture2D*& Left, UTexture2D*& Right, int64& Target)
{
	if (!bTriedToLoad)
	{
		LoadSelectedDataset();
	}
	if (Table.Rows.IsEmpty() || TrialNumber <= 0)
	{
		return;
	}
	// A short validation pack can be reused across the existing block length.
	const int32 RowIndex = static_cast<int32>((TrialNumber - 1) % Table.Rows.Num());
	const FABiasTrialRow& Row = Table.Rows[RowIndex];
	UTexture2D* ImportedLeft = Textures.FindRef(Row.ImagePaths[0]);
	UTexture2D* ImportedRight = Textures.FindRef(Row.ImagePaths[1]);
	if (!ImportedLeft || !ImportedRight)
	{
		return;
	}
	Left = ImportedLeft;
	Right = ImportedRight;
	Target = Targets[RowIndex];
	UE_LOG(LogABiasDotProbe, Display, TEXT("Trial %lld uses CSV line %d: left=%s right=%s target=%s."),
		TrialNumber, Row.CsvLine, *Row.ImagePaths[0], *Row.ImagePaths[1], Target == 1 ? TEXT("Left") : TEXT("Right"));
}

void UABiasDotProbeLibrary::ResolveDotProbeTrial(const UObject* WorldContextObject, int64 TrialNumber,
	UTexture2D* DefaultLeft, UTexture2D* DefaultRight, int64 DefaultTarget,
	UTexture2D*& LeftTexture, UTexture2D*& RightTexture, int64& TargetPosition)
{
	LeftTexture = DefaultLeft;
	RightTexture = DefaultRight;
	TargetPosition = DefaultTarget;
	if (UWorld* World = WorldContextObject ? WorldContextObject->GetWorld() : nullptr)
	{
		if (UABiasDotProbeDataset* Dataset = World->GetSubsystem<UABiasDotProbeDataset>())
		{
			Dataset->ResolveTrial(TrialNumber, LeftTexture, RightTexture, TargetPosition);
		}
	}
}
