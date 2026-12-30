#include "TrialWirelessSync.h"

#include "Async/Async.h"
#include "Dom/JsonObject.h"
#include "GenericPlatform/GenericPlatformHttp.h"
#include "HAL/FileManager.h"
#include "HAL/PlatformMisc.h"
#include "HAL/PlatformProcess.h"
#include "HAL/PlatformTime.h"
#include "HttpModule.h"
#include "Interfaces/IHttpRequest.h"
#include "Interfaces/IHttpResponse.h"
#include "IPAddress.h"
#include "Misc/FileHelper.h"
#include "Misc/Paths.h"
#include "Misc/ScopeLock.h"
#include "Serialization/JsonSerializer.h"
#include "SocketSubsystem.h"
#include "Sockets.h"

DEFINE_LOG_CATEGORY_STATIC(LogTrialWireless, Log, All);

namespace
{
constexpr int32 DiscoveryPort = 18766;
constexpr const TCHAR* ConfigFileName = TEXT("wireless.json");
constexpr double DiscoveryCooldownSec = 10.0;
constexpr int64 MaxUploadFileBytes = 16ll * 1024ll * 1024ll;

FString NormalizeBaseUrl(FString Url)
{
    Url.TrimStartAndEndInline();
    while (Url.EndsWith(TEXT("/")))
    {
        Url.LeftChopInline(1);
    }
    if (!Url.IsEmpty() && !Url.StartsWith(TEXT("http://"), ESearchCase::IgnoreCase) &&
        !Url.StartsWith(TEXT("https://"), ESearchCase::IgnoreCase))
    {
        Url = TEXT("http://") + Url;
    }
    return Url;
}
}

FTrialWirelessSync& FTrialWirelessSync::Get()
{
    static FTrialWirelessSync Instance;
    return Instance;
}

void FTrialWirelessSync::PreloadNetworkModules()
{
    // FModuleManager is not safe for first-time module loads from worker threads.
    // Resolve the Sockets subsystem on the GameThread so background discovery never
    // triggers LoadModuleChecked("Sockets") itself.
    ISocketSubsystem::Get(PLATFORM_SOCKETSUBSYSTEM);
}

void FTrialWirelessSync::Configure(const FString& InServerUrl, const FString& InPairCode, bool bSaveToConfig, const FString& ExportDir)
{
    const FString Normalized = NormalizeBaseUrl(InServerUrl);
    const FString TrimmedCode = InPairCode.TrimStartAndEnd();
    {
        FScopeLock Lock(&Mutex);
        if (bShuttingDown.load())
        {
            return;
        }
        ServerUrl = Normalized;
        PairCode = TrimmedCode;
        bConfigLoaded = true;
        bWirelessEnabled = !Normalized.IsEmpty();
        ++ConfigRevision;
    }

    if (bSaveToConfig && !ExportDir.IsEmpty())
    {
        const TSharedRef<FJsonObject> Root = MakeShared<FJsonObject>();
        Root->SetStringField(TEXT("serverUrl"), Normalized);
        Root->SetStringField(TEXT("pairCode"), TrimmedCode);
        Root->SetBoolField(TEXT("enabled"), !Normalized.IsEmpty());

        FString JsonText;
        const TSharedRef<TJsonWriter<>> Writer = TJsonWriterFactory<>::Create(&JsonText);
        if (FJsonSerializer::Serialize(Root, Writer))
        {
            IFileManager::Get().MakeDirectory(*ExportDir, true);
            FFileHelper::SaveStringToFile(JsonText, *(ExportDir / ConfigFileName),
                FFileHelper::EEncodingOptions::ForceUTF8WithoutBOM);
        }
    }
}

