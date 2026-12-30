#include "ProbeTimingLibrary.h"
#include "TrialConfigSubsystem.h"
#include "Camera/CameraComponent.h"
#include "Components/SkeletalMeshComponent.h"
#include "Components/WidgetComponent.h"
#include "Engine/Engine.h"
#include "Engine/World.h"
#include "GameFramework/Pawn.h"
#include "HAL/CriticalSection.h"
#include "Kismet/GameplayStatics.h"
#include "Misc/ScopeLock.h"

namespace
{
const FName ChestSocket(TEXT("spine_03"));
FCriticalSection GLatchMutex;
int64 GLatchedTrialIndex = -1;
FDateTime GLatchedOnsetUtc;
bool GbHasLatchedOnset = false;

bool ChestRayClear(AActor* Enemy, AActor* LeftDoor, AActor* RightDoor)
{
    if (!IsValid(Enemy) || Enemy->IsHidden() || !IsValid(LeftDoor) || !IsValid(RightDoor))
        return false;
    UWorld* World = Enemy->GetWorld();
    APawn* Pawn = UGameplayStatics::GetPlayerPawn(World, 0);
    const auto* Mesh = Enemy->FindComponentByClass<USkeletalMeshComponent>();
    if (!Pawn || !Mesh || !Mesh->IsVisible() || !Mesh->DoesSocketExist(ChestSocket))
        return false;

    UCameraComponent* Camera = nullptr;
    TInlineComponentArray<UCameraComponent*> Cameras(Pawn);
    for (auto* Candidate : Cameras)
    {
        if (Candidate->IsActive())
        {
            Camera = Candidate;
            break;
        }
    }
    if (!Camera) return false;

    const FVector Eye = Camera->GetComponentLocation();
    const FVector Chest = Mesh->GetSocketLocation(ChestSocket);
    const FVector Delta = Chest - Eye;
    const FVector Local = Camera->GetComponentQuat().UnrotateVector(Delta);
    const double HalfWidth = Local.X * FMath::Tan(FMath::DegreesToRadians(Camera->FieldOfView * 0.5));
    if (Local.X <= 0 || FMath::Abs(Local.Y) > HalfWidth || FMath::Abs(Local.Z) > HalfWidth)
        return false;

    // The two sliding panels are axis-aligned in L_Office. Include their physical
    // extent even if a cooked door mesh has no visibility collision.
    for (AActor* Door : {LeftDoor, RightDoor})
    {
        const FBox Box = Door->GetComponentsBoundingBox(true);
        if (!Box.IsValid || FMath::LineBoxIntersection(Box, Eye, Chest, Delta))
            return false;
    }

    FCollisionQueryParams Params(SCENE_QUERY_STAT(ProbeChest), true, Pawn);
    Params.AddIgnoredActor(Enemy);
    TArray<AActor*> Attachments;
    Pawn->GetAttachedActors(Attachments, true, true);
    Params.AddIgnoredActors(Attachments);
    // The dialogue and menu keep their VR pointer collision after dismissal.
    // Skip UI hit planes and hidden cue meshes, but still check the world behind them.
    for (int32 Pass = 0; Pass < 12; ++Pass)
    {
        FHitResult Hit;
        if (!World->LineTraceSingleByChannel(Hit, Eye, Chest, ECC_Visibility, Params)) return true;
        UPrimitiveComponent* Blocker = Hit.GetComponent();
        if (!Blocker) return false;
        if (!Blocker->IsA<UWidgetComponent>() && Blocker->IsVisible() &&
            !Blocker->bHiddenInGame && (!Hit.GetActor() || !Hit.GetActor()->IsHidden()))
            return false;
        Params.AddIgnoredComponent(Blocker);
    }
    return false;
}
}

void UProbeTimingLibrary::ConfigureProbeTick(AActor* Manager)
{
    if (IsValid(Manager))
    {
        UTrialConfigSubsystem::EnsureAppliedForWorld(Manager->GetWorld());
        Manager->SetTickGroup(TG_PostUpdateWork);
    }
}

bool UProbeTimingLibrary::IsProbeChestVisible(AActor* Enemy, AActor* LeftDoor, AActor* RightDoor,
    double OpeningStartTime, int64 TrialIndex)
{
    const bool Visible = ChestRayClear(Enemy, LeftDoor, RightDoor);
    if (Visible)
    {
        FScopeLock Lock(&GLatchMutex);
        if (!GbHasLatchedOnset || GLatchedTrialIndex != TrialIndex)
        {
            GLatchedTrialIndex = TrialIndex;
            GLatchedOnsetUtc = FDateTime::UtcNow();
            GbHasLatchedOnset = true;
        }
    }
    if (IsValid(Enemy))
    {
        const double WaitMs = (UGameplayStatics::GetRealTimeSeconds(Enemy) - OpeningStartTime) * 1000.0;
        if (Visible)
        {
            UE_LOG(LogTemp, Display, TEXT("ProbeChestVisible trial=%lld openToChestMs=%.3f"),
                static_cast<long long>(TrialIndex), WaitMs);
        }
        else if (WaitMs > 2000 && GEngine)
        {
            GEngine->AddOnScreenDebugMessage(241773, 0.1f, FColor::Yellow, TEXT("Waiting for target visibility"));
        }
    }
    return Visible;
}

bool UProbeTimingLibrary::IsProbeResponseOpen(const UObject* WorldContextObject, bool WaitingForChest,
    double TargetStartTime, double TargetTime)
{
    if (WaitingForChest) return false;
    const double RT = (UGameplayStatics::GetRealTimeSeconds(WorldContextObject) - TargetStartTime) * 1000.0;
    return RT >= 0.0 && RT <= TargetTime;
}

bool UProbeTimingLibrary::PeekLatchedTargetOnsetUtc(int64 TrialIndex, FDateTime& OutOnsetUtc)
{
    FScopeLock Lock(&GLatchMutex);
    if (GbHasLatchedOnset && GLatchedTrialIndex == TrialIndex)
    {
        OutOnsetUtc = GLatchedOnsetUtc;
        return true;
    }
    return false;
}

void UProbeTimingLibrary::ClearLatchedTargetOnsetUtc(int64 TrialIndex)
{
    FScopeLock Lock(&GLatchMutex);
    if (GbHasLatchedOnset && GLatchedTrialIndex == TrialIndex)
    {
        GbHasLatchedOnset = false;
        GLatchedTrialIndex = -1;
        GLatchedOnsetUtc = FDateTime();
    }
}
