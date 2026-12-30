#include "TrialExportLibrary.h"
#include "TrialExportInternal.h"
#include "TrialConfigSubsystem.h"
#include "ProbeTimingLibrary.h"
#include "TrialWirelessSync.h"
#include "Containers/StringConv.h"
#include "Engine/AssetUserData.h"
#include "Engine/Engine.h"
#include "Engine/Texture2D.h"
#include "Engine/World.h"
#include "HAL/CriticalSection.h"
#include "HAL/FileManager.h"
#include "Misc/FileHelper.h"
#include "Misc/Paths.h"
#include "Misc/ScopeLock.h"
#include "Modules/ModuleManager.h"
#include "Serialization/Archive.h"
#include "Subsystems/WorldSubsystem.h"
#include "UObject/UnrealType.h"
#if PLATFORM_ANDROID
#include "Android/AndroidJavaEnv.h"
#include <cerrno>
#include <cstdio>
#include <sys/stat.h>
#endif

class FTrialExportModule : public IModuleInterface
{
public:
    virtual void StartupModule() override
    {
        FTrialWirelessSync::Get().PreloadNetworkModules();
    }

    virtual void ShutdownModule() override
    {
        FTrialWirelessSync::Get().Shutdown();
    }
};

IMPLEMENT_MODULE(FTrialExportModule, TrialExport)
DEFINE_LOG_CATEGORY(LogTrialExport);