void FTrialWirelessSync::EnsureConfigLoaded(const FString& ExportDir)
{
    uint64 RevisionAtStart = 0;
    {
        FScopeLock Lock(&Mutex);
        if (bConfigLoaded || bShuttingDown.load())
        {
            return;
        }
        bConfigLoaded = true;
        RevisionAtStart = ConfigRevision;
    }

    if (ExportDir.IsEmpty())
    {
        return;
    }

    const FString ConfigPath = ExportDir / ConfigFileName;
    FString JsonText;
    if (!FFileHelper::LoadFileToString(JsonText, *ConfigPath))
    {
        return;
    }

    TSharedPtr<FJsonObject> Root;
    if (!FJsonSerializer::Deserialize(TJsonReaderFactory<>::Create(JsonText), Root) || !Root.IsValid())
    {
        UE_LOG(LogTrialWireless, Warning, TEXT("Invalid wireless config at %s"), *ConfigPath);
        return;
    }

    FString LoadedUrl;
    FString LoadedCode;
    bool bEnabled = false;
    Root->TryGetStringField(TEXT("serverUrl"), LoadedUrl);
    Root->TryGetStringField(TEXT("pairCode"), LoadedCode);
    Root->TryGetBoolField(TEXT("enabled"), bEnabled);

    const FString NormalizedUrl = NormalizeBaseUrl(LoadedUrl);
    // Wireless stays disabled unless the config explicitly enables it with a valid receiver URL.
    const bool bShouldEnable = bEnabled && !NormalizedUrl.IsEmpty();

    FScopeLock Lock(&Mutex);
    if (ConfigRevision != RevisionAtStart)
    {
        // Configure() ran while reading the file; keep the explicit runtime config.
        return;
    }
    ServerUrl = NormalizedUrl;
    PairCode = LoadedCode.TrimStartAndEnd();
    bWirelessEnabled = bShouldEnable;
    ++ConfigRevision;
}

