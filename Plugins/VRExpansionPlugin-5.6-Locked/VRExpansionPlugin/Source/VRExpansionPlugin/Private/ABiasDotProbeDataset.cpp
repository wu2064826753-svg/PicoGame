#include "ABiasDotProbeDataset.h"

#include "Dom/JsonObject.h"
#include "Engine/Engine.h"
#include "Engine/Texture2D.h"
#include "Engine/World.h"
#include "HAL/FileManager.h"
#include "Misc/ConfigCacheIni.h"
#include "Misc/DateTime.h"
#include "Misc/FileHelper.h"
#include "Misc/Guid.h"
#include "Serialization/JsonSerializer.h"

DEFINE_LOG_CATEGORY_STATIC(LogABiasDotProbe, Log, All);

namespace
{
	const TCHAR* const DotProbeSection = TEXT("ABias.DotProbe");

	struct FDotProbePlan
	{
		FString DatasetId;
		int32 Version = 1;
		bool bRandomOrder = true;
		bool bLoopEnabled = true;
		int32 LoopCount = 1;
		bool bAvoidAdjacentRepeat = true;
		int32 Seed = 0;
	};

	bool ReadDotProbePlan(const FString& Path, FDotProbePlan& Plan)
	{
		FString Json;
		TSharedPtr<FJsonObject> Object;
		if (!FFileHelper::LoadFileToString(Json, *Path) ||
			!FJsonSerializer::Deserialize(TJsonReaderFactory<>::Create(Json), Object) || !Object)
		{
			return false;
		}

		// Reject fractional numbers and implicit string/boolean conversions in plan fields.
		const auto ReadInt = [&Object](const TCHAR* Key, int32& Value)
		{
			double Number = 0;
			return Object->HasTypedField<EJson::Number>(Key) && Object->TryGetNumberField(Key, Number) &&
				Object->TryGetNumberField(Key, Value) && Number == Value;
		};
		int32 SchemaVersion = 0;
		FString Mode = TEXT("random");
		if (!ReadInt(TEXT("schemaVersion"), SchemaVersion) || SchemaVersion != 1 ||
			!Object->TryGetStringField(TEXT("datasetId"), Plan.DatasetId) ||
			!ReadInt(TEXT("version"), Plan.Version) ||
			(Object->HasField(TEXT("orderMode")) && !Object->TryGetStringField(TEXT("orderMode"), Mode)) ||
			(Object->HasField(TEXT("loopCount")) && !ReadInt(TEXT("loopCount"), Plan.LoopCount)) ||
			(Object->HasField(TEXT("seed")) && !ReadInt(TEXT("seed"), Plan.Seed)))
		{
			return false;
		}
		Plan.bRandomOrder = Mode.Equals(TEXT("random"), ESearchCase::IgnoreCase);
		if (!Plan.bRandomOrder && !Mode.Equals(TEXT("sequential"), ESearchCase::IgnoreCase))
		{
			return false;
		}
		const auto ReadOptionalBool = [&Object](const TCHAR* Key, bool& Value)
		{
			return !Object->HasField(Key) ||
				(Object->HasTypedField<EJson::Boolean>(Key) && Object->TryGetBoolField(Key, Value));
		};
		return ReadOptionalBool(TEXT("loopEnabled"), Plan.bLoopEnabled) &&
			ReadOptionalBool(TEXT("avoidAdjacentRepeat"), Plan.bAvoidAdjacentRepeat);
	}

	UABiasDotProbeDataset* GetDotProbeDataset(const UObject* WorldContextObject)
	{
		UWorld* World = WorldContextObject ? WorldContextObject->GetWorld() : nullptr;
		return World ? World->GetSubsystem<UABiasDotProbeDataset>() : nullptr;
	}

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

