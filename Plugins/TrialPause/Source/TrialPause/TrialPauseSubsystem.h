#pragma once

#include "Subsystems/WorldSubsystem.h"
#include "TrialPauseSubsystem.generated.h"

UCLASS()
class UTrialPauseSubsystem : public UTickableWorldSubsystem
{
    GENERATED_BODY()
public:

    virtual void OnWorldBeginPlay(UWorld& World) override;
    virtual bool IsTickableWhenPaused() const override { return true; }
    virtual bool IsTickable() const override { return Panel != nullptr; }
    virtual void Tick(float DeltaTime) override;
    virtual TStatId GetStatId() const override;

private:
    void BindControls();
    void Toggle();
    void Press(int32 Hand);
    void Release(int32 Hand);
    int32 Aim();
    void Refresh();
    void Resume();

    UPROPERTY()
    TObjectPtr<class UWidgetComponent> Panel;
    UPROPERTY()
    TObjectPtr<class UEnhancedInputComponent> Controls;
    TWeakObjectPtr<class UWidgetInteractionComponent> Pointer;
    TWeakObjectPtr<class UNiagaraComponent> Laser;
    TWeakObjectPtr<class UMotionControllerComponent> Grip;
    TArray<FVector> OriginalPoints;
    bool bLaserVisible = false;
    bool bLaserActive = false;
    bool bGripPausedTick = false;
    TWeakObjectPtr<APlayerController> Player;
    double PausedAt = 0;
    int32 Hover = INDEX_NONE;
    int32 Pending = INDEX_NONE;
    bool Held[2] = {};
};