void FTrialWirelessSync::DiscoverDesktopAsync(const FString& ExportDir, TFunction<void(bool, const FString&)> OnFinished)
{
    if (!IsInGameThread())
    {
        AsyncTask(ENamedThreads::GameThread, [this, ExportDir, OnFinished = MoveTemp(OnFinished)]() mutable
        {
            DiscoverDesktopAsync(ExportDir, MoveTemp(OnFinished));
        });
        return;
    }

    // Preload Sockets on the GameThread; the worker below must never be the first
    // thread to call ISocketSubsystem::Get()/LoadModuleChecked("Sockets").
    PreloadNetworkModules();
    ISocketSubsystem* const SocketSubsystem = ISocketSubsystem::Get(PLATFORM_SOCKETSUBSYSTEM);

    if (bShuttingDown.load())
    {
        if (OnFinished)
        {
            OnFinished(false, FString());
        }
        return;
    }

    EnsureConfigLoaded(ExportDir);

    const double NowSec = FPlatformTime::Seconds();
    bool bSkip = false;
    bool bEligible = false;
    FString ExistingUrl;
    uint64 RevisionAtStart = 0;
    {
        FScopeLock Lock(&Mutex);
        if (bShuttingDown.load() || !bWirelessEnabled || bDiscoveryInFlight ||
            (NowSec - LastDiscoveryAttemptSec) < DiscoveryCooldownSec)
        {
            bSkip = true;
            bEligible = !bShuttingDown.load() && bWirelessEnabled;
            ExistingUrl = ServerUrl;
        }
        else
        {
            bDiscoveryInFlight = true;
            LastDiscoveryAttemptSec = NowSec;
            RevisionAtStart = ConfigRevision;
        }
    }

    if (bSkip)
    {
        if (OnFinished)
        {
            const bool bFound = bEligible && !ExistingUrl.IsEmpty();
            OnFinished(bFound, bFound ? ExistingUrl : FString());
        }
        return;
    }

    AsyncTask(ENamedThreads::AnyBackgroundThreadNormalTask,
        [this, OnFinished = MoveTemp(OnFinished), RevisionAtStart, SocketSubsystem]() mutable
    {
        FString DiscoveredUrl;
        if (!bShuttingDown.load() && SocketSubsystem)
        {
            FSocket* Socket = SocketSubsystem->CreateSocket(NAME_DGram, TEXT("TrialWirelessDiscover"), false);
            if (Socket)
            {
                Socket->SetBroadcast(true);
                Socket->SetNonBlocking(true);
                TSharedRef<FInternetAddr> LocalAddr = SocketSubsystem->CreateInternetAddr();
                LocalAddr->SetAnyAddress();
                LocalAddr->SetPort(0);
                if (Socket->Bind(*LocalAddr))
                {
                    TSharedRef<FInternetAddr> BroadcastAddr = SocketSubsystem->CreateInternetAddr();
                    BroadcastAddr->SetBroadcastAddress();
                    BroadcastAddr->SetPort(DiscoveryPort);

                    const FTCHARToUTF8 Probe(TEXT("ABIAS_DISCOVER_V1"));
                    int32 Sent = 0;
                    Socket->SendTo(reinterpret_cast<const uint8*>(Probe.Get()), Probe.Length(), Sent, *BroadcastAddr);

                    const double Deadline = FPlatformTime::Seconds() + 0.45;
                    TArray<uint8> Buffer;
                    Buffer.SetNumUninitialized(1024);
                    while (FPlatformTime::Seconds() < Deadline)
                    {
                        if (bShuttingDown.load())
                        {
                            break;
                        }
                        uint32 Pending = 0;
                        if (Socket->HasPendingData(Pending) && Pending > 0)
                        {
                            TSharedRef<FInternetAddr> Sender = SocketSubsystem->CreateInternetAddr();
                            int32 Read = 0;
                            if (Socket->RecvFrom(Buffer.GetData(), Buffer.Num() - 1, Read, *Sender) && Read > 0)
                            {
                                Buffer[Read] = 0;
                                const FString Payload = UTF8_TO_TCHAR(reinterpret_cast<const char*>(Buffer.GetData()));
                                TSharedPtr<FJsonObject> Reply;
                                if (FJsonSerializer::Deserialize(TJsonReaderFactory<>::Create(Payload), Reply) && Reply.IsValid())
                                {
                                    int32 Port = 0;
                                    if (Reply->TryGetNumberField(TEXT("port"), Port) && Port > 0 && Port <= 65535)
                                    {
                                        DiscoveredUrl = FString::Printf(TEXT("http://%s:%d"), *Sender->ToString(false), Port);
                                        break;
                                    }
                                }
                            }
                        }
                        FPlatformProcess::Sleep(0.03f);
                    }
                }
                Socket->Close();
                SocketSubsystem->DestroySocket(Socket);
            }
        }

        FString AcceptedUrl;
        bool bAccepted = false;
        bool bStaleDiscarded = false;
        {
            FScopeLock Lock(&Mutex);
            bDiscoveryInFlight = false;
            if (bShuttingDown.load())
            {
                // Shutting down: discard any result.
            }
            else if (ConfigRevision != RevisionAtStart)
            {
                // Config changed while discovery was running; drop the stale result.
                bStaleDiscarded = !DiscoveredUrl.IsEmpty();
            }
            else if (!DiscoveredUrl.IsEmpty())
            {
                ServerUrl = DiscoveredUrl;
                AcceptedUrl = DiscoveredUrl;
                bAccepted = true;
                ++ConfigRevision;
            }
        }

        if (bStaleDiscarded)
        {
            UE_LOG(LogTrialWireless, Verbose, TEXT("Discarded stale wireless discovery result after config change."));
        }
        if (bAccepted)
        {
            UE_LOG(LogTrialWireless, Display, TEXT("Discovered ABias desktop receiver at %s"), *AcceptedUrl);
        }

        if (OnFinished)
        {
            AsyncTask(ENamedThreads::GameThread, [OnFinished = MoveTemp(OnFinished), AcceptedUrl]()
            {
                OnFinished(!AcceptedUrl.IsEmpty(), AcceptedUrl);
            });
        }
    });
}

