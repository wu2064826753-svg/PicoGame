#pragma once

#include "Engine/TimerHandle.h"
#include "Subsystems/WorldSubsystem.h"
#include "TrialConfigSubsystem.generated.h"

struct FActorsInitializedParams;
struct FTrialConfig;

UCLASS()
class UTrialConfigSubsystem final : public UWorldSubsystem
{
    GENERATED_BODY()

public:
    virtual void Initialize(FSubsystemCollectionBase& Collection) override;
    virtual void Deinitialize() override;
    virtual void OnWorldBeginPlay(UWorld& InWorld) override;

    static void EnsureAppliedForWorld(UWorld* World);
    static void EnsureTrialCountSyncedForWorld(UWorld* World);

protected:
    virtual bool DoesSupportWorldType(EWorldType::Type WorldType) const override;

private:
    void OnActorsInitialized(const FActorsInitializedParams& Params);
    void ScanWorld();
    void ApplyToActor(AActor* Actor);
    void ScheduleTrialCountSyncNextTick();
    void SyncTrialCountNextTick();
    void SyncTrialCountForActor(AActor* Actor);

    FDelegateHandle InitializedHandle;
    FDelegateHandle SpawnedHandle;
    bool bLoadAttempted = false;
    TSharedPtr<FTrialConfig> Config;
    TSet<TWeakObjectPtr<AActor>> AppliedActors;
    TSet<TWeakObjectPtr<AActor>> TrialCountSyncedActors;
    FTimerHandle NextTickTrialCountTimer;
};
