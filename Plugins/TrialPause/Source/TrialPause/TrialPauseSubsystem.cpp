#include "TrialPauseSubsystem.h"
#include "Components/WidgetComponent.h"
#include "EnhancedInputComponent.h"
#include "Components/WidgetInteractionComponent.h"
#include "GameFramework/Pawn.h"
#include "MotionControllerComponent.h"
#include "NiagaraComponent.h"
#include "NiagaraDataInterfaceArrayFunctionLibrary.h"
#include "Engine/World.h"
#include "EngineUtils.h"
#include "GameFramework/PlayerController.h"
#include "Kismet/GameplayStatics.h"
#include "Kismet/KismetSystemLibrary.h"
#include "TimerManager.h"
#include "Widgets/Layout/SBorder.h"
#include "Widgets/Text/STextBlock.h"

IMPLEMENT_MODULE(FDefaultModuleImpl, TrialPause)

void UTrialPauseSubsystem::OnWorldBeginPlay(UWorld& World)
{
    if (World.GetNetMode() != NM_DedicatedServer)
        World.GetTimerManager().SetTimerForNextTick(this, &UTrialPauseSubsystem::BindControls);
}

void UTrialPauseSubsystem::BindControls()
{
    Player = GetWorld()->GetFirstPlayerController();
    if (!Player.IsValid() || !Player->IsLocalController()) return;
    Controls = NewObject<UEnhancedInputComponent>(Player.Get());
    Controls->RegisterComponent();
    auto Action = [](const TCHAR* Suffix) {
        const FString Name = FString(TEXT("IA_TrialPause")) + Suffix;
        return LoadObject<UInputAction>(nullptr, *(TEXT("/Game/Code/Input/Pause/") + Name + TEXT(".") + Name));
    };
    Controls->BindAction(Action(TEXT("Toggle")), ETriggerEvent::Started, this, &UTrialPauseSubsystem::Toggle);
    Controls->Priority = 10000;
    for (int32 Hand = 0; Hand < 2; ++Hand)
    {
        auto* Trigger = Action(Hand == 0 ? TEXT("Left") : TEXT("Right"));
        Controls->BindAction(Trigger, ETriggerEvent::Started, this, &UTrialPauseSubsystem::Press, Hand);
        Controls->BindAction(Trigger, ETriggerEvent::Completed, this, &UTrialPauseSubsystem::Release, Hand);
    }
    Player->PushInputComponent(Controls);
}

