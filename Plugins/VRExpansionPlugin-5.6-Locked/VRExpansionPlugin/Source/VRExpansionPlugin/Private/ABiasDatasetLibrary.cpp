#include "ABiasDatasetLibrary.h"

#include "ABiasDatasetCsv.h"
#include "Dom/JsonObject.h"
#include "Engine/Texture2D.h"
#include "HAL/FileManager.h"
#include "HAL/PlatformFileManager.h"
#include "IImageWrapper.h"
#include "IImageWrapperModule.h"
#include "ImageCore.h"
#include "ImageUtils.h"
#include "Misc/FileHelper.h"
#include "Misc/Paths.h"
#include "Modules/ModuleManager.h"
#include "Serialization/JsonSerializer.h"
#if PLATFORM_ANDROID
#include "Android/AndroidJavaEnv.h"
#endif

namespace
{
	using namespace ABiasDataset;

	constexpr int64 MaxCsvBytes = 8 * 1024 * 1024;
	constexpr int64 MaxImageBytes = 32 * 1024 * 1024;
	constexpr int64 MaxPreloadBytes = 256 * 1024 * 1024;
	constexpr int64 MaxImageSide = 4096;
	const TCHAR* const StoredCsv = TEXT("trials.csv");
	const TCHAR* const StoredImages = TEXT("images");
	const TCHAR* const ManifestName = TEXT("dataset.json");

#if PLATFORM_ANDROID
	FString GetDatasetExternalFilesDir()
	{
		jobject Activity = AndroidJavaEnv::GetGameActivityThis();
		if (!Activity) return {};
		JNIEnv* Env = AndroidJavaEnv::GetJavaEnv();
		if (!Env) return {};
		// A failed directory lookup is recoverable. UE's CheckJavaException asserts in debug builds.
		const auto ClearException = [Env]()
		{
			if (!Env->ExceptionCheck()) return false;
			Env->ExceptionClear();
			return true;
		};
		FScopedJavaObject<jclass> ActivityClass(Env, Env->GetObjectClass(Activity));
		if (ClearException() || !*ActivityClass) return {};
		jmethodID GetDir = Env->GetMethodID(*ActivityClass, "getExternalFilesDir", "(Ljava/lang/String;)Ljava/io/File;");
		if (ClearException() || !GetDir) return {};
		FScopedJavaObject<jobject> Dir(Env, Env->CallObjectMethod(Activity, GetDir, nullptr));
		if (ClearException() || !*Dir) return {};
		FScopedJavaObject<jclass> FileClass(Env, Env->GetObjectClass(*Dir));
		if (ClearException() || !*FileClass) return {};
		jmethodID GetPath = Env->GetMethodID(*FileClass, "getAbsolutePath", "()Ljava/lang/String;");
		if (ClearException() || !GetPath) return {};
		FScopedJavaObject<jstring> Path(Env, static_cast<jstring>(Env->CallObjectMethod(*Dir, GetPath)));
		if (ClearException() || !*Path) return {};
		return FJavaHelper::FStringFromParam(Env, *Path);
	}
#endif

	bool ReadFile(const FString& Path, int64 Limit, TArray<uint8>& Bytes, FString& Error)
	{
		IPlatformFile& Files = FPlatformFileManager::Get().GetPlatformFile();
		TUniquePtr<IFileHandle> File(Files.OpenRead(*Path));
		if (!File)
		{
			Error = FString::Printf(TEXT("Unable to open file: %s"), *Path);
			return false;
		}
		const int64 Size = File->Size();
		if (Size <= 0 || Size > Limit)
		{
			Error = FString::Printf(TEXT("File must contain between 1 and %lld bytes: %s"), Limit, *Path);
			return false;
		}
		Bytes.SetNumUninitialized(static_cast<int32>(Size));
		if (!File->Read(Bytes.GetData(), Size))
		{
			Error = FString::Printf(TEXT("Unable to read file: %s"), *Path);
			return false;
		}
		return true;
	}

