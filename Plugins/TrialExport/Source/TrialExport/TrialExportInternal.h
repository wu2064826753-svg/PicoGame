#pragma once

#include "CoreMinimal.h"

DECLARE_LOG_CATEGORY_EXTERN(LogTrialExport, Log, All);

namespace TrialExport
{
FString ResolveExportDirectory();

struct FStage
{
    FString Module;
    FString Phase;
    uint64 Revision = 0;
};

FStage ReadStage();
void RestoreStageIfUnchanged(const FStage& Before);
}
