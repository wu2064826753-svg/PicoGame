#pragma once

#include "CoreMinimal.h"
#include "HAL/CriticalSection.h"
#include "Interfaces/IHttpRequest.h"

#include <atomic>

class FTrialWirelessSync
{
public:
    static FTrialWirelessSync& Get();

    /** Preload the Sockets module on the GameThread before any background socket usage. */
    void PreloadNetworkModules();

    /** Set desktop receiver URL (e.g. http://192.168.1.8:18765) and optional 4-digit pair code. */
    void Configure(const FString& InServerUrl, const FString& InPairCode, bool bSaveToConfig, const FString& ExportDir);

    /** Load saved wireless.json config if present in ExportDir. Wireless stays disabled unless enabled=true with a non-empty serverUrl. */
    void EnsureConfigLoaded(const FString& ExportDir);

    /** Try LAN UDP broadcast discovery asynchronously; invokes optional callback on GameThread. */
    void DiscoverDesktopAsync(const FString& ExportDir, TFunction<void(bool, const FString&)> OnFinished = nullptr);

    /** Queue a single CSV file for serialized non-blocking background HTTP upload. */
    void QueueFileUpload(const FString& ExportDir, const FString& FullFilePath, const FString& FileName);

    /** Upload all CSV files currently present in ExportDir (requires wireless enabled and configured server URL). */
    void SyncAllFiles(const FString& ExportDir);

    /** Atomically stop accepting work and cancel in-flight HTTP requests. Called during module shutdown. */
    void Shutdown();

    FString GetConfiguredServerUrl() const;
    FString GetConfiguredPairCode() const;

private:
    FTrialWirelessSync() = default;

    struct FPendingUpload
    {
        FString ExportDir;
        FString FullFilePath;
    };

    void BeginUploadRead(const FString& FullFilePath, const FString& FileName);
    void FinishUploadAttempt(const FString& FileName);
    void RemoveActiveRequest(const FHttpRequestPtr& Request);
    static FString GetDeviceIdentifier();

    mutable FCriticalSection Mutex;
    FString ServerUrl;
    FString PairCode;
    bool bConfigLoaded = false;
    bool bWirelessEnabled = false;
    bool bDiscoveryInFlight = false;
    double LastDiscoveryAttemptSec = -1000.0;
    uint64 ConfigRevision = 0;

    TSet<FString> InFlightFiles;
    TSet<FString> PendingFiles;
    TMap<FString, FPendingUpload> PendingUploads;
    TArray<FHttpRequestPtr> ActiveRequests;
    std::atomic<bool> bShuttingDown{ false };
};