TStatId UTrialPauseSubsystem::GetStatId() const
{
    RETURN_QUICK_DECLARE_CYCLE_STAT(UTrialPauseSubsystem, STATGROUP_Tickables);
}
void UTrialPauseSubsystem::Toggle()
{
    if (Panel) { if (!Held[0] && !Held[1]) Resume(); return; }
    if (!Player.IsValid() || UGameplayStatics::IsGamePaused(this)) return;
    APawn* Pawn = Player->GetPawn();
    if (!Pawn) return;
    // BeginPlay reparents RightWidgetInteraction to the pistol's MuzzleLocation.
    // Follow that actual hierarchy, including the grip driving the gun.
    Pointer.Reset();
    Laser.Reset();
    Grip.Reset();
    for (auto* Component : TInlineComponentArray<UNiagaraComponent*>(Pawn))
    {
        if (Component->GetFName() != TEXT("MenuLaser")) continue;
        Laser = Component;
        Pointer = Cast<UWidgetInteractionComponent>(Component->GetAttachParent());
        break;
    }
    if (!Pointer.IsValid())
    {
        UE_LOG(LogTemp, Warning, TEXT("TrialPause: pistol MenuLaser or its interaction component is missing"));
        return;
    }
    for (auto* Parent = Pointer->GetAttachParent(); Parent; Parent = Parent->GetAttachParent())
    {
        if (auto* Controller = Cast<UMotionControllerComponent>(Parent))
        {
            Grip = Controller;
            break;
        }
    }
    FVector Eye;
    FRotator View;
    Player->GetPlayerViewPoint(Eye, View);
    if (!UGameplayStatics::SetGamePaused(this, true)) return;
    PausedAt = GetWorld()->GetRealTimeSeconds();
    // Controllers can be hidden in game. Give the world-space panel a visible owner.
    AActor* Host = GetWorld()->SpawnActor<AActor>();
    if (!Host)
    {
        UGameplayStatics::SetGamePaused(this, false);
        return;
    }
    Panel = NewObject<UWidgetComponent>(Host);
    Host->SetRootComponent(Panel);
    Panel->SetCollisionEnabled(ECollisionEnabled::NoCollision);
    Panel->SetDrawSize(FVector2D(800, 620));
    Panel->SetTickableWhenPaused(true);
    Panel->SetTickWhenOffscreen(true);
    Panel->SetWorldScale3D(FVector(0.09));
    Panel->SetWorldLocationAndRotation(Eye + View.Vector() * 100, (-View.Vector()).Rotation());
    Panel->RegisterComponent();
    Controls->bBlockInput = true;
    Hover = Pending = INDEX_NONE;
    if (Grip.IsValid())
    {
        bGripPausedTick = Grip->PrimaryComponentTick.bTickEvenWhenPaused;
        Grip->SetTickableWhenPaused(true);
    }
    bLaserVisible = Laser->IsVisible();
    bLaserActive = Laser->IsActive();
    OriginalPoints = UNiagaraDataInterfaceArrayFunctionLibrary::GetNiagaraArrayVector(Laser.Get(), TEXT("User.PointArray"));
    if (!bLaserActive) Laser->Activate(true);
    Laser->SetVisibility(true);
    Hover = Aim();
    Refresh();
}
void UTrialPauseSubsystem::Refresh()
{
    const TCHAR* Labels[] = { TEXT("继续"), TEXT("再来一次"), TEXT("退出游戏") };
    TSharedRef<SVerticalBox> List = SNew(SVerticalBox);
    auto Row = [&List](const TCHAR* Label, int32 Size, bool Active) {
        List->AddSlot().FillHeight(1).Padding(8)
        [
            SNew(SBorder).BorderImage(FCoreStyle::Get().GetBrush("WhiteBrush"))
            .BorderBackgroundColor(Active ? FLinearColor(0.02f,0.43f,0.39f) : FLinearColor(0.025f,0.05f,0.09f))
            .HAlign(HAlign_Center).VAlign(VAlign_Center)
            [
                SNew(STextBlock).Text(FText::FromString(Label))
                .Font(FCoreStyle::GetDefaultFontStyle("Bold", Size)).ColorAndOpacity(FLinearColor::White)
            ]
        ];
    };
    Row(TEXT("游戏暂停"), 40, false);
    for (int32 I = 0; I < 3; ++I) Row(Labels[I], 34, Pending != INDEX_NONE ? I == Pending : I == Hover);
    Row(TEXT("手枪瞄准选项     右手扳机确认"), 21, false);
    Panel->SetSlateWidget(SNew(SBorder).Padding(20).BorderImage(FCoreStyle::Get().GetBrush("WhiteBrush"))
        .BorderBackgroundColor(FLinearColor(0.008f,0.018f,0.035f))[List]);
    Panel->RequestRenderUpdate();
}

// The panel has 20 px outer padding and five equal 116 px slots with 8 px insets.
static constexpr int32 ButtonAt(double Y, double Z)
{
    if (Y < -372 || Y > 372) return INDEX_NONE;
    for (int32 I = 0; I < 3; ++I)
    {
        const double Offset = Z - (1 - I) * 116;
        if (Offset >= -50 && Offset <= 50) return I;
    }
    return INDEX_NONE;
}

static_assert(ButtonAt(0, 116) == 0 && ButtonAt(0, 0) == 1 && ButtonAt(0, -116) == 2);
static_assert(ButtonAt(0, 58) == INDEX_NONE && ButtonAt(0, -58) == INDEX_NONE);
static_assert(ButtonAt(373, 0) == INDEX_NONE && ButtonAt(0, 232) == INDEX_NONE);