namespace
{
struct FSessionContextState
{
    FCriticalSection Mutex;
    FString SubjectUID;
    FString StudentId;
    FString Phone;
    FString Group;
    TrialExport::FStage Stage;
    FString PendingEyeData;
};

FSessionContextState& GetContextState()
{
    static FSessionContextState State;
    return State;
}

struct FResolvedDatasetMeta
{
    bool bMatched = false;
    FString LeftImagePath;
    FString RightImagePath;
    FString CongruentFlag;
    TArray<FString> ExtraHeaders;
    TArray<FString> ExtraValues;
};

const TArray<FString>& DotProbeBaseHeaders()
{
    static const TArray<FString> Headers{
        TEXT("TimeUTC"), TEXT("SubjectUID"), TEXT("StudentId"), TEXT("Phone"), TEXT("Group"),
        TEXT("Module"), TEXT("Phase"), TEXT("Series"), TEXT("Trial"),
        TEXT("LeftImage"), TEXT("RightImage"), TEXT("Target"), TEXT("TargetCongruent"),
        TEXT("RESP"), TEXT("RT_ms"), TEXT("TargetOnsetUTC"), TEXT("ResponseUTC"),
        TEXT("ACC"), TEXT("Timeout"), TEXT("ValidRT"),
        TEXT("Fixation_ms"), TEXT("Interval1_ms"), TEXT("Cue_ms"), TEXT("Interval2_ms"),
        TEXT("TargetLimit_ms"), TEXT("Feedback_ms"), TEXT("MinRT_ms"), TEXT("MaxRT_ms"),
        TEXT("RTOrigin"), TEXT("EyeGazeData")
    };
    return Headers;
}

const TArray<FString>& VisualSearchBaseHeaders()
{
    static const TArray<FString> Headers{
        TEXT("TimeUTC"), TEXT("SubjectUID"), TEXT("StudentId"), TEXT("Phone"), TEXT("Group"),
        TEXT("Module"), TEXT("Phase"), TEXT("Series"), TEXT("Trial"),
        TEXT("TopLeftImage"), TEXT("TopRightImage"), TEXT("BottomLeftImage"), TEXT("BottomRightImage"),
        TEXT("Target"), TEXT("RESP"), TEXT("RT_ms"), TEXT("TargetOnsetUTC"), TEXT("ResponseUTC"),
        TEXT("ACC"), TEXT("Timeout"), TEXT("ValidRT"),
        TEXT("Fixation_ms"), TEXT("Interval3_ms"), TEXT("TargetLimit_ms"), TEXT("Feedback_ms"),
        TEXT("MinRT_ms"), TEXT("MaxRT_ms"), TEXT("RTOrigin"), TEXT("EyeGazeData")
    };
    return Headers;
}

FString Side2(int64 Position)
{
    return Position == 1 ? TEXT("Left") : Position == 2 ? TEXT("Right") : TEXT("Unknown");
}

FString Side4(int64 Position)
{
    switch (Position)
    {
    case 1: return TEXT("TopLeft");
    case 2: return TEXT("TopRight");
    case 3: return TEXT("BottomLeft");
    case 4: return TEXT("BottomRight");
    default: return TEXT("Unknown");
    }
}

FString CsvEscape(const FString& Value)
{
    return TEXT("\"") + Value.Replace(TEXT("\""), TEXT("\"\"")) + TEXT("\"");
}

FString JoinCsvLine(const TArray<FString>& Fields, const TSet<int32>& RawNumericIndices)
{
    FString Out;
    Out.Reserve(512);
    for (int32 i = 0; i < Fields.Num(); ++i)
    {
        if (i > 0)
        {
            Out.AppendChar(TEXT(','));
        }
        if (RawNumericIndices.Contains(i))
        {
            Out.Append(Fields[i]);
        }
        else
        {
            Out.Append(CsvEscape(Fields[i]));
        }
    }
    Out.Append(TEXT("\r\n"));
    return Out;
}

/** Read real external image path attached by ABiasDatasetLibrary without cross-plugin dependency. */
FString ResolveTextureImagePath(UTexture2D* Texture)
{
    if (!IsValid(Texture))
    {
        return FString();
    }
    if (const TArray<UAssetUserData*>* UserDataArray = Texture->GetAssetUserDataArray())
    {
        for (UAssetUserData* Data : *UserDataArray)
        {
            if (!IsValid(Data))
            {
                continue;
            }
            if (const FStrProperty* PathProp = FindFProperty<FStrProperty>(Data->GetClass(), TEXT("SourceImagePath")))
            {
                const FString* StoredPath = PathProp->ContainerPtrToValuePtr<FString>(Data);
                if (StoredPath && !StoredPath->IsEmpty())
                {
                    return *StoredPath;
                }
            }
        }
    }
    return GetPathNameSafe(Texture);
}

bool ReadStringArrayProperty(UObject* Obj, const TCHAR* PropName, TArray<FString>& OutValues)
{
    const FArrayProperty* ArrayProp = FindFProperty<FArrayProperty>(Obj->GetClass(), PropName);
    if (!ArrayProp)
    {
        return false;
    }
    const FStrProperty* InnerStr = CastField<FStrProperty>(ArrayProp->Inner);
    if (!InnerStr)
    {
        return false;
    }
    FScriptArrayHelper Helper(ArrayProp, ArrayProp->ContainerPtrToValuePtr<void>(Obj));
    OutValues.Reset(Helper.Num());
    for (int32 i = 0; i < Helper.Num(); ++i)
    {
        OutValues.Add(InnerStr->GetPropertyValue(Helper.GetRawPtr(i)));
    }
    return true;
}

bool ReadStringProperty(UObject* Obj, const TCHAR* PropName, FString& OutValue)
{
    if (const FStrProperty* Prop = FindFProperty<FStrProperty>(Obj->GetClass(), PropName))
    {
        OutValue = Prop->GetPropertyValue_InContainer(Obj);
        return true;
    }
    return false;
}

UWorld* ResolveActiveGameWorld()
{
    if (!GEngine)
    {
        return nullptr;
    }
    for (const FWorldContext& Context : GEngine->GetWorldContexts())
    {
        UWorld* World = Context.World();
        if (IsValid(World) && (World->WorldType == EWorldType::Game || World->WorldType == EWorldType::PIE))
        {
            return World;
        }
    }
    return nullptr;
}

/** Pass through control columns from D onward and the resolved trial's playback metadata. */
FResolvedDatasetMeta QueryDotProbeDatasetMeta(int64 CurrentTrialIndex)
{
    FResolvedDatasetMeta Meta;
    if (!GEngine)
    {
        return Meta;
    }
    for (const FWorldContext& Context : GEngine->GetWorldContexts())
    {
        UWorld* World = Context.World();
        if (!World || (World->WorldType != EWorldType::Game && World->WorldType != EWorldType::PIE))
        {
            continue;
        }
        const TArray<UWorldSubsystem*> Subsystems = World->GetSubsystemArrayCopy<UWorldSubsystem>();
        for (UWorldSubsystem* Sub : Subsystems)
        {
            if (!IsValid(Sub) || Sub->GetClass()->GetName() != TEXT("ABiasDotProbeDataset"))
            {
                continue;
            }
            const FInt64Property* TrialProp = FindFProperty<FInt64Property>(Sub->GetClass(), TEXT("LastResolvedTrialNumber"));
            if (!TrialProp)
            {
                continue;
            }
            const int64 LastTrial = TrialProp->GetPropertyValue_InContainer(Sub);
            if (LastTrial <= 0 || LastTrial != CurrentTrialIndex)
            {
                continue;
            }
            FString LeftImagePath;
            FString RightImagePath;
            FString CongruentFlag;
            TArray<FString> ExtraHeaders;
            TArray<FString> ExtraValues;
            if (!ReadStringProperty(Sub, TEXT("LastLeftImagePath"), LeftImagePath) ||
                !ReadStringProperty(Sub, TEXT("LastRightImagePath"), RightImagePath) ||
                !ReadStringProperty(Sub, TEXT("LastCongruentFlag"), CongruentFlag) ||
                !ReadStringArrayProperty(Sub, TEXT("LastExtraHeaders"), ExtraHeaders) ||
                !ReadStringArrayProperty(Sub, TEXT("LastExtraValues"), ExtraValues))
            {
                continue;
            }
            Meta.LeftImagePath = MoveTemp(LeftImagePath);
            Meta.RightImagePath = MoveTemp(RightImagePath);
            Meta.CongruentFlag = MoveTemp(CongruentFlag);
            Meta.ExtraHeaders = MoveTemp(ExtraHeaders);
            Meta.ExtraValues = MoveTemp(ExtraValues);
            Meta.bMatched = true;
            const auto AddTraceColumn = [&Meta](const TCHAR* Name, const FString& Value)
            {
                if (!Meta.ExtraHeaders.ContainsByPredicate([Name](const FString& Header)
                    { return Header.Equals(Name, ESearchCase::IgnoreCase); }))
                {
                    Meta.ExtraHeaders.Add(Name);
                    Meta.ExtraValues.Add(Value);
                }
            };
            const FIntProperty* LineProp = FindFProperty<FIntProperty>(Sub->GetClass(), TEXT("LastResolvedCsvLine"));
            const FIntProperty* SeedProp = FindFProperty<FIntProperty>(Sub->GetClass(), TEXT("LastRandomSeed"));
            FString OrderMode;
            if (LineProp && SeedProp && ReadStringProperty(Sub, TEXT("LastOrderMode"), OrderMode))
            {
                AddTraceColumn(TEXT("ControlCsvLine"), FString::FromInt(LineProp->GetPropertyValue_InContainer(Sub)));
                AddTraceColumn(TEXT("OrderMode"), OrderMode);
                AddTraceColumn(TEXT("RandomSeed"), FString::FromInt(SeedProp->GetPropertyValue_InContainer(Sub)));
            }
            return Meta;
        }
    }
    return Meta;
}

#if PLATFORM_ANDROID
// Use the app's external files directory even when UE redirects Saved to internal storage.
FString ExternalDirectory()
{
    JNIEnv* Env = AndroidJavaEnv::GetJavaEnv();
    jobject Activity = AndroidJavaEnv::GetGameActivityThis();
    if (!Env || !Activity) return {};
    FScopedJavaObject<jclass> ActivityClass(Env, Env->GetObjectClass(Activity));
    auto GetDir = Env->GetMethodID(*ActivityClass, "getExternalFilesDir", "(Ljava/lang/String;)Ljava/io/File;");
    if (AndroidJavaEnv::CheckJavaException() || !GetDir) return {};
    FScopedJavaObject<jobject> Dir(Env, Env->CallObjectMethod(Activity, GetDir, nullptr));
    if (AndroidJavaEnv::CheckJavaException() || !*Dir) return {};
    FScopedJavaObject<jclass> FileClass(Env, Env->GetObjectClass(*Dir));
    auto GetPath = Env->GetMethodID(*FileClass, "getAbsolutePath", "()Ljava/lang/String;");
    if (AndroidJavaEnv::CheckJavaException() || !GetPath) return {};
    FScopedJavaObject<jstring> Path(Env, static_cast<jstring>(Env->CallObjectMethod(*Dir, GetPath)));
    if (AndroidJavaEnv::CheckJavaException() || !*Path) return {};
    return FJavaHelper::FStringFromParam(Env, *Path);
}
#endif

}