	FString ResolveCongruentFlag(const FABiasTrialTable& Table, const FABiasTrialRow& Row, int64 Target)
	{
		for (int32 i = 0; i < Table.Headers.Num() && i < Row.Cells.Num(); ++i)
		{
			const FString Header = Table.Headers[i].TrimStartAndEnd();
			const FString Cell = Row.Cells[i].TrimStartAndEnd();
			if (Header == TEXT("情绪面孔位置"))
			{
				int64 EmotionSide = 0;
				if (Cell == TEXT("1") || Cell == TEXT("左") || Cell.Equals(TEXT("Left"), ESearchCase::IgnoreCase))
				{
					EmotionSide = 1;
				}
				else if (Cell == TEXT("2") || Cell == TEXT("右") || Cell.Equals(TEXT("Right"), ESearchCase::IgnoreCase))
				{
					EmotionSide = 2;
				}
				if (EmotionSide != 0 && (Target == 1 || Target == 2))
				{
					return EmotionSide == Target ? TEXT("1") : TEXT("0");
				}
			}
		}
		for (int32 i = 0; i < Table.Headers.Num() && i < Row.Cells.Num(); ++i)
		{
			const FString Header = Table.Headers[i].TrimStartAndEnd();
			const FString Cell = Row.Cells[i].TrimStartAndEnd();
			if (Header == TEXT("探测点一致性") || Header == TEXT("探点一致"))
			{
				if (Cell == TEXT("1") || Cell == TEXT("一致") || Cell == TEXT("同侧"))
				{
					return TEXT("1");
				}
				if (Cell == TEXT("0") || Cell == TEXT("2") || Cell == TEXT("不一致") || Cell == TEXT("异侧"))
				{
					return TEXT("0");
				}
			}
		}
		return FString();
	}
}

void UABiasDotProbeDataset::LoadSelectedDataset()
{
	if (bTriedToLoad)
	{
		return;
	}
	bTriedToLoad = true;
	const FString Root = UABiasDatasetLibrary::GetDatasetRoot();
	const FString PlanPath = Root / TEXT("active_plan.json");
	if (IFileManager::Get().FileExists(*PlanPath))
	{
		FDotProbePlan Plan;
		if (ReadDotProbePlan(PlanPath, Plan) && TryLoadDataset(Root, Plan.DatasetId, Plan.Version))
		{
			BuildTrialSchedule(Plan.bRandomOrder, Plan.bLoopEnabled, Plan.LoopCount, Plan.bAvoidAdjacentRepeat, Plan.Seed);
			return;
		}
		UE_LOG(LogABiasDotProbe, Warning, TEXT("Unable to activate %s. Falling back to Game.ini."), *PlanPath);
	}

	FString DatasetId;
	GConfig->GetString(DotProbeSection, TEXT("DatasetId"), DatasetId, GGameIni);
	if (DatasetId.IsEmpty())
	{
		return;
	}
	int32 Version = 1;
	GConfig->GetInt(DotProbeSection, TEXT("Version"), Version, GGameIni);
	if (TryLoadDataset(Root, DatasetId, Version))
	{
		BuildTrialSchedule(false, false, 1, true, 0);
	}
}

bool UABiasDotProbeDataset::TryLoadDataset(const FString& Root, const FString& DatasetId, int32 Version)
{
	FGuid Id;
	if (!FGuid::ParseExact(DatasetId, EGuidFormats::DigitsWithHyphens, Id) || Version <= 0)
	{
		UE_LOG(LogABiasDotProbe, Warning, TEXT("The selected dot-probe dataset ID or version is invalid."));
		return false;
	}
	const FString Directory = Root / DatasetId / FString::FromInt(Version);
	if (!ReadDotProbeManifest(Directory, DatasetId, Version))
	{
		UE_LOG(LogABiasDotProbe, Warning, TEXT("No published dot-probe dataset at %s."), *Directory);
		return false;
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
		return false;
	}
	TArray<int64> CandidateTargets;
	for (const FABiasTrialRow& Row : Candidate.Rows)
	{
		const FString Position = Row.Cells[2].TrimStartAndEnd();
		if (Position == TEXT("左") || Position.Equals(TEXT("Left"), ESearchCase::IgnoreCase))
		{
			CandidateTargets.Add(1);
		}
		else if (Position == TEXT("右") || Position.Equals(TEXT("Right"), ESearchCase::IgnoreCase))
		{
			CandidateTargets.Add(2);
		}
		else
		{
			UE_LOG(LogABiasDotProbe, Warning, TEXT("CSV line %d has an invalid probe position: %s."), Row.CsvLine, *Position);
			return false;
		}
	}
	TMap<FString, UTexture2D*> CandidateTextures;
	if (!UABiasDatasetLibrary::PreloadImages(Candidate, Directory / TEXT("images"), CandidateTextures, Issues))
	{
		for (const auto& Issue : Issues)
		{
			UE_LOG(LogABiasDotProbe, Warning, TEXT("CSV %d:%d %s"), Issue.CsvLine, Issue.CsvColumn, *Issue.Message);
		}
		return false;
	}
	for (const auto& Texture : CandidateTextures)
	{
		Textures.Add(Texture.Key, Texture.Value);
	}
	Targets = MoveTemp(CandidateTargets);
	Table = MoveTemp(Candidate);
	LoadedDatasetId = DatasetId;
	LoadedDatasetVersion = Version;
	UE_LOG(LogABiasDotProbe, Display, TEXT("Loaded %d dot-probe CSV rows and %d textures from %s."),
		Table.Rows.Num(), Textures.Num(), *Directory);
	return true;
}

