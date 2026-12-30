#include "TrialConfigSubsystem.h"
#include "TrialExportInternal.h"
#include "TrialExportLibrary.h"
#include "Containers/StringConv.h"
#include "Dom/JsonObject.h"
#include "TimerManager.h"
#include "Engine/World.h"
#include "EngineUtils.h"
#include "GameFramework/Actor.h"
#include "HAL/FileManager.h"
#include "Misc/Paths.h"
#include "Serialization/JsonSerializer.h"
#include "UObject/Class.h"
#include "UObject/UObjectGlobals.h"
#include "UObject/UnrealType.h"
#if PLATFORM_ANDROID
#include <cerrno>
#include <cstdio>
#endif

struct FTrialConfig
{
    TMap<FName, double> Times;
    TOptional<FString> Series;
    TOptional<bool> ExportSession;
    TOptional<TrialExport::FStage> PreviousStage;
};

namespace
{
constexpr int32 MaxConfigBytes = 256 * 1024;

enum class EConfigRead { Missing, Failed, Loaded };

// Read the size and payload from the same handle. Never allocate from an unchecked file size.
EConfigRead ReadConfigFile(const FString& Path, FString& Text)
{
    TArray<uint8> Bytes;
#if PLATFORM_ANDROID
    // Match AppendCsvRow: Android's virtual filesystem may remap the absolute JNI path.
    FILE* File = fopen(TCHAR_TO_UTF8(*Path), "rb");
    if (!File)
        return errno == ENOENT ? EConfigRead::Missing : EConfigRead::Failed;
    const long Size = fseek(File, 0, SEEK_END) == 0 ? ftell(File) : -1;
    if (Size > 0 && Size <= MaxConfigBytes && fseek(File, 0, SEEK_SET) == 0)
    {
        Bytes.SetNumUninitialized(static_cast<int32>(Size));
        if (fread(Bytes.GetData(), 1, Bytes.Num(), File) != static_cast<size_t>(Size))
            Bytes.Reset();
    }
    fclose(File);
#else
    IFileManager& Files = IFileManager::Get();
    if (!Files.FileExists(*Path)) return EConfigRead::Missing;
    TUniquePtr<FArchive> File(Files.CreateFileReader(*Path, FILEREAD_Silent));
    if (!File) return EConfigRead::Failed;
    const int64 Size = File->TotalSize();
    if (Size > 0 && Size <= MaxConfigBytes)
    {
        Bytes.SetNumUninitialized(static_cast<int32>(Size));
        File->Serialize(Bytes.GetData(), Size);
        if (File->IsError()) Bytes.Reset();
    }
#endif
    const int32 Offset = Bytes.Num() >= 3 && Bytes[0] == 0xef && Bytes[1] == 0xbb && Bytes[2] == 0xbf ? 3 : 0;
    if (Bytes.Num() <= Offset || Bytes.Contains(0)) return EConfigRead::Failed;
    const int32 Count = Bytes.Num() - Offset;
    const FUTF8ToTCHAR Decoded(reinterpret_cast<const UTF8CHAR*>(Bytes.GetData() + Offset), Count);
    // Reject broken UTF-8 instead of silently replacing bytes in identifiers.
    const FTCHARToUTF8 Encoded(Decoded.Get(), Decoded.Length());
    if (Encoded.Length() != Count || FMemory::Memcmp(Encoded.Get(), Bytes.GetData() + Offset, Count) != 0)
        return EConfigRead::Failed;
    Text = FString(Decoded.Length(), Decoded.Get());
    return EConfigRead::Loaded;
}

struct FTimingField
{
    const TCHAR* Key;
    FName Property;
    double Lower;
    double Upper;
};

const FTimingField SingleTimes[] = {
    {TEXT("fixationPointTimeMs"), TEXT("FixationPointTime"), 0, 30000},
    {TEXT("cueTimeMs"),           TEXT("CueTime"),           0, 30000},
    {TEXT("targetTimeMs"),        TEXT("TargetTime"),       50, 60000},
    {TEXT("feedbackTimeMs"),      TEXT("FeedbackTime"),      0, 30000}
};

struct FTimingRange
{
    FTimingField Min;
    FTimingField Max;
};

const FTimingRange TimeRanges[] = {
    {{TEXT("interval1MinMs"), TEXT("Interval1Min"), 0, 30000},
     {TEXT("interval1MaxMs"), TEXT("Interval1Max"), 0, 30000}},
    {{TEXT("interval2MinMs"), TEXT("Interval2Min"), 0, 30000},
     {TEXT("interval2MaxMs"), TEXT("Interval2Max"), 0, 30000}},
    {{TEXT("reactionTimeMinMs"), TEXT("ReactionTimeMsMin"),  0, 60000},
     {TEXT("reactionTimeMaxMs"), TEXT("ReactionTimeMsMax"), 50, 60000}}
};

bool ReadTime(const FJsonObject& Json, const FTimingField& Field, FTrialConfig& Config)
{
    const auto Value = Json.TryGetField(Field.Key);
    if (!Value) return true;
    double Number;
    if (Value->Type != EJson::Number || !Value->TryGetNumber(Number) ||
        !FMath::IsFinite(Number) || Number < Field.Lower || Number > Field.Upper)
    {
        UE_LOG(LogTrialExport, Warning, TEXT("Config: %s must be a number in [%.0f, %.0f]"),
            Field.Key, Field.Lower, Field.Upper);
        return false;
    }
    Config.Times.Add(Field.Property, Number);
    return true;
}

TOptional<FString> ReadLabel(const FJsonObject& Json, const TCHAR* Key, bool bSeries = false)
{
    const auto Value = Json.TryGetField(Key);
    if (!Value) return {};
    if (Value->Type == EJson::String)
    {
        FString Label = Value->AsString();
        bool bValid = true;
        for (TCHAR Ch : Label)
        {
            if (FChar::IsControl(Ch) || (Ch >= 0x7f && Ch <= 0x9f) || FChar::IsLinebreak(Ch) ||
                Ch == ',' || (bSeries && FCString::Strchr(TEXT("/\\:*?\"<>|"), Ch)))
            {
                bValid = false;
                break;
            }
        }
        Label.TrimStartAndEndInline();
        if (bValid && (bSeries ? Label.Len() >= 1 && Label.Len() <= 48 : Label.Len() <= 32))
            return Label;
    }
    UE_LOG(LogTrialExport, Warning, TEXT("Config: invalid %s, keeping current value"), Key);
    return {};
}

TSharedPtr<FTrialConfig> LoadExperimentConfig()
{
    const FString ExportDir = TrialExport::ResolveExportDirectory();
    if (ExportDir.IsEmpty()) return nullptr;

    FString Text;
    FString Path = ExportDir / TEXT("experiment_config.json");
    EConfigRead Result = ReadConfigFile(Path, Text);
    if (Result == EConfigRead::Missing)
    {
        Path = FPaths::GetPath(ExportDir) / TEXT("ABiasDatasets/experiment_config.json");
        Result = ReadConfigFile(Path, Text);
    }
    if (Result == EConfigRead::Missing) return nullptr;
    if (Result == EConfigRead::Failed)
    {
        UE_LOG(LogTrialExport, Warning, TEXT("Config: cannot read %s (expected non-empty UTF-8, <= 256 KiB)"), *Path);
        return nullptr;
    }

    TSharedPtr<FJsonObject> Json;
    if (!FJsonSerializer::Deserialize(TJsonReaderFactory<>::Create(Text), Json) || !Json)
    {
        UE_LOG(LogTrialExport, Warning, TEXT("Config: invalid JSON object in %s"), *Path);
        return nullptr;
    }
    if (const auto Version = Json->TryGetField(TEXT("schemaVersion")))
    {
        double Number;
        if (Version->Type != EJson::Number || !Version->TryGetNumber(Number) ||
            !FMath::IsFinite(Number) || Number != 1.0)
        {
            UE_LOG(LogTrialExport, Warning, TEXT("Config: unsupported schemaVersion in %s (expected 1)"), *Path);
            return nullptr;
        }
    }
    if (const auto Enabled = Json->TryGetField(TEXT("enabled")))
    {
        if (Enabled->Type != EJson::Boolean)
        {
            UE_LOG(LogTrialExport, Warning, TEXT("Config: enabled must be boolean in %s"), *Path);
            return nullptr;
        }
        if (!Enabled->AsBool())
        {
            UTrialExportLibrary::SetExperimentStage(TEXT(""), TEXT(""));
            UE_LOG(LogTrialExport, Log, TEXT("外部实验参数已禁用，保持蓝图默认值"));
            return nullptr;
        }
    }

    UE_LOG(LogTrialExport, Log, TEXT("Config: loaded %s"), *Path);
    auto Config = MakeShared<FTrialConfig>();
    for (const FTimingField& Field : SingleTimes)
        ReadTime(*Json, Field, *Config);
    for (const FTimingRange& Range : TimeRanges)
    {
        const bool bMinValid = ReadTime(*Json, Range.Min, *Config);
        const bool bMaxValid = ReadTime(*Json, Range.Max, *Config);
        const double* Min = Config->Times.Find(Range.Min.Property);
        const double* Max = Config->Times.Find(Range.Max.Property);
        if (!bMinValid || !bMaxValid || (Min && Max && *Min > *Max))
        {
            Config->Times.Remove(Range.Min.Property);
            Config->Times.Remove(Range.Max.Property);
            UE_LOG(LogTrialExport, Warning, TEXT("Config: skipping invalid range %s / %s"), Range.Min.Key, Range.Max.Key);
        }
    }
    Config->Series = ReadLabel(*Json, TEXT("series"), true);
    if (const auto Export = Json->TryGetField(TEXT("exportSession")))
    {
        if (Export->Type == EJson::Boolean)
            Config->ExportSession = Export->AsBool();
        else
            UE_LOG(LogTrialExport, Warning, TEXT("Config: exportSession must be boolean"));
    }

    const auto Module = ReadLabel(*Json, TEXT("module"));
    const auto Phase = ReadLabel(*Json, TEXT("phase"));
    if (Module.IsSet() || Phase.IsSet())
    {
        const TrialExport::FStage Before = TrialExport::ReadStage();
        Config->PreviousStage = Before;
        const FString& NewModule = Module.Get(Before.Module);
        const FString& NewPhase = Phase.Get(Before.Phase);
        UTrialExportLibrary::SetExperimentStage(NewModule, NewPhase);
        UE_LOG(LogTrialExport, Log, TEXT("Config: Module '%s' -> '%s', Phase '%s' -> '%s'"),
            *Before.Module, *NewModule, *Before.Phase, *NewPhase);
    }
    return Config;
}

bool IsTrialManager(const AActor* Actor)
{
    static const FName ManagerClass(TEXT("BP_TrialManager_C"));
    static const FName ManagerName(TEXT("BP_TrialManager"));
    for (const UClass* Class = Actor->GetClass(); Class; Class = Class->GetSuperClass())
    {
        if (Class->GetFName() == ManagerClass || Class->GetFName() == ManagerName) return true;
    }
    return false;
}

template <typename T>
T* FindProperty(AActor* Actor, FName Name, const TCHAR* Expected)
{
    FProperty* Prop = Actor->GetClass()->FindPropertyByName(Name);
    T* Typed = CastField<T>(Prop);
    if (Typed && Typed->ArrayDim == 1)
    {
        if constexpr (std::is_same_v<T, FNumericProperty>)
        {
            if (Typed->IsFloatingPoint()) return Typed;
        }
        else
            return Typed;
    }
    UE_LOG(LogTrialExport, Warning, TEXT("Config: %s.%s expected %s, found %s"),
        *Actor->GetName(), *Name.ToString(), Expected, Prop ? *Prop->GetCPPType() : TEXT("<missing>"));
    return nullptr;
}

void WriteTime(AActor* Actor, FNumericProperty* Prop, double Value)
{
    void* Address = Prop->ContainerPtrToValuePtr<void>(Actor);
    const double Old = Prop->GetFloatingPointPropertyValue(Address);
    Prop->SetFloatingPointPropertyValue(Address, Value);
    UE_LOG(LogTrialExport, Log, TEXT("Config: %s.%s %.15g -> %.15g"), *Actor->GetName(),
        *Prop->GetName(), Old, Prop->GetFloatingPointPropertyValue(Address));
}

void ApplyRange(AActor* Actor, const FTimingRange& Range, const FTrialConfig& Config)
{
    const double* Min = Config.Times.Find(Range.Min.Property);
    const double* Max = Config.Times.Find(Range.Max.Property);
    if (!Min && !Max) return;

    // Resolve both properties before writing either, including the unmodified blueprint endpoint.
    auto* MinProp = FindProperty<FNumericProperty>(Actor, Range.Min.Property, TEXT("float/double"));
    auto* MaxProp = FindProperty<FNumericProperty>(Actor, Range.Max.Property, TEXT("float/double"));
    if (!MinProp || !MaxProp) return;
    const double Low = Min ? *Min : MinProp->GetFloatingPointPropertyValue(MinProp->ContainerPtrToValuePtr<void>(Actor));
    const double High = Max ? *Max : MaxProp->GetFloatingPointPropertyValue(MaxProp->ContainerPtrToValuePtr<void>(Actor));
    if (!FMath::IsFinite(Low) || !FMath::IsFinite(High) || Low > High)
    {
        UE_LOG(LogTrialExport, Warning, TEXT("Config: %s skipping %s / %s (%.15g, %.15g)"),
            *Actor->GetName(), Range.Min.Key, Range.Max.Key, Low, High);
        return;
    }
    if (Min) WriteTime(Actor, MinProp, *Min);
    if (Max) WriteTime(Actor, MaxProp, *Max);
}

void Inject(AActor* Actor, const FTrialConfig& Config)
{
    for (const FTimingField& Field : SingleTimes)
    {
        if (const double* Value = Config.Times.Find(Field.Property))
        {
            if (auto* Prop = FindProperty<FNumericProperty>(Actor, Field.Property, TEXT("float/double")))
                WriteTime(Actor, Prop, *Value);
        }
    }
    for (const FTimingRange& Range : TimeRanges)
        ApplyRange(Actor, Range, Config);

    if (Config.Series.IsSet())
    {
        if (auto* Prop = FindProperty<FStrProperty>(Actor, TEXT("Series"), TEXT("FString")))
        {
            const FString Old = Prop->GetPropertyValue_InContainer(Actor);
            Prop->SetPropertyValue_InContainer(Actor, Config.Series.GetValue());
            UE_LOG(LogTrialExport, Log, TEXT("Config: %s.Series '%s' -> '%s'"),
                *Actor->GetName(), *Old, *Config.Series.GetValue());
        }
    }
    if (Config.ExportSession.IsSet())
    {
        if (auto* Prop = FindProperty<FBoolProperty>(Actor, TEXT("ExportSession"), TEXT("bool")))
        {
            const bool Old = Prop->GetPropertyValue_InContainer(Actor);
            Prop->SetPropertyValue_InContainer(Actor, Config.ExportSession.GetValue());
            UE_LOG(LogTrialExport, Log, TEXT("Config: %s.ExportSession %s -> %s"), *Actor->GetName(),
                Old ? TEXT("true") : TEXT("false"), Config.ExportSession.GetValue() ? TEXT("true") : TEXT("false"));
        }
    }
}

int64 QueryPlannedTrialCount(UWorld* World)
{
    if (!IsValid(World)) return 0;

    UClass* LibraryClass = FindObject<UClass>(nullptr, TEXT("/Script/VRExpansionPlugin.ABiasDotProbeLibrary"));
    if (!LibraryClass)
    {
        UE_LOG(LogTrialExport, Warning,
            TEXT("Config: cannot find /Script/VRExpansionPlugin.ABiasDotProbeLibrary for planned trial query"));
        return 0;
    }

    UFunction* Func = LibraryClass->FindFunctionByName(FName(TEXT("GetDotProbeScheduleInfo")));
    if (!Func)
    {
        UE_LOG(LogTrialExport, Warning,
            TEXT("Config: ABiasDotProbeLibrary.GetDotProbeScheduleInfo function not found"));
        return 0;
    }

    TArray<uint8> Parms;
    Parms.SetNumZeroed(Func->ParmsSize);
    for (TFieldIterator<FProperty> PropIt(Func); PropIt && (PropIt->PropertyFlags & CPF_Parm); ++PropIt)
        PropIt->InitializeValue_InContainer(Parms.GetData());

    const auto DestroyParms = [Func, &Parms]()
    {
        for (TFieldIterator<FProperty> PropIt(Func); PropIt && (PropIt->PropertyFlags & CPF_Parm); ++PropIt)
            PropIt->DestroyValue_InContainer(Parms.GetData());
    };

    FObjectPropertyBase* WorldContextProp = nullptr;
    FNumericProperty* OutPlannedProp = nullptr;
    for (TFieldIterator<FProperty> PropIt(Func); PropIt && (PropIt->PropertyFlags & CPF_Parm); ++PropIt)
    {
        FProperty* Prop = *PropIt;
        if (Prop->GetFName() == FName(TEXT("WorldContextObject")))
        {
            WorldContextProp = CastField<FObjectPropertyBase>(Prop);
        }
        else if (Prop->GetFName() == FName(TEXT("OutPlannedTrials")))
        {
            FNumericProperty* NumericProp = CastField<FNumericProperty>(Prop);
            if (NumericProp && NumericProp->IsInteger())
                OutPlannedProp = NumericProp;
        }
    }

    if (!WorldContextProp)
    {
        UE_LOG(LogTrialExport, Warning,
            TEXT("Config: GetDotProbeScheduleInfo missing WorldContextObject FObjectPropertyBase parameter"));
        DestroyParms();
        return 0;
    }
    if (!OutPlannedProp)
    {
        UE_LOG(LogTrialExport, Warning,
            TEXT("Config: GetDotProbeScheduleInfo missing OutPlannedTrials integer parameter"));
        DestroyParms();
        return 0;
    }

    UObject* CDO = LibraryClass->GetDefaultObject();
    if (!CDO)
    {
        UE_LOG(LogTrialExport, Warning,
            TEXT("Config: ABiasDotProbeLibrary has no default object"));
        DestroyParms();
        return 0;
    }

    WorldContextProp->SetObjectPropertyValue_InContainer(Parms.GetData(), World);
    CDO->ProcessEvent(Func, Parms.GetData());

    const int64 Planned = OutPlannedProp->GetSignedIntPropertyValue_InContainer(Parms.GetData());
    DestroyParms();
    if (Planned <= 0)
    {
        UE_LOG(LogTrialExport, Log,
            TEXT("Config: active_plan planned trial count unavailable (%lld), keeping blueprint default"),
            static_cast<long long>(Planned));
        return 0;
    }
    return Planned;
}
}