FString TrialExport::ResolveExportDirectory()
{
#if PLATFORM_ANDROID
    const FString Base = ExternalDirectory();
    return Base.IsEmpty() ? FString() : (Base / TEXT("ExperimentData"));
#else
    return FPaths::ProjectSavedDir() / TEXT("ExperimentData");
#endif
}

namespace
{
using TrialExport::ResolveExportDirectory;

bool AppendCsvRow(const FString& Filename, const FString& HeaderLine, const FString& RowLine, FString& OutFullPath, FString& OutDir)
{
    OutDir = ResolveExportDirectory();
    if (OutDir.IsEmpty())
    {
        return false;
    }
    OutFullPath = OutDir / Filename;

#if PLATFORM_ANDROID
    if (mkdir(TCHAR_TO_UTF8(*OutDir), 0700) != 0 && errno != EEXIST)
    {
        return false;
    }
    FILE* File = fopen(TCHAR_TO_UTF8(*OutFullPath), "ab");
    if (!File)
    {
        return false;
    }
    const bool Ready = fseek(File, 0, SEEK_END) == 0;
    const long Size = Ready ? ftell(File) : -1;
    const FString Text = Size == 0 ? (HeaderLine + RowLine) : RowLine;
    FTCHARToUTF8 Bytes(*Text);
    const bool Written = Size >= 0 && fwrite(Bytes.Get(), 1, Bytes.Length(), File) == size_t(Bytes.Length());
    return fclose(File) == 0 && Written;
#else
    if (!IFileManager::Get().MakeDirectory(*OutDir, true))
    {
        return false;
    }
    const FString Text = IFileManager::Get().FileSize(*OutFullPath) <= 0 ? (HeaderLine + RowLine) : RowLine;
    return FFileHelper::SaveStringToFile(Text, *OutFullPath, FFileHelper::EEncodingOptions::ForceUTF8WithoutBOM,
        &IFileManager::Get(), FILEWRITE_Append);
#endif
}

FString BuildSessionFilename(const FString& ModeTag, const FString& Session, const FString& Module, const FString& Phase, const FString& Series)
{
    TArray<FString> Parts;
    Parts.Add(Session);
    if (!ModeTag.IsEmpty())
    {
        Parts.Add(ModeTag);
    }
    if (!Module.IsEmpty())
    {
        Parts.Add(Module);
    }
    if (!Phase.IsEmpty())
    {
        Parts.Add(Phase);
    }
    if (!Series.IsEmpty() && !Series.Equals(ModeTag, ESearchCase::IgnoreCase))
    {
        Parts.Add(Series);
    }
    return FPaths::MakeValidFileName(FString::Join(Parts, TEXT("_"))) + TEXT(".csv");
}

void SnapshotContext(FString& OutUid, FString& OutStudentId, FString& OutPhone, FString& OutGroup,
    FString& OutModule, FString& OutPhase, FString& OutEye)
{
    FSessionContextState& State = GetContextState();
    FScopeLock Lock(&State.Mutex);
    OutUid = State.SubjectUID;
    OutStudentId = State.StudentId;
    OutPhone = State.Phone;
    OutGroup = State.Group;
    OutModule = State.Stage.Module;
    OutPhase = State.Stage.Phase;
    OutEye = State.PendingEyeData;
}

void ClearPendingEyeDataIfConsumed(const FString& ConsumedEyeData)
{
    FSessionContextState& State = GetContextState();
    FScopeLock Lock(&State.Mutex);
    if (State.PendingEyeData == ConsumedEyeData)
    {
        State.PendingEyeData.Reset();
    }
}

/** Remember per-file extra column count so subsequent rows always align with the file's header. */
FCriticalSection GFileHeaderMutex;
TMap<FString, TArray<FString>> GFileExtraHeaders;

void ParseCsvHeaderLine(const FString& Line, TArray<FString>& OutFields)
{
    OutFields.Reset();
    FString Current;
    bool bInQuotes = false;
    for (int32 i = 0; i < Line.Len(); ++i)
    {
        const TCHAR C = Line[i];
        if (bInQuotes)
        {
            if (C == TEXT('"'))
            {
                if (i + 1 < Line.Len() && Line[i + 1] == TEXT('"'))
                {
                    Current.AppendChar(TEXT('"'));
                    ++i;
                }
                else
                {
                    bInQuotes = false;
                }
            }
            else
            {
                Current.AppendChar(C);
            }
        }
        else if (C == TEXT('"'))
        {
            bInQuotes = true;
        }
        else if (C == TEXT(','))
        {
            OutFields.Add(Current);
            Current.Reset();
        }
        else
        {
            Current.AppendChar(C);
        }
    }
    OutFields.Add(Current);
}

bool ReadExistingExtraHeadersFromDisk(const FString& Filename, const TArray<FString>& BaseHeaders, TArray<FString>& OutExtraHeaders)
{
    const FString ExportDir = ResolveExportDirectory();
    if (ExportDir.IsEmpty())
    {
        return false;
    }
    const FString FullPath = ExportDir / Filename;
    if (IFileManager::Get().FileSize(*FullPath) <= 0)
    {
        return false;
    }

    TUniquePtr<FArchive> Reader(IFileManager::Get().CreateFileReader(*FullPath));
    if (!Reader.IsValid())
    {
        return false;
    }

    constexpr int32 MaxHeaderBytes = 64 * 1024;
    TArray<uint8> Raw;
    Raw.SetNumUninitialized(MaxHeaderBytes);
    Reader->Serialize(Raw.GetData(), Raw.Num());
    const int64 ReadSize = Reader->Tell();
    if (ReadSize <= 0)
    {
        return false;
    }

    int32 Offset = 0;
    const int32 Total = static_cast<int32>(ReadSize < MaxHeaderBytes ? ReadSize : MaxHeaderBytes);
    if (Total >= 3 && Raw[0] == 0xEF && Raw[1] == 0xBB && Raw[2] == 0xBF)
    {
        Offset = 3;
    }

    int32 LineLength = Total - Offset;
    for (int32 i = Offset; i < Total; ++i)
    {
        if (Raw[i] == '\n' || Raw[i] == '\r')
        {
            LineLength = i - Offset;
            break;
        }
    }
    if (LineLength <= 0)
    {
        return false;
    }

    FString HeaderLine;
    {
        const FUTF8ToTCHAR Converted(reinterpret_cast<const ANSICHAR*>(Raw.GetData() + Offset), LineLength);
        HeaderLine = FString(Converted.Length(), Converted.Get());
    }
    if (HeaderLine.IsEmpty())
    {
        return false;
    }

    TArray<FString> Fields;
    ParseCsvHeaderLine(HeaderLine, Fields);
    if (Fields.Num() < BaseHeaders.Num())
    {
        return false;
    }
    for (int32 i = 0; i < BaseHeaders.Num(); ++i)
    {
        if (!Fields[i].Equals(BaseHeaders[i], ESearchCase::CaseSensitive))
        {
            return false;
        }
    }

    OutExtraHeaders.Reset();
    for (int32 i = BaseHeaders.Num(); i < Fields.Num(); ++i)
    {
        OutExtraHeaders.Add(Fields[i]);
    }
    return true;
}

void AlignExtraColumnsForFile(const FString& Filename, const TArray<FString>& BaseHeaders,
    const TArray<FString>& CandidateHeaders, const TArray<FString>& CandidateValues,
    TArray<FString>& OutHeaders, TArray<FString>& OutValues)
{
    FScopeLock Lock(&GFileHeaderMutex);
    if (const TArray<FString>* Existing = GFileExtraHeaders.Find(Filename))
    {
        OutHeaders = *Existing;
    }
    else
    {
        TArray<FString> DiskHeaders;
        if (ReadExistingExtraHeadersFromDisk(Filename, BaseHeaders, DiskHeaders))
        {
            // Appending to an existing file after restart: keep the header layout already on disk.
            OutHeaders = MoveTemp(DiskHeaders);
        }
        else
        {
            OutHeaders = CandidateHeaders;
        }
        GFileExtraHeaders.Add(Filename, OutHeaders);
    }

    OutValues.Reset(OutHeaders.Num());
    for (int32 i = 0; i < OutHeaders.Num(); ++i)
    {
        if (i < CandidateHeaders.Num() && i < CandidateValues.Num() && CandidateHeaders[i] == OutHeaders[i])
        {
            OutValues.Add(CandidateValues[i]);
        }
        else
        {
            const int32 FoundIdx = CandidateHeaders.IndexOfByKey(OutHeaders[i]);
            OutValues.Add(FoundIdx != INDEX_NONE && FoundIdx < CandidateValues.Num() ? CandidateValues[FoundIdx] : FString());
        }
    }
}
}