void UABiasDotProbeDataset::BuildTrialSchedule(bool bRandomOrder, bool bLoopEnabled, int32 LoopCount,
	bool bAvoidAdjacentRepeat, int32 Seed)
{
	const int32 RowCount = Table.Rows.Num();
	const int32 Rounds = bLoopEnabled ? FMath::Clamp(LoopCount, 1, 100) : 1;
	OrderMode = bRandomOrder ? TEXT("random") : TEXT("sequential");
	EffectiveSeed = Seed;
	if (EffectiveSeed == 0)
	{
		const uint32 TimeHash = GetTypeHash(FDateTime::UtcNow().GetTicks());
		const uint32 MixedSeed = HashCombine(TimeHash, GetTypeHash(FGuid::NewGuid()));
		EffectiveSeed = FMath::Max(1, static_cast<int32>(MixedSeed & MAX_int32));
	}

	bActiveLoopEnabled = bLoopEnabled;
	bActiveRandomOrder = bRandomOrder;
	bActiveAvoidAdjacentRepeat = bAvoidAdjacentRepeat;
	ScheduleStream.Initialize(EffectiveSeed);
	TrialSchedule.Reset();
	PlannedTrialCount = 0;
	if (RowCount > MAX_int32 / Rounds)
	{
		UE_LOG(LogABiasDotProbe, Warning, TEXT("Dot-probe schedule exceeds the array size limit."));
		return;
	}
	TrialSchedule.Reserve(RowCount * Rounds);
	for (int32 Lap = 0; Lap < Rounds; ++Lap)
	{
		AppendTrialRound();
	}
	PlannedTrialCount = TrialSchedule.Num();
}

void UABiasDotProbeDataset::AppendTrialRound()
{
	const int32 RowCount = Table.Rows.Num();
	const int32 Start = TrialSchedule.Num();
	for (int32 Index = 0; Index < RowCount; ++Index)
	{
		TrialSchedule.Add(Index);
	}
	if (bActiveRandomOrder)
	{
		for (int32 Index = RowCount - 1; Index > 0; --Index)
		{
			TrialSchedule.Swap(Start + Index, Start + ScheduleStream.RandRange(0, Index));
		}
		if (bActiveAvoidAdjacentRepeat && RowCount > 1 && Start > 0 && TrialSchedule[Start] == TrialSchedule[Start - 1])
		{
			TrialSchedule.Swap(Start, Start + ScheduleStream.RandRange(1, RowCount - 1));
		}
	}
}