bool UTrialConfigSubsystem::DoesSupportWorldType(EWorldType::Type WorldType) const
{
    return WorldType == EWorldType::Game || WorldType == EWorldType::PIE;
}

void UTrialConfigSubsystem::Initialize(FSubsystemCollectionBase& Collection)
{
    Super::Initialize(Collection);
    InitializedHandle = FWorldDelegates::OnWorldInitializedActors.AddUObject(this, &UTrialConfigSubsystem::OnActorsInitialized);
    SpawnedHandle = GetWorld()->AddOnActorSpawnedHandler(
        FOnActorSpawned::FDelegate::CreateUObject(this, &UTrialConfigSubsystem::ApplyToActor));
}

void UTrialConfigSubsystem::Deinitialize()
{
    FWorldDelegates::OnWorldInitializedActors.Remove(InitializedHandle);
    if (UWorld* World = GetWorld())
    {
        World->GetTimerManager().ClearTimer(NextTickTrialCountTimer);
        World->RemoveOnActorSpawnedHandler(SpawnedHandle);
    }
    NextTickTrialCountTimer.Invalidate();
    if (Config && Config->PreviousStage.IsSet())
        TrialExport::RestoreStageIfUnchanged(Config->PreviousStage.GetValue());
    AppliedActors.Reset();
    TrialCountSyncedActors.Reset();
    Config.Reset();
    bLoadAttempted = false;
    Super::Deinitialize();
}