	bool ReadTable(const FString& CsvFile, TArray<uint8>& Bytes, FABiasTrialTable& Table, TArray<FABiasImportIssue>& Issues)
	{
		FString Error;
		if (!ReadFile(CsvFile, MaxCsvBytes, Bytes, Error))
		{
			AddIssue(Issues, MoveTemp(Error));
			return false;
		}
		return ParseCsv(Bytes, Table, Issues);
	}

	bool DecodeImage(const FString& ImageFile, TArray<uint8>& Bytes, FImage& Image, FString& Error)
	{
		const FString Extension = FPaths::GetExtension(ImageFile).ToLower();
		const EImageFormat ExpectedFormat = Extension == TEXT("png") ? EImageFormat::PNG :
			(Extension == TEXT("jpg") || Extension == TEXT("jpeg")) ? EImageFormat::JPEG : EImageFormat::Invalid;
		if (ExpectedFormat == EImageFormat::Invalid)
		{
			Error = FString::Printf(TEXT("Expected a PNG or JPEG file: %s"), *ImageFile);
			return false;
		}
		if (!ReadFile(ImageFile, MaxImageBytes, Bytes, Error))
		{
			return false;
		}
		IImageWrapperModule& ImageWrapper = FModuleManager::LoadModuleChecked<IImageWrapperModule>(TEXT("ImageWrapper"));
		if (ImageWrapper.DetectImageFormat(Bytes.GetData(), Bytes.Num()) != ExpectedFormat)
		{
			Error = FString::Printf(TEXT("Image contents do not match the file extension: %s"), *ImageFile);
			return false;
		}
		const TSharedPtr<IImageWrapper> Decoder = ImageWrapper.CreateImageWrapper(ExpectedFormat);
		if (!Decoder || !Decoder->SetCompressed(Bytes.GetData(), Bytes.Num()))
		{
			Error = FString::Printf(TEXT("Unable to read the image header: %s"), *ImageFile);
			return false;
		}
		if (Decoder->GetWidth() <= 0 || Decoder->GetHeight() <= 0 ||
			Decoder->GetWidth() > MaxImageSide || Decoder->GetHeight() > MaxImageSide)
		{
			Error = FString::Printf(TEXT("Image dimensions must be between 1 and %lld pixels per side: %s"), MaxImageSide, *ImageFile);
			return false;
		}
		if (!FImageUtils::DecompressImage(Bytes.GetData(), Bytes.Num(), Image))
		{
			Error = FString::Printf(TEXT("Unable to decode image: %s"), *ImageFile);
			return false;
		}
		return true;
	}

	UTexture2D* MakeTexture(FImage& Image, const FString& SourcePath)
	{
		Image.ChangeFormat(ERawImageFormat::BGRA8, EGammaSpace::sRGB);
		UTexture2D* Texture = FImageUtils::CreateTexture2DFromImage(Image);
		if (Texture && !SourcePath.IsEmpty())
		{
			UABiasImageSourceUserData* UserData = NewObject<UABiasImageSourceUserData>(Texture);
			UserData->SourceImagePath = SourcePath;
			Texture->AddAssetUserData(UserData);
		}
		return Texture;
	}

	bool VisitImages(const FABiasTrialTable& Table, const FString& ImageDirectory, TArray<FABiasImportIssue>& Issues,
		TFunctionRef<bool(const FString&, const TArray<uint8>&, FImage&, FString&)> OnImage)
	{
		if (Table.Rows.IsEmpty() || ImageDirectory.IsEmpty())
		{
			AddIssue(Issues, TEXT("A parsed trial table and image directory are required."));
			return false;
		}
		TSet<FString> Visited;
		for (const FABiasTrialRow& Row : Table.Rows)
		{
			for (int32 Column = 0; Column < Row.ImagePaths.Num(); ++Column)
			{
				const FString& Path = Row.ImagePaths[Column];
				if (!IsRelativeImagePath(Path))
				{
					AddIssue(Issues, TEXT("Invalid relative image path."), Row.CsvLine, Column + 1);
					continue;
				}
				if (const FString* PreviousPath = Visited.Find(Path))
				{
					if (!PreviousPath->Equals(Path, ESearchCase::CaseSensitive))
					{
						AddIssue(Issues, FString::Printf(TEXT("Image path casing differs from %s."), **PreviousPath),
							Row.CsvLine, Column + 1);
					}
					continue;
				}
				Visited.Add(Path);
				TArray<uint8> Bytes;
				FImage Image;
				FString Error;
				if (!DecodeImage(ImageDirectory / Path, Bytes, Image, Error) || !OnImage(Path, Bytes, Image, Error))
				{
					AddIssue(Issues, MoveTemp(Error), Row.CsvLine, Column + 1);
				}
			}
		}
		return Issues.IsEmpty();
	}