void UTrialExportLibrary::SetSubjectInfo(FString SubjectUID, FString StudentId, FString Phone, FString Group)
{
    FSessionContextState& State = GetContextState();
    FScopeLock Lock(&State.Mutex);
    State.SubjectUID = SubjectUID.TrimStartAndEnd();
    State.StudentId = StudentId.TrimStartAndEnd();
    State.Phone = Phone.TrimStartAndEnd();
    State.Group = Group.TrimStartAndEnd();
}

void UTrialExportLibrary::SetExperimentStage(FString Module, FString Phase)
{
    FSessionContextState& State = GetContextState();
    FScopeLock Lock(&State.Mutex);
    State.Stage.Module = Module.TrimStartAndEnd();
    State.Stage.Phase = Phase.TrimStartAndEnd();
    ++State.Stage.Revision;
}

TrialExport::FStage TrialExport::ReadStage()
{
    FSessionContextState& State = GetContextState();
    FScopeLock Lock(&State.Mutex);
    return State.Stage;
}

void TrialExport::RestoreStageIfUnchanged(const FStage& Before)
{
    FSessionContextState& State = GetContextState();
    FScopeLock Lock(&State.Mutex);
    // Do not undo a later SetExperimentStage from a Blueprint or another world.
    if (State.Stage.Revision == Before.Revision + 1)
    {
        State.Stage.Module = Before.Module;
        State.Stage.Phase = Before.Phase;
        ++State.Stage.Revision;
    }
}