void UTrialConfigSubsystem::OnActorsInitialized(const FActorsInitializedParams& Params)
{
    if (Params.World == GetWorld()) ScanWorld();
}

void UTrialConfigSubsystem::OnWorldBeginPlay(UWorld& InWorld)
{
    Super::OnWorldBeginPlay(InWorld);
    ScanWorld();
    ScheduleTrialCountSyncNextTick();
}

void UTrialConfigSubsystem::EnsureAppliedForWorld(UWorld* World)
{
    // In UE 5.6 dynamic actors can enter BeginPlay before OnActorSpawned is broadcast.
    if (IsValid(World))
    {
        if (auto* Subsystem = World->GetSubsystem<UTrialConfigSubsystem>())
            Subsystem->ScanWorld();
    }
}

void UTrialConfigSubsystem::EnsureTrialCountSyncedForWorld(UWorld* World)
{
    if (!IsValid(World)) return;
    if (auto* Subsystem = World->GetSubsystem<UTrialConfigSubsystem>())
    {
        for (TActorIterator<AActor> It(World); It; ++It)
            Subsystem->SyncTrialCountForActor(*It);
    }
}

void UTrialConfigSubsystem::ScanWorld()
{
    if (!bLoadAttempted)
    {
        bLoadAttempted = true;
        Config = LoadExperimentConfig();
    }
    if (!Config) return;
    for (TActorIterator<AActor> It(GetWorld()); It; ++It)
        ApplyToActor(*It);
}

