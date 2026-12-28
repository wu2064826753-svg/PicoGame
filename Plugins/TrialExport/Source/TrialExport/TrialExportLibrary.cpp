#include "TrialExportLibrary.h"
#include "Engine/Engine.h"
#include "Engine/Texture2D.h"
#include "HAL/FileManager.h"
#include "Misc/FileHelper.h"
#include "Misc/Paths.h"
#if PLATFORM_ANDROID
#include "Android/AndroidJavaEnv.h"
#include <sys/stat.h>
#endif

IMPLEMENT_MODULE(FDefaultModuleImpl, TrialExport)
DEFINE_LOG_CATEGORY_STATIC(LogTrialExport, Log, All);

namespace
{
constexpr const TCHAR* Header = TEXT("TimeUTC,Series,Trial,LeftImage,RightImage,Target,RESP,RT_ms,ACC,Timeout,ValidRT,Fixation_ms,Interval1_ms,Cue_ms,Interval2_ms,TargetLimit_ms,Feedback_ms,MinRT_ms,MaxRT_ms,RTOrigin\r\n");

FString Side(int64 Position)
{
    return Position == 1 ? TEXT("Left") : Position == 2 ? TEXT("Right") : TEXT("Unknown");
}

FString Quote(const FString& Value)
{
    return TEXT("\"") + Value.Replace(TEXT("\""), TEXT("\"\"")) + TEXT("\"");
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

bool AppendRow(const FString& Filename, const FString& Row)
{
#if PLATFORM_ANDROID
    const FString Base = ExternalDirectory();
    if (Base.IsEmpty()) return false;
    const FString Dir = Base / TEXT("ExperimentData");
    if (mkdir(TCHAR_TO_UTF8(*Dir), 0700) != 0 && errno != EEXIST) return false;
    FILE* File = fopen(TCHAR_TO_UTF8(*(Dir / Filename)), "ab");
    if (!File) return false;
    const bool Ready = fseek(File, 0, SEEK_END) == 0;
    const long Size = Ready ? ftell(File) : -1;
    const FString Text = Size == 0 ? FString(Header) + Row : Row;
    FTCHARToUTF8 Bytes(*Text);
    const bool Written = Size >= 0 && fwrite(Bytes.Get(), 1, Bytes.Length(), File) == size_t(Bytes.Length());
    return fclose(File) == 0 && Written;
#else
    const FString Dir = FPaths::ProjectSavedDir() / TEXT("ExperimentData");
    const FString Path = Dir / Filename;
    if (!IFileManager::Get().MakeDirectory(*Dir, true)) return false;
    const FString Text = IFileManager::Get().FileSize(*Path) <= 0 ? FString(Header) + Row : Row;
    return FFileHelper::SaveStringToFile(Text, *Path, FFileHelper::EEncodingOptions::ForceUTF8WithoutBOM,
        &IFileManager::Get(), FILEWRITE_Append);
#endif
}
}

bool UTrialExportLibrary::AppendDotProbeTrial(FString& Session, FString Series,
    int64 CurrentTrialIndex, UTexture2D* LeftPhotoTexture, UTexture2D* RightPhotoTexture,
    int64 TargetPosition, int64 ResponsePosition, bool IsResponded, double ReactionTimeMs,
    double ReactionTimeMsMin, double ReactionTimeMsMax, double FixationPointTime,
    double Interval1Ms, double CueTime, double Interval2Ms, double TargetTime, double FeedbackTime)
{
    const FDateTime Now = FDateTime::UtcNow();
    if (Session.IsEmpty())
    {
        Session = Now.ToString(TEXT("%Y%m%d_%H%M%S_")) + FGuid::NewGuid().ToString(EGuidFormats::Digits);
    }
    const FString Filename = FPaths::MakeValidFileName(Session + TEXT("_") + Series) + TEXT(".csv");
    const bool Valid = IsResponded && ReactionTimeMs >= ReactionTimeMsMin
        && ReactionTimeMs <= ReactionTimeMsMax && ReactionTimeMs <= TargetTime;
    const FString Row = FString::Printf(
        TEXT("%s,%s,%lld,%s,%s,%s,%s,%s,%d,%d,%d,%.3f,%.3f,%.3f,%.3f,%.3f,%.3f,%.3f,%.3f,ChestVisible\r\n"),
        *Now.ToIso8601(), *Quote(Series), static_cast<long long>(CurrentTrialIndex),
        *Quote(GetPathNameSafe(LeftPhotoTexture)), *Quote(GetPathNameSafe(RightPhotoTexture)),
        *Side(TargetPosition), IsResponded ? *Side(ResponsePosition) : TEXT("None"),
        IsResponded ? *FString::Printf(TEXT("%.3f"), ReactionTimeMs) : TEXT(""),
        int32(IsResponded && ResponsePosition == TargetPosition), int32(!IsResponded), int32(Valid),
        FixationPointTime, Interval1Ms, CueTime, Interval2Ms, TargetTime, FeedbackTime,
        ReactionTimeMsMin, ReactionTimeMsMax);
    if (AppendRow(Filename, Row)) return true;

    UE_LOG(LogTrialExport, Error, TEXT("Could not save trial %lld to %s"), static_cast<long long>(CurrentTrialIndex), *Filename);
    if (GEngine) GEngine->AddOnScreenDebugMessage(-1, 10.f, FColor::Red, TEXT("Trial export failed! Check storage."));
    return false;
}
