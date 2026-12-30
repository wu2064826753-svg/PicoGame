#pragma once

#include "ABiasDatasetLibrary.h"

namespace ABiasDataset
{
	void AddIssue(TArray<FABiasImportIssue>& Issues, FString Message, int32 Line = 0, int32 Column = 0);
	bool ParseCsv(const TArray<uint8>& Bytes, FABiasTrialTable& Table, TArray<FABiasImportIssue>& Issues);
	bool IsRelativeImagePath(const FString& Path);
}
