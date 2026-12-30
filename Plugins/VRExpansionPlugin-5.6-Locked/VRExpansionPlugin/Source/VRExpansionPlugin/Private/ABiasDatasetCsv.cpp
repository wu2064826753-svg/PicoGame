#include "ABiasDatasetCsv.h"

#include "Containers/StringConv.h"
#include "Misc/Paths.h"

namespace ABiasDataset
{
	namespace
	{
		const TArray<FString> DotProbeHeaders{
			TEXT("左图"), TEXT("右图"), TEXT("探测点位置"), TEXT("性别"), TEXT("情绪类型"),
			TEXT("情绪面孔位置"), TEXT("图片"), TEXT("探测点一致性"), TEXT("控制条件")
		};
		const TArray<FString> VisualSearchHeaders{
			TEXT("左上图"), TEXT("右上图"), TEXT("左下图"), TEXT("右下图"), TEXT("性别"),
			TEXT("图片"), TEXT("情绪面孔位置"), TEXT("正确面孔位置")
		};

		const TSet<FString> ReservedExportHeaders{
			TEXT("TimeUTC"), TEXT("SubjectUID"), TEXT("StudentId"), TEXT("Phone"), TEXT("Group"),
			TEXT("Module"), TEXT("Phase"), TEXT("Series"), TEXT("Trial"), TEXT("LeftImage"), TEXT("RightImage"),
			TEXT("TopLeftImage"), TEXT("TopRightImage"), TEXT("BottomLeftImage"), TEXT("BottomRightImage"),
			TEXT("Target"), TEXT("TargetCongruent"), TEXT("RESP"), TEXT("RT_ms"), TEXT("TargetOnsetUTC"),
			TEXT("ResponseUTC"), TEXT("ACC"), TEXT("Timeout"), TEXT("ValidRT"), TEXT("OriginalValidRT"),
			TEXT("DesktopValidRT"), TEXT("FilterReason"), TEXT("AppliedMinRT_ms"), TEXT("AppliedMaxRT_ms"),
			TEXT("Fixation_ms"), TEXT("Interval1_ms"), TEXT("Interval3_ms"), TEXT("Cue_ms"), TEXT("Interval2_ms"),
			TEXT("TargetLimit_ms"), TEXT("Feedback_ms"), TEXT("MinRT_ms"), TEXT("MaxRT_ms"), TEXT("RTOrigin"),
			TEXT("EyeGazeData"), TEXT("ControlCsvLine"), TEXT("OrderMode"), TEXT("RandomSeed")
		};

		enum class EFieldState { Unquoted, Quoted, AfterQuote };

		bool HasRequiredHeaders(const TArray<FString>& Headers, const TArray<FString>& Required)
		{
			if (Headers.Num() < Required.Num())
			{
				return false;
			}
			for (int32 Column = 0; Column < Required.Num(); ++Column)
			{
				if (Headers[Column] != Required[Column])
				{
					return false;
				}
			}
			return true;
		}

		bool ReadRecords(const FString& Text, TArray<FABiasTrialRow>& Records, TArray<FABiasImportIssue>& Issues)
		{
			FABiasTrialRow Record;
			Record.CsvLine = 1;
			FString Cell;
			int32 Line = 1;
			EFieldState State = EFieldState::Unquoted;
			const auto EndField = [&]()
			{
				Record.Cells.Add(MoveTemp(Cell));
				Cell.Reset();
				State = EFieldState::Unquoted;
			};
			const auto EndRecord = [&]()
			{
				EndField();
				if (Record.Cells.Num() > 1 || !Record.Cells[0].TrimStartAndEnd().IsEmpty())
				{
					Records.Add(MoveTemp(Record));
				}
				Record = FABiasTrialRow{};
				Record.CsvLine = Line + 1;
			};

			for (int32 Index = 0; Index < Text.Len(); ++Index)
			{
				const TCHAR Character = Text[Index];
				const bool bNewline = Character == TEXT('\r') || Character == TEXT('\n');
				if (State == EFieldState::Quoted)
				{
					if (Character == TEXT('"'))
					{
						State = EFieldState::AfterQuote;
					}
					else
					{
						Cell.AppendChar(bNewline ? TEXT('\n') : Character);
					}
				}
				else if (bNewline)
				{
					EndRecord();
				}
				else if (Character == TEXT(','))
				{
					EndField();
				}
				else if (Character == TEXT('"') && State == EFieldState::AfterQuote)
				{
					Cell.AppendChar(Character);
					State = EFieldState::Quoted;
				}
				else if (Character == TEXT('"') && Cell.IsEmpty())
				{
					State = EFieldState::Quoted;
				}
				else if (Character == TEXT('"') || State == EFieldState::AfterQuote)
				{
					AddIssue(Issues, TEXT("Invalid CSV quoting."), Line, Record.Cells.Num() + 1);
					return false;
				}
				else
				{
					Cell.AppendChar(Character);
				}

				if (bNewline)
				{
					if (Character == TEXT('\r') && Index + 1 < Text.Len() && Text[Index + 1] == TEXT('\n'))
					{
						++Index;
					}
					++Line;
				}
			}

			if (State == EFieldState::Quoted)
			{
				AddIssue(Issues, TEXT("Unclosed quoted CSV field."), Line, Record.Cells.Num() + 1);
				return false;
			}
			EndRecord();
			return true;
		}