void FTrialWirelessSync::QueueFileUpload(const FString& ExportDir, const FString& FullFilePath, const FString& FileName)
{
    if (bShuttingDown.load())
    {
        return;
    }
    EnsureConfigLoaded(ExportDir);

    FPendingUpload Task;
    Task.ExportDir = ExportDir;
    Task.FullFilePath = FullFilePath;

    bool bStartNow = false;
    {
        FScopeLock Lock(&Mutex);
        if (bShuttingDown.load() || !bWirelessEnabled || ServerUrl.IsEmpty())
        {
            return;
        }
        if (InFlightFiles.Contains(FileName))
        {
            // Same file already uploading/reading: only mark for re-send after it finishes.
            PendingFiles.Add(FileName);
            PendingUploads.Add(FileName, Task);
            return;
        }
        PendingFiles.Remove(FileName);
        PendingUploads.Remove(FileName);
        InFlightFiles.Add(FileName);
        bStartNow = true;
    }

    if (bStartNow)
    {
        BeginUploadRead(FullFilePath, FileName);
    }
}

void FTrialWirelessSync::SyncAllFiles(const FString& ExportDir)
{
    if (bShuttingDown.load())
    {
        return;
    }
    EnsureConfigLoaded(ExportDir);
    if (ExportDir.IsEmpty())
    {
        return;
    }

    {
        FScopeLock Lock(&Mutex);
        if (!bWirelessEnabled || ServerUrl.IsEmpty())
        {
            return;
        }
    }

    TArray<FString> CsvFiles;
    IFileManager::Get().FindFiles(CsvFiles, *(ExportDir / TEXT("*.csv")), true, false);
    if (CsvFiles.IsEmpty())
    {
        return;
    }

    for (const FString& Name : CsvFiles)
    {
        QueueFileUpload(ExportDir, ExportDir / Name, Name);
    }
}

void FTrialWirelessSync::Shutdown()
{
    TArray<FHttpRequestPtr> RequestsToCancel;
    {
        FScopeLock Lock(&Mutex);
        if (bShuttingDown.load())
        {
            return;
        }
        bShuttingDown.store(true);
        RequestsToCancel = MoveTemp(ActiveRequests);
        ActiveRequests.Reset();
        PendingFiles.Reset();
        PendingUploads.Reset();
        InFlightFiles.Reset();
        bDiscoveryInFlight = false;
    }

    for (const FHttpRequestPtr& Request : RequestsToCancel)
    {
        if (Request.IsValid())
        {
            Request->CancelRequest();
        }
    }
}

FString FTrialWirelessSync::GetConfiguredServerUrl() const
{
    FScopeLock Lock(&Mutex);
    return ServerUrl;
}

FString FTrialWirelessSync::GetConfiguredPairCode() const
{
    FScopeLock Lock(&Mutex);
    return PairCode;
}