	bool SaveBytes(const FString& Path, const TArray<uint8>& Bytes, FString& Error)
	{
		IFileManager& Files = IFileManager::Get();
		if (Files.MakeDirectory(*FPaths::GetPath(Path), true) && FFileHelper::SaveArrayToFile(Bytes, *Path, &Files))
		{
			return true;
		}
		Error = FString::Printf(TEXT("Unable to store file: %s"), *Path);
		return false;
	}

	bool PublishManifest(const FString& Directory, const FABiasDatasetVersion& Dataset, EABiasExperimentType ExperimentType)
	{
		const TSharedRef<FJsonObject> Manifest = MakeShared<FJsonObject>();
		Manifest->SetNumberField(TEXT("schemaVersion"), 1);
		Manifest->SetStringField(TEXT("datasetId"), Dataset.DatasetId);
		Manifest->SetNumberField(TEXT("version"), Dataset.Version);
		Manifest->SetStringField(TEXT("experimentType"),
			ExperimentType == EABiasExperimentType::DotProbe ? TEXT("dotProbe") : TEXT("visualSearch"));
		Manifest->SetStringField(TEXT("csvFile"), StoredCsv);
		Manifest->SetStringField(TEXT("imageDirectory"), StoredImages);
		Manifest->SetNumberField(TEXT("trialCount"), Dataset.TrialCount);
		Manifest->SetNumberField(TEXT("imageCount"), Dataset.ImageCount);

		FString Json;
		const FString PendingPath = Directory / (FString(ManifestName) + TEXT(".tmp"));
		return FJsonSerializer::Serialize(Manifest, TJsonWriterFactory<>::Create(&Json)) &&
			FFileHelper::SaveStringToFile(Json, *PendingPath, FFileHelper::EEncodingOptions::ForceUTF8WithoutBOM) &&
			FPlatformFileManager::Get().GetPlatformFile().MoveFile(*(Directory / ManifestName), *PendingPath);
	}
}

FString UABiasDatasetLibrary::GetDatasetRoot()
{
#if PLATFORM_ANDROID
	FString ExternalFiles = GetDatasetExternalFilesDir();
	if (ExternalFiles.IsEmpty())
	{
		ExternalFiles = FPaths::ProjectPersistentDownloadDir();
	}
	if (!ExternalFiles.IsEmpty())
	{
		return ExternalFiles / TEXT("ABiasDatasets");
	}
	return FPaths::ProjectSavedDir() / TEXT("ABiasDatasets");
#else
	return FPaths::ConvertRelativePathToFull(FPaths::ProjectSavedDir() / TEXT("ABiasDatasets"));
#endif
}

bool UABiasDatasetLibrary::ReadCsv(const FString& CsvFile, FABiasTrialTable& Table, TArray<FABiasImportIssue>& Issues)
{
	Table = FABiasTrialTable{};
	Issues.Reset();
	TArray<uint8> Bytes;
	return ReadTable(CsvFile, Bytes, Table, Issues);
}