		FString NormalizeImageReference(const FString& Cell)
		{
			FString Path = Cell.TrimStartAndEnd();
			// Unity prefixes stimulus references with the emotion label, such as "(中性)tt1/file.png".
			if (Path.StartsWith(TEXT("(")))
			{
				int32 Depth = 0;
				for (int32 Index = 0; Index < Path.Len(); ++Index)
				{
					if (Path[Index] == TEXT('('))
					{
						++Depth;
					}
					else if (Path[Index] == TEXT(')') && --Depth == 0)
					{
						Path.RightChopInline(Index + 1);
						break;
					}
				}
			}
			Path.TrimStartAndEndInline();
			Path.ReplaceInline(TEXT("\\"), TEXT("/"));
			Path.RemoveFromStart(TEXT("TestImg/"), ESearchCase::CaseSensitive);
			return Path;
		}
	}

	void AddIssue(TArray<FABiasImportIssue>& Issues, FString Message, int32 Line, int32 Column)
	{
		FABiasImportIssue& Issue = Issues.AddDefaulted_GetRef();
		Issue.CsvLine = Line;
		Issue.CsvColumn = Column;
		Issue.Message = MoveTemp(Message);
	}

	bool IsRelativeImagePath(const FString& Path)
	{
		if (Path.IsEmpty() || !FPaths::IsRelative(Path) || Path.Contains(TEXT("\\")) || Path.Contains(TEXT(":")))
		{
			return false;
		}
		TArray<FString> Parts;
		Path.ParseIntoArray(Parts, TEXT("/"), false);
		for (const FString& Part : Parts)
		{
			if (Part.IsEmpty() || Part == TEXT(".") || Part.EndsWith(TEXT(".")) ||
				Part.EndsWith(TEXT(" ")) || !FPaths::ValidatePath(Part))
			{
				return false;
			}
			for (const TCHAR Character : Part)
			{
				if (Character < TEXT(' '))
				{
					return false;
				}
			}
		}
		const FString Extension = FPaths::GetExtension(Path).ToLower();
		return Extension == TEXT("png") || Extension == TEXT("jpg") || Extension == TEXT("jpeg");
	}