void UTrialConfigSubsystem::ApplyToActor(AActor* Actor)
{
    // Spawns before world initialization are covered by the initial scan.
    if (!IsValid(Actor) || Actor->GetWorld() != GetWorld() || !IsTrialManager(Actor)) return;
    if (Config && !AppliedActors.Contains(Actor))
    {
        AppliedActors.Add(Actor);
        Inject(Actor, *Config);
    }
    // Trial count sync is independent of experiment_config.json and must run after BeginPlay has written 9.
    ScheduleTrialCountSyncNextTick();
}

void UTrialConfigSubsystem::ScheduleTrialCountSyncNextTick()
{
    UWorld* World = GetWorld();
    if (!IsValid(World) || NextTickTrialCountTimer.IsValid()) return;
    NextTickTrialCountTimer = World->GetTimerManager().SetTimerForNextTick(
        FTimerDelegate::CreateUObject(this, &UTrialConfigSubsystem::SyncTrialCountNextTick));
}

void UTrialConfigSubsystem::SyncTrialCountNextTick()
{
    NextTickTrialCountTimer.Invalidate();
    EnsureTrialCountSyncedForWorld(GetWorld());
}

void UTrialConfigSubsystem::SyncTrialCountForActor(AActor* Actor)
{
    UWorld* World = GetWorld();
    if (!IsValid(World) || !IsValid(Actor) || Actor->GetWorld() != World || !IsTrialManager(Actor)) return;
    if (TrialCountSyncedActors.Contains(Actor)) return;

    const int64 PlannedTrials = QueryPlannedTrialCount(World);
    if (PlannedTrials <= 0)
    {
        UE_LOG(LogTrialExport, Log,
            TEXT("Config: %s.PointExperimentCount kept blueprint default (active_plan planned trials unavailable)"),
            *Actor->GetName());
        return;
    }

    FNumericProperty* NumProp = CastField<FNumericProperty>(
        Actor->GetClass()->FindPropertyByName(FName(TEXT("PointExperimentCount"))));
    if (!NumProp || !NumProp->IsInteger() || NumProp->ArrayDim != 1)
    {
        UE_LOG(LogTrialExport, Warning,
            TEXT("Config: %s.PointExperimentCount expected integer property, found %s"),
            *Actor->GetName(), NumProp ? *NumProp->GetCPPType() : TEXT("<missing>"));
        return;
    }

    void* Address = NumProp->ContainerPtrToValuePtr<void>(Actor);
    const int64 OldVal = NumProp->GetSignedIntPropertyValue(Address);
    NumProp->SetIntPropertyValue(Address, PlannedTrials);
    TrialCountSyncedActors.Add(Actor);
    UE_LOG(LogTrialExport, Log,
        TEXT("Config: %s.PointExperimentCount %lld -> %lld (from active_plan)"),
        *Actor->GetName(), static_cast<long long>(OldVal), static_cast<long long>(PlannedTrials));
}