void FTrialWirelessSync::BeginUploadRead(const FString& FullFilePath, const FString& FileName)
{
    AsyncTask(ENamedThreads::AnyBackgroundThreadNormalTask, [this, FullFilePath, FileName]()
    {
        TArray<uint8> Payload;
        bool bReadOk = false;
        if (!bShuttingDown.load())
        {
            const int64 FileSize = IFileManager::Get().FileSize(*FullFilePath);
            if (FileSize <= 0)
            {
                UE_LOG(LogTrialWireless, Verbose, TEXT("Wireless sync skipped empty/missing file %s."), *FileName);
            }
            else if (FileSize > MaxUploadFileBytes)
            {
                UE_LOG(LogTrialWireless, Warning, TEXT("Wireless sync skipped %s: file exceeds 16 MiB upload limit."), *FileName);
            }
            else if (!bShuttingDown.load())
            {
                bReadOk = FFileHelper::LoadFileToArray(Payload, *FullFilePath) && !Payload.IsEmpty();
                if (!bReadOk)
                {
                    UE_LOG(LogTrialWireless, Verbose, TEXT("Wireless sync could not read %s."), *FileName);
                }
            }
        }

        if (bShuttingDown.load())
        {
            // Shutdown already cleared upload state and cancels active requests.
            return;
        }

        AsyncTask(ENamedThreads::GameThread, [this, FileName, Payload = MoveTemp(Payload), bReadOk]() mutable
        {
            if (bShuttingDown.load() || !bReadOk || Payload.IsEmpty())
            {
                FinishUploadAttempt(FileName);
                return;
            }

            FString TargetUrl;
            FString TargetCode;
            bool bEnabled = false;
            {
                FScopeLock Lock(&Mutex);
                bEnabled = bWirelessEnabled && !ServerUrl.IsEmpty();
                TargetUrl = ServerUrl;
                TargetCode = PairCode;
            }
            if (!bEnabled || TargetUrl.IsEmpty())
            {
                FinishUploadAttempt(FileName);
                return;
            }

            TSharedRef<IHttpRequest, ESPMode::ThreadSafe> Request = FHttpModule::Get().CreateRequest();
            Request->SetURL(TargetUrl + TEXT("/api/upload"));
            Request->SetVerb(TEXT("POST"));
            Request->SetTimeout(5.0f);
            Request->SetHeader(TEXT("Content-Type"), TEXT("text/csv; charset=utf-8"));
            Request->SetHeader(TEXT("X-File-Name"), FGenericPlatformHttp::UrlEncode(FileName));
            Request->SetHeader(TEXT("X-Device-Id"), FGenericPlatformHttp::UrlEncode(GetDeviceIdentifier()));
            if (!TargetCode.IsEmpty())
            {
                Request->SetHeader(TEXT("X-Pair-Code"), TargetCode);
            }
            Request->SetContent(MoveTemp(Payload));
            Request->OnProcessRequestComplete().BindLambda(
                [this, FileName](FHttpRequestPtr InRequest, FHttpResponsePtr Response, bool bSucceeded)
                {
                    if (!bShuttingDown.load() && bSucceeded && Response.IsValid() &&
                        Response->GetResponseCode() >= 200 && Response->GetResponseCode() < 300)
                    {
                        UE_LOG(LogTrialWireless, Display, TEXT("Synced %s to desktop receiver."), *FileName);
                    }
                    else
                    {
                        const int32 Code = Response.IsValid() ? Response->GetResponseCode() : 0;
                        UE_LOG(LogTrialWireless, Verbose, TEXT("Wireless sync skipped/failed for %s (HTTP %d). Local CSV remains intact."), *FileName, Code);
                    }

                    if (IsInGameThread())
                    {
                        RemoveActiveRequest(InRequest);
                        FinishUploadAttempt(FileName);
                    }
                    else
                    {
                        AsyncTask(ENamedThreads::GameThread, [this, InRequest, FileName]()
                        {
                            RemoveActiveRequest(InRequest);
                            FinishUploadAttempt(FileName);
                        });
                    }
                });

            bool bAborted = false;
            {
                FScopeLock Lock(&Mutex);
                if (bShuttingDown.load())
                {
                    bAborted = true;
                }
                else
                {
                    ActiveRequests.Add(Request);
                }
            }
            if (bAborted)
            {
                FinishUploadAttempt(FileName);
                return;
            }
            Request->ProcessRequest();
        });
    });
}

void FTrialWirelessSync::FinishUploadAttempt(const FString& FileName)
{
    FPendingUpload NextUpload;
    bool bHasNext = false;
    {
        FScopeLock Lock(&Mutex);
        if (!PendingFiles.Contains(FileName))
        {
            InFlightFiles.Remove(FileName);
            return;
        }

        PendingFiles.Remove(FileName);
        if (const FPendingUpload* Pending = PendingUploads.Find(FileName))
        {
            NextUpload = *Pending;
            PendingUploads.Remove(FileName);
            bHasNext = !bShuttingDown.load() && bWirelessEnabled && !ServerUrl.IsEmpty() &&
                !NextUpload.FullFilePath.IsEmpty();
        }
        if (!bHasNext)
        {
            InFlightFiles.Remove(FileName);
            return;
        }
        // Keep the file marked in-flight while re-sending the latest snapshot.
    }

    BeginUploadRead(NextUpload.FullFilePath, FileName);
}

void FTrialWirelessSync::RemoveActiveRequest(const FHttpRequestPtr& Request)
{
    FScopeLock Lock(&Mutex);
    ActiveRequests.Remove(Request);
}

FString FTrialWirelessSync::GetDeviceIdentifier()
{
#if PLATFORM_ANDROID
    return TEXT("PICO-Android");
#else
    return FString::Printf(TEXT("UE-%s"), FPlatformProcess::ComputerName());
#endif
}