	bool ParseCsv(const TArray<uint8>& Bytes, FABiasTrialTable& Table, TArray<FABiasImportIssue>& Issues)
	{
		const int32 BomSize = Bytes.Num() >= 3 && Bytes[0] == 0xef && Bytes[1] == 0xbb && Bytes[2] == 0xbf ? 3 : 0;
		if (Bytes.Num() == BomSize || Bytes.Contains(0))
		{
			AddIssue(Issues, TEXT("CSV is empty or contains invalid UTF-8 text."));
			return false;
		}
		const auto* Utf8 = reinterpret_cast<const UTF8CHAR*>(Bytes.GetData() + BomSize);
		const FUTF8ToTCHAR Decoded(Utf8, Bytes.Num() - BomSize);
		const FTCHARToUTF8 Encoded(Decoded.Get(), Decoded.Length());
		if (Encoded.Length() != Bytes.Num() - BomSize || FMemory::Memcmp(Encoded.Get(), Utf8, Encoded.Length()) != 0)
		{
			AddIssue(Issues, TEXT("Save the CSV as UTF-8 and try again."));
			return false;
		}

		TArray<FABiasTrialRow> Records;
		if (!ReadRecords(FString(Decoded.Length(), Decoded.Get()), Records, Issues))
		{
			return false;
		}
		if (Records.IsEmpty())
		{
			AddIssue(Issues, TEXT("CSV has no header."));
			return false;
		}

		FABiasTrialTable Candidate;
		Candidate.Headers = MoveTemp(Records[0].Cells);
		for (FString& Header : Candidate.Headers)
		{
			Header.TrimStartAndEndInline();
		}
		int32 ImageColumns = 0;
		if (HasRequiredHeaders(Candidate.Headers, DotProbeHeaders))
		{
			Candidate.ExperimentType = EABiasExperimentType::DotProbe;
			ImageColumns = 2;
		}
		else if (HasRequiredHeaders(Candidate.Headers, VisualSearchHeaders))
		{
			Candidate.ExperimentType = EABiasExperimentType::VisualSearch;
			ImageColumns = 4;
		}
		else
		{
			AddIssue(Issues, TEXT("Expected the Unity dot-probe or visual-search CSV header."), Records[0].CsvLine);
			return false;
		}
		const int32 BaseCount = Candidate.ExperimentType == EABiasExperimentType::DotProbe
			? DotProbeHeaders.Num() : VisualSearchHeaders.Num();
		TSet<FString> SeenHeaders;
		for (int32 Column = 0; Column < Candidate.Headers.Num(); ++Column)
		{
			const FString& Header = Candidate.Headers[Column];
			if (Column >= BaseCount && ReservedExportHeaders.Contains(Header))
			{
				AddIssue(Issues, FString::Printf(TEXT("CSV extension header '%s' is reserved for export."), *Header),
					Records[0].CsvLine, Column + 1);
				return false;
			}
			if (Header.IsEmpty() || SeenHeaders.Contains(Header))
			{
				AddIssue(Issues, TEXT("CSV headers must be non-empty and unique (case-insensitive)."),
					Records[0].CsvLine, Column + 1);
				return false;
			}
			SeenHeaders.Add(Header);
		}
		if (Records.Num() == 1)
		{
			AddIssue(Issues, TEXT("CSV contains no trials."));
			return false;
		}

		for (int32 Index = 1; Index < Records.Num(); ++Index)
		{
			FABiasTrialRow& Row = Records[Index];
			if (Row.Cells.Num() != Candidate.Headers.Num())
			{
				AddIssue(Issues, FString::Printf(TEXT("Expected %d columns, found %d."),
					Candidate.Headers.Num(), Row.Cells.Num()), Row.CsvLine);
				continue;
			}
			for (int32 Column = 0; Column < ImageColumns; ++Column)
			{
				FString Path = NormalizeImageReference(Row.Cells[Column]);
				if (!IsRelativeImagePath(Path))
				{
					AddIssue(Issues, TEXT("Expected a relative PNG or JPEG image path."), Row.CsvLine, Column + 1);
				}
				Row.ImagePaths.Add(MoveTemp(Path));
			}
			if (Candidate.ExperimentType == EABiasExperimentType::DotProbe)
			{
				const FString Position = Row.Cells[2].TrimStartAndEnd();
				if (Position != TEXT("左") && Position != TEXT("右") &&
					!Position.Equals(TEXT("Left"), ESearchCase::IgnoreCase) &&
					!Position.Equals(TEXT("Right"), ESearchCase::IgnoreCase))
				{
					AddIssue(Issues, TEXT("Probe position must be 左, 右, Left or Right."), Row.CsvLine, 3);
				}
			}
			else if (Candidate.ExperimentType == EABiasExperimentType::VisualSearch)
			{
				const FString CorrectPosition = Row.Cells[7].TrimStartAndEnd();
				if (CorrectPosition.Len() != 1 || CorrectPosition[0] < TEXT('1') || CorrectPosition[0] > TEXT('4'))
				{
					AddIssue(Issues, TEXT("Correct face position must be between 1 and 4."), Row.CsvLine, 8);
				}
			}
			Candidate.Rows.Add(MoveTemp(Row));
		}
		if (!Issues.IsEmpty())
		{
			return false;
		}
		Table = MoveTemp(Candidate);
		return true;
	}
}