void UTrialExportLibrary::SetNextTrialEyeData(FString EyeDataPayload)
{
    FSessionContextState& State = GetContextState();
    FScopeLock Lock(&State.Mutex);
    State.PendingEyeData = EyeDataPayload;
}

void UTrialExportLibrary::ConfigureWirelessSync(FString ServerUrl, FString PairCode, bool bSaveToDevice)
{
    FTrialWirelessSync::Get().Configure(ServerUrl, PairCode, bSaveToDevice, TrialExport::ResolveExportDirectory());
}

void UTrialExportLibrary::SyncAllTrialsToDesktop()
{
    FTrialWirelessSync::Get().SyncAllFiles(TrialExport::ResolveExportDirectory());
}

bool UTrialExportLibrary::AppendDotProbeTrial(FString& Session, FString Series,
    int64 CurrentTrialIndex, UTexture2D* LeftPhotoTexture, UTexture2D* RightPhotoTexture,
    int64 TargetPosition, int64 ResponsePosition, bool IsResponded, double ReactionTimeMs,
    double ReactionTimeMsMin, double ReactionTimeMsMax, double FixationPointTime,
    double Interval1Ms, double CueTime, double Interval2Ms, double TargetTime, double FeedbackTime)
{
    if (UWorld* World = ResolveActiveGameWorld())
    {
        UTrialConfigSubsystem::EnsureTrialCountSyncedForWorld(World);
    }

    const FDateTime Now = FDateTime::UtcNow();
    if (Session.IsEmpty())
    {
        Session = Now.ToString(TEXT("%Y%m%d_%H%M%S_")) + FGuid::NewGuid().ToString(EGuidFormats::Digits);
    }

    FString SubjectUid, StudentId, Phone, Group, Module, Phase, EyeData;
    SnapshotContext(SubjectUid, StudentId, Phone, Group, Module, Phase, EyeData);

    const FResolvedDatasetMeta DatasetMeta = QueryDotProbeDatasetMeta(CurrentTrialIndex);
    FString LeftPath = ResolveTextureImagePath(LeftPhotoTexture);
    FString RightPath = ResolveTextureImagePath(RightPhotoTexture);
    if (DatasetMeta.bMatched)
    {
        if (!DatasetMeta.LeftImagePath.IsEmpty()) LeftPath = DatasetMeta.LeftImagePath;
        if (!DatasetMeta.RightImagePath.IsEmpty()) RightPath = DatasetMeta.RightImagePath;
    }

    FDateTime TargetOnsetUtc;
    FString TargetOnsetStr;
    FString ResponseUtcStr;
    const bool bHasTargetOnset = UProbeTimingLibrary::PeekLatchedTargetOnsetUtc(CurrentTrialIndex, TargetOnsetUtc);
    if (bHasTargetOnset)
    {
        TargetOnsetStr = TargetOnsetUtc.ToIso8601();
        if (IsResponded)
        {
            ResponseUtcStr = (TargetOnsetUtc + FTimespan::FromMilliseconds(ReactionTimeMs)).ToIso8601();
        }
    }

    const FString Filename = BuildSessionFilename(TEXT("DotProbe"), Session, Module, Phase, Series);
    TArray<FString> ExtraHeaders;
    TArray<FString> ExtraValues;
    AlignExtraColumnsForFile(Filename, DotProbeBaseHeaders(), DatasetMeta.ExtraHeaders, DatasetMeta.ExtraValues,
        ExtraHeaders, ExtraValues);

    TArray<FString> AllHeaders = DotProbeBaseHeaders();
    AllHeaders.Append(ExtraHeaders);
    const FString HeaderLine = JoinCsvLine(AllHeaders, TSet<int32>());

    const bool Valid = IsResponded && ReactionTimeMs >= ReactionTimeMsMin
        && ReactionTimeMs <= ReactionTimeMsMax && ReactionTimeMs <= TargetTime;

    TArray<FString> Values;
    Values.Reserve(AllHeaders.Num());
    Values.Add(Now.ToIso8601());                                                                // 0 TimeUTC
    Values.Add(SubjectUid);                                                                     // 1 SubjectUID
    Values.Add(StudentId);                                                                      // 2 StudentId
    Values.Add(Phone);                                                                          // 3 Phone
    Values.Add(Group);                                                                          // 4 Group
    Values.Add(Module);                                                                         // 5 Module
    Values.Add(Phase);                                                                          // 6 Phase
    Values.Add(Series);                                                                         // 7 Series
    Values.Add(FString::Printf(TEXT("%lld"), static_cast<long long>(CurrentTrialIndex)));       // 8 Trial
    Values.Add(LeftPath);                                                                       // 9 LeftImage
    Values.Add(RightPath);                                                                      // 10 RightImage
    Values.Add(Side2(TargetPosition));                                                          // 11 Target
    Values.Add(DatasetMeta.CongruentFlag);                                                      // 12 TargetCongruent
    Values.Add(IsResponded ? Side2(ResponsePosition) : TEXT("None"));                           // 13 RESP
    Values.Add(IsResponded ? FString::Printf(TEXT("%.3f"), ReactionTimeMs) : FString());        // 14 RT_ms
    Values.Add(TargetOnsetStr);                                                                 // 15 TargetOnsetUTC
    Values.Add(ResponseUtcStr);                                                                 // 16 ResponseUTC
    Values.Add(FString::FromInt(int32(IsResponded && ResponsePosition == TargetPosition)));     // 17 ACC
    Values.Add(FString::FromInt(int32(!IsResponded)));                                          // 18 Timeout
    Values.Add(FString::FromInt(int32(Valid)));                                                 // 19 ValidRT
    Values.Add(FString::Printf(TEXT("%.3f"), FixationPointTime));                               // 20 Fixation_ms
    Values.Add(FString::Printf(TEXT("%.3f"), Interval1Ms));                                     // 21 Interval1_ms
    Values.Add(FString::Printf(TEXT("%.3f"), CueTime));                                         // 22 Cue_ms
    Values.Add(FString::Printf(TEXT("%.3f"), Interval2Ms));                                     // 23 Interval2_ms
    Values.Add(FString::Printf(TEXT("%.3f"), TargetTime));                                      // 24 TargetLimit_ms
    Values.Add(FString::Printf(TEXT("%.3f"), FeedbackTime));                                    // 25 Feedback_ms
    Values.Add(FString::Printf(TEXT("%.3f"), ReactionTimeMsMin));                               // 26 MinRT_ms
    Values.Add(FString::Printf(TEXT("%.3f"), ReactionTimeMsMax));                               // 27 MaxRT_ms
    Values.Add(TEXT("ChestVisible"));                                                           // 28 RTOrigin
    Values.Add(EyeData);                                                                        // 29 EyeGazeData
    Values.Append(ExtraValues);

    static const TSet<int32> NumericCols{ 8, 14, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27 };
    const FString RowLine = JoinCsvLine(Values, NumericCols);

    FString FullPath;
    FString ExportDir;
    if (AppendCsvRow(Filename, HeaderLine, RowLine, FullPath, ExportDir))
    {
        if (bHasTargetOnset)
        {
            UProbeTimingLibrary::ClearLatchedTargetOnsetUtc(CurrentTrialIndex);
        }
        ClearPendingEyeDataIfConsumed(EyeData);
        FTrialWirelessSync::Get().QueueFileUpload(ExportDir, FullPath, Filename);
        return true;
    }

    UE_LOG(LogTrialExport, Error, TEXT("Could not save trial %lld to %s"), static_cast<long long>(CurrentTrialIndex), *Filename);
    if (GEngine) GEngine->AddOnScreenDebugMessage(-1, 10.f, FColor::Red, TEXT("Trial export failed! Check storage."));
    return false;
}