bool UABiasDatasetLibrary::LoadImage(const FString& ImageFile, UTexture2D*& Texture, FString& Error)
{
	Texture = nullptr;
	Error.Reset();
	TArray<uint8> Bytes;
	FImage Image;
	if (!DecodeImage(ImageFile, Bytes, Image, Error))
	{
		return false;
	}
	Texture = MakeTexture(Image, ImageFile);
	if (!Texture)
	{
		Error = FString::Printf(TEXT("Unable to create runtime texture: %s"), *ImageFile);
	}
	return Texture != nullptr;
}

bool UABiasDatasetLibrary::ValidateDataset(const FString& CsvFile, const FString& ImageDirectory,
	FABiasTrialTable& Table, TArray<FABiasImportIssue>& Issues)
{
	FABiasTrialTable Candidate;
	Table = FABiasTrialTable{};
	if (!ReadCsv(CsvFile, Candidate, Issues) || !VisitImages(Candidate, ImageDirectory, Issues,
		[](const FString&, const TArray<uint8>&, FImage&, FString&) { return true; }))
	{
		return false;
	}
	Table = MoveTemp(Candidate);
	return true;
}

bool UABiasDatasetLibrary::ImportDataset(const FString& CsvFile, const FString& ImageDirectory,
	FABiasDatasetVersion& Dataset, TArray<FABiasImportIssue>& Issues)
{
	Dataset = FABiasDatasetVersion{};
	Issues.Reset();
	TArray<uint8> CsvBytes;
	FABiasTrialTable Table;
	if (!ReadTable(CsvFile, CsvBytes, Table, Issues))
	{
		return false;
	}

	FABiasDatasetVersion Candidate;
	Candidate.DatasetId = FGuid::NewGuid().ToString(EGuidFormats::DigitsWithHyphensLower);
	Candidate.Version = 1;
	Candidate.TrialCount = Table.Rows.Num();
	const FString DatasetDirectory = GetDatasetRoot() / Candidate.DatasetId;
	const FString VersionDirectory = DatasetDirectory / FString::FromInt(Candidate.Version);
	Candidate.CsvFile = VersionDirectory / StoredCsv;
	Candidate.ImageDirectory = VersionDirectory / StoredImages;

	FString Error;
	if (!SaveBytes(Candidate.CsvFile, CsvBytes, Error))
	{
		AddIssue(Issues, MoveTemp(Error));
	}
	else if (VisitImages(Table, ImageDirectory, Issues,
		[&](const FString& Path, const TArray<uint8>& Bytes, FImage&, FString& ImageError)
		{
			if (!SaveBytes(Candidate.ImageDirectory / Path, Bytes, ImageError))
			{
				return false;
			}
			++Candidate.ImageCount;
			return true;
		}))
	{
		if (PublishManifest(VersionDirectory, Candidate, Table.ExperimentType))
		{
			Dataset = MoveTemp(Candidate);
			return true;
		}
		AddIssue(Issues, TEXT("Unable to publish the dataset manifest."));
	}

	IFileManager::Get().DeleteDirectory(*DatasetDirectory, false, true);
	return false;
}

bool UABiasDatasetLibrary::PreloadImages(const FABiasTrialTable& Table, const FString& ImageDirectory,
	TMap<FString, UTexture2D*>& Textures, TArray<FABiasImportIssue>& Issues)
{
	Textures.Reset();
	Issues.Reset();
	int64 TotalBytes = 0;
	if (VisitImages(Table, ImageDirectory, Issues,
		[&](const FString& Path, const TArray<uint8>&, FImage& Image, FString& Error)
		{
			TotalBytes += static_cast<int64>(Image.SizeX) * Image.SizeY * sizeof(FColor);
			if (TotalBytes > MaxPreloadBytes)
			{
				Error = TEXT("Trial block textures exceed the 256 MiB preload budget.");
				return false;
			}
			UTexture2D* Texture = MakeTexture(Image, Path);
			if (!Texture)
			{
				Error = FString::Printf(TEXT("Unable to create runtime texture: %s"), *Path);
				return false;
			}
			Textures.Add(Path, Texture);
			return true;
		}))
	{
		return true;
	}
	Textures.Reset();
	return false;
}