void UABiasDotProbeDataset::ResolveTrial(int64 TrialNumber, UTexture2D*& Left, UTexture2D*& Right, int64& Target)
{
	LastResolvedTrialNumber = 0;
	LastResolvedCsvLine = 0;
	LastDatasetId.Reset();
	LastDatasetVersion = 0;
	LastOrderMode.Reset();
	LastRandomSeed = 0;
	LastPlannedTrialCount = 0;
	LastLeftImagePath.Reset();
	LastRightImagePath.Reset();
	LastCongruentFlag.Reset();
	LastExtraHeaders.Reset();
	LastExtraValues.Reset();

	LoadSelectedDataset();
	if (TrialSchedule.IsEmpty() || TrialNumber <= 0)
	{
		return;
	}
	if (TrialNumber > TrialSchedule.Num())
	{
		if (!bActiveLoopEnabled)
		{
			UE_LOG(LogABiasDotProbe, Warning, TEXT("Trial %lld exceeds the non-looping schedule of %d trials."),
				TrialNumber, TrialSchedule.Num());
			return;
		}
		const int32 RowCount = Table.Rows.Num();
		if (TrialNumber > (MAX_int32 / RowCount) * RowCount)
		{
			UE_LOG(LogABiasDotProbe, Warning, TEXT("Trial %lld exceeds the schedule size limit."), TrialNumber);
			return;
		}
		while (TrialNumber > TrialSchedule.Num())
		{
			AppendTrialRound();
		}
	}
	const int32 ScheduleIndex = static_cast<int32>(TrialNumber - 1);
	const int32 RowIndex = TrialSchedule[ScheduleIndex];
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
	LastResolvedTrialNumber = TrialNumber;
	LastResolvedCsvLine = Row.CsvLine;
	LastDatasetId = LoadedDatasetId;
	LastDatasetVersion = LoadedDatasetVersion;
	LastOrderMode = OrderMode;
	LastRandomSeed = EffectiveSeed;
	LastPlannedTrialCount = PlannedTrialCount;
	LastLeftImagePath = Row.ImagePaths[0];
	LastRightImagePath = Row.ImagePaths[1];
	LastCongruentFlag = ResolveCongruentFlag(Table, Row, Target);
	for (int32 Col = 3; Col < Table.Headers.Num() && Col < Row.Cells.Num(); ++Col)
	{
		LastExtraHeaders.Add(Table.Headers[Col]);
		LastExtraValues.Add(Row.Cells[Col]);
	}
	UE_LOG(LogABiasDotProbe, Display, TEXT("Trial %lld order=%s seed=%d csvLine=%d left=%s right=%s target=%s."),
		TrialNumber, *LastOrderMode, LastRandomSeed, LastResolvedCsvLine, *LastLeftImagePath, *LastRightImagePath,
		Target == 1 ? TEXT("Left") : TEXT("Right"));
}

void UABiasDotProbeLibrary::ResolveDotProbeTrial(const UObject* WorldContextObject, int64 TrialNumber,
	UTexture2D* DefaultLeft, UTexture2D* DefaultRight, int64 DefaultTarget,
	UTexture2D*& LeftTexture, UTexture2D*& RightTexture, int64& TargetPosition)
{
	LeftTexture = DefaultLeft;
	RightTexture = DefaultRight;
	TargetPosition = DefaultTarget;
	if (UABiasDotProbeDataset* Dataset = GetDotProbeDataset(WorldContextObject))
	{
		Dataset->ResolveTrial(TrialNumber, LeftTexture, RightTexture, TargetPosition);
	}
}

void UABiasDotProbeLibrary::ConfigureDotProbePlayback(const UObject* WorldContextObject, bool bRandomOrder,
	bool bLoopEnabled, int32 LoopCount, bool bAvoidAdjacentRepeat, int32 Seed)
{
	if (UABiasDotProbeDataset* Dataset = GetDotProbeDataset(WorldContextObject))
	{
		Dataset->LoadSelectedDataset();
		if (!Dataset->Table.Rows.IsEmpty())
		{
			Dataset->BuildTrialSchedule(bRandomOrder, bLoopEnabled, LoopCount, bAvoidAdjacentRepeat, Seed);
		}
	}
}

bool UABiasDotProbeLibrary::IsDotProbeScheduleCompleted(const UObject* WorldContextObject, int64 TrialNumber)
{
	if (UABiasDotProbeDataset* Dataset = GetDotProbeDataset(WorldContextObject))
	{
		Dataset->LoadSelectedDataset();
		return Dataset->PlannedTrialCount > 0 && TrialNumber > Dataset->PlannedTrialCount;
	}
	return false;
}

void UABiasDotProbeLibrary::GetDotProbeScheduleInfo(const UObject* WorldContextObject, FString& OutDatasetId,
	int32& OutVersion, FString& OutOrderMode, int32& OutPlannedTrials, int32& OutSeed)
{
	OutDatasetId.Reset();
	OutVersion = 0;
	OutOrderMode.Reset();
	OutPlannedTrials = 0;
	OutSeed = 0;
	if (UABiasDotProbeDataset* Dataset = GetDotProbeDataset(WorldContextObject))
	{
		Dataset->LoadSelectedDataset();
		OutDatasetId = Dataset->LoadedDatasetId;
		OutVersion = Dataset->LoadedDatasetVersion;
		OutOrderMode = Dataset->OrderMode;
		OutPlannedTrials = Dataset->PlannedTrialCount;
		OutSeed = Dataset->EffectiveSeed;
	}
}