bool UTrialExportLibrary::AppendVisualSearchTrial(FString& Session, FString Series,
    int64 CurrentTrialIndex, FString TopLeftImage, FString TopRightImage,
    FString BottomLeftImage, FString BottomRightImage,
    int64 TargetPosition, int64 ResponsePosition, bool IsResponded, double ReactionTimeMs,
    double ReactionTimeMsMin, double ReactionTimeMsMax, double FixationPointTime,
    double IntervalMs, double TargetTime, double FeedbackTime,
    FString TargetOnsetIsoUtc, FString ResponseIsoUtc,
    const TArray<FString>& ExtraHeaders, const TArray<FString>& ExtraValues)
{
    const FDateTime Now = FDateTime::UtcNow();
    if (Session.IsEmpty())
    {
        Session = Now.ToString(TEXT("%Y%m%d_%H%M%S_")) + FGuid::NewGuid().ToString(EGuidFormats::Digits);
    }

    FString SubjectUid, StudentId, Phone, Group, Module, Phase, EyeData;
    SnapshotContext(SubjectUid, StudentId, Phone, Group, Module, Phase, EyeData);

    const FString EffectiveSeries = Series.IsEmpty() ? FString(TEXT("VisualSearch")) : Series;
    const FString Filename = BuildSessionFilename(TEXT("VisualSearch"), Session, Module, Phase, EffectiveSeries);
    TArray<FString> AlignedHeaders;
    TArray<FString> AlignedValues;
    AlignExtraColumnsForFile(Filename, VisualSearchBaseHeaders(), ExtraHeaders, ExtraValues,
        AlignedHeaders, AlignedValues);

    TArray<FString> AllHeaders = VisualSearchBaseHeaders();
    AllHeaders.Append(AlignedHeaders);
    const FString HeaderLine = JoinCsvLine(AllHeaders, TSet<int32>());

    const bool Valid = IsResponded && ReactionTimeMs >= ReactionTimeMsMin
        && ReactionTimeMs <= ReactionTimeMsMax && ReactionTimeMs <= TargetTime;

    TArray<FString> Values;
    Values.Reserve(AllHeaders.Num());
    Values.Add(Now.ToIso8601());                                                                // 0 TimeUTC
    Values.Add(SubjectUid);                                                                     // 1 SubjectUID
    Values.Add(StudentId);                                                                      // 2 StudentId
    Values.Add(Phone);                                                                          // 3 Phone
    Values.Add(Group);                                                                          // 4 Group
    Values.Add(Module);                                                                         // 5 Module
    Values.Add(Phase);                                                                          // 6 Phase
    Values.Add(EffectiveSeries);                                                                // 7 Series
    Values.Add(FString::Printf(TEXT("%lld"), static_cast<long long>(CurrentTrialIndex)));       // 8 Trial
    Values.Add(TopLeftImage);                                                                   // 9 TopLeftImage
    Values.Add(TopRightImage);                                                                  // 10 TopRightImage
    Values.Add(BottomLeftImage);                                                                // 11 BottomLeftImage
    Values.Add(BottomRightImage);                                                               // 12 BottomRightImage
    Values.Add(Side4(TargetPosition));                                                          // 13 Target
    Values.Add(IsResponded ? Side4(ResponsePosition) : TEXT("None"));                           // 14 RESP
    Values.Add(IsResponded ? FString::Printf(TEXT("%.3f"), ReactionTimeMs) : FString());        // 15 RT_ms
    Values.Add(TargetOnsetIsoUtc);                                                              // 16 TargetOnsetUTC
    Values.Add(ResponseIsoUtc);                                                                 // 17 ResponseUTC
    Values.Add(FString::FromInt(int32(IsResponded && ResponsePosition == TargetPosition)));     // 18 ACC
    Values.Add(FString::FromInt(int32(!IsResponded)));                                          // 19 Timeout
    Values.Add(FString::FromInt(int32(Valid)));                                                 // 20 ValidRT
    Values.Add(FString::Printf(TEXT("%.3f"), FixationPointTime));                               // 21 Fixation_ms
    Values.Add(FString::Printf(TEXT("%.3f"), IntervalMs));                                      // 22 Interval3_ms
    Values.Add(FString::Printf(TEXT("%.3f"), TargetTime));                                      // 23 TargetLimit_ms
    Values.Add(FString::Printf(TEXT("%.3f"), FeedbackTime));                                    // 24 Feedback_ms
    Values.Add(FString::Printf(TEXT("%.3f"), ReactionTimeMsMin));                               // 25 MinRT_ms
    Values.Add(FString::Printf(TEXT("%.3f"), ReactionTimeMsMax));                               // 26 MaxRT_ms
    Values.Add(TEXT("CueOnset"));                                                               // 27 RTOrigin
    Values.Add(EyeData);                                                                        // 28 EyeGazeData
    Values.Append(AlignedValues);

    static const TSet<int32> NumericCols{ 8, 15, 18, 19, 20, 21, 22, 23, 24, 25, 26 };
    const FString RowLine = JoinCsvLine(Values, NumericCols);

    FString FullPath;
    FString ExportDir;
    if (AppendCsvRow(Filename, HeaderLine, RowLine, FullPath, ExportDir))
    {
        ClearPendingEyeDataIfConsumed(EyeData);
        FTrialWirelessSync::Get().QueueFileUpload(ExportDir, FullPath, Filename);
        return true;
    }

    UE_LOG(LogTrialExport, Error, TEXT("Could not save visual search trial %lld to %s"), static_cast<long long>(CurrentTrialIndex), *Filename);
    return false;
}