int32 UTrialPauseSubsystem::Aim()
{
    if (!Pointer.IsValid() || !Laser.IsValid()) return INDEX_NONE;
    const FVector Start = Pointer->GetComponentLocation();
    const FVector Direction = Pointer->GetForwardVector();
    const double Range = Pointer->InteractionDistance;
    const FVector Normal = Panel->GetForwardVector();
    const double Facing = Direction.Dot(Normal);
    const double Distance = Facing < -0.001 ? (Panel->GetComponentLocation() - Start).Dot(Normal) / Facing : -1;
    const FVector Hit = Start + Direction * Distance;
    const FVector Local = Panel->GetComponentTransform().InverseTransformPosition(Hit);
    const bool Inside = Distance > 0 && Distance <= Range && FMath::Abs(Local.Y) <= 400 && FMath::Abs(Local.Z) <= 310;
    // Use the same parameter as BP_VRCharacter.UpdateMenuLaser. Its normal Tick is paused.
    const FVector End = Inside ? Hit : Start + Direction * Range;
    UNiagaraDataInterfaceArrayFunctionLibrary::SetNiagaraArrayVector(
        Laser.Get(), TEXT("User.PointArray"), TArray<FVector>{Start, End});
    Laser->AdvanceSimulation(1, 1.f / 90.f);
    return Inside ? ButtonAt(Local.Y, Local.Z) : INDEX_NONE;
}

void UTrialPauseSubsystem::Tick(float DeltaTime)
{
    if (!Panel) return;
    const int32 Current = Aim();
    if (Hover != Current)
    {
        Hover = Current;
        Refresh();
    }
}

void UTrialPauseSubsystem::Press(int32 Hand)
{
    Held[Hand] = true;
    if (!Panel || Hand != 1 || Pending != INDEX_NONE) return;
    Pending = Aim();
    Refresh();
}

// Keep gameplay input blocked until both triggers are up, so confirming cannot fire a shot.
void UTrialPauseSubsystem::Release(int32 Hand)
{
    Held[Hand] = false;
    if (!Panel || Pending == INDEX_NONE || Held[0] || Held[1] || !Player.IsValid()) return;
    const int32 Choice = Pending;
    Resume();
    if (Choice == 1)
        UGameplayStatics::OpenLevel(this, FName(*UGameplayStatics::GetCurrentLevelName(this, true)));
    else if (Choice == 2)
        UKismetSystemLibrary::QuitGame(this, Player.Get(), EQuitPreference::Quit, false);
}
void UTrialPauseSubsystem::Resume()
{
    if (!UGameplayStatics::SetGamePaused(this, false)) return;
    Panel->GetOwner()->Destroy();
    Panel = nullptr;
    Controls->bBlockInput = false;
    if (Grip.IsValid()) Grip->SetTickableWhenPaused(bGripPausedTick);
    if (Laser.IsValid())
    {
        UNiagaraDataInterfaceArrayFunctionLibrary::SetNiagaraArrayVector(
            Laser.Get(), TEXT("User.PointArray"), OriginalPoints);
        Laser->SetVisibility(bLaserVisible);
        if (!bLaserActive) Laser->Deactivate();
    }
    // The trial blueprint compares these timestamps against real time, which advances during pause.
    const double Duration = GetWorld()->GetRealTimeSeconds() - PausedAt;
    for (TActorIterator<AActor> It(GetWorld()); It; ++It)
    {
        if (It->GetClass()->GetFName() != TEXT("BP_TrialManager_C")) continue;
        for (const TCHAR* Name : {TEXT("StateStartTime"), TEXT("TargetStartTime"), TEXT("OpeningStartTime")})
        {
            auto* Field = FindFProperty<FNumericProperty>(It->GetClass(), Name);
            if (!Field || !Field->IsFloatingPoint()) continue;
            void* Ptr = Field->ContainerPtrToValuePtr<void>(*It);
            const double Start = Field->GetFloatingPointPropertyValue(Ptr);
            if (Start >= 0) Field->SetFloatingPointPropertyValue(Ptr, Start + Duration);
        }
    }
}



