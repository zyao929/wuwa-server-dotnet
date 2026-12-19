using System.Text.Json.Serialization;

namespace Wuwa.Unreal;

public enum ParseClassification
{
    A, // complete semantic parse + independent validation
    B, // package structure parsed; object semantics incomplete
    C, // partial structure parse only
    D, // magic/hash/non-empty only
    E  // failed
}

public sealed class FNameValue
{
    public int Index { get; set; }
    public int Number { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Display => Number == 0 ? Name : $"{Name}_{Number}";
    public override string ToString() => Display;
}

public sealed class CustomVersionRecord
{
    public string Guid { get; set; } = string.Empty;
    public int Version { get; set; }
}

public sealed class EngineVersionRecord
{
    public ushort Major { get; set; }
    public ushort Minor { get; set; }
    public ushort Patch { get; set; }
    public uint Changelist { get; set; }
    public string Branch { get; set; } = string.Empty;
    public string Display => $"{Major}.{Minor}.{Patch}.{Changelist}" + (string.IsNullOrEmpty(Branch) ? "" : $"+{Branch}");
}

public sealed class GenerationRecord
{
    public int ExportCount { get; set; }
    public int NameCount { get; set; }
    public int NetObjectCount { get; set; }
}

public sealed class CompressedChunkRecord
{
    public int UncompressedOffset { get; set; }
    public int UncompressedSize { get; set; }
    public int CompressedOffset { get; set; }
    public int CompressedSize { get; set; }
}

public sealed class PackageSummaryRecord
{
    public string SourceFile { get; set; } = string.Empty;
    public uint Magic { get; set; }
    public int LegacyFileVersion { get; set; }
    public int LegacyUE3Version { get; set; }
    public int FileVersionUE4 { get; set; }
    public int FileVersionLicenseeUE { get; set; }
    public int EffectiveUE4Version { get; set; }
    public int? FileVersionUE5 { get; set; }
    public int EffectiveLicenseeVersion { get; set; }
    public bool IsUnversioned { get; set; }
    public string VersionSource { get; set; } = string.Empty;
    public List<CustomVersionRecord> CustomVersions { get; set; } = new();
    public int TotalHeaderSize { get; set; }
    public string PackageName { get; set; } = string.Empty;
    public uint PackageFlags { get; set; }
    public bool IsFilterEditorOnly { get; set; }
    public int NameCount { get; set; }
    public int NameOffset { get; set; }
    public int GatherableTextDataCount { get; set; }
    public int GatherableTextDataOffset { get; set; }
    public int ExportCount { get; set; }
    public int ExportOffset { get; set; }
    public int ImportCount { get; set; }
    public int ImportOffset { get; set; }
    public int DependsOffset { get; set; }
    public int SoftPackageReferencesCount { get; set; }
    public int SoftPackageReferencesOffset { get; set; }
    public int SearchableNamesOffset { get; set; }
    public int ThumbnailTableOffset { get; set; }
    public string Guid { get; set; } = string.Empty;
    public string PersistentGuid { get; set; } = string.Empty;
    public int GenerationCount { get; set; }
    public List<GenerationRecord> Generations { get; set; } = new();
    public EngineVersionRecord? SavedByEngineVersion { get; set; }
    public EngineVersionRecord? CompatibleWithEngineVersion { get; set; }
    public uint CompressionFlags { get; set; }
    public int CompressedChunkCount { get; set; }
    public List<CompressedChunkRecord> CompressedChunks { get; set; } = new();
    public int PackageSource { get; set; }
    public int AdditionalPackagesToCookCount { get; set; }
    public List<string> AdditionalPackagesToCook { get; set; } = new();
    public int AssetRegistryDataOffset { get; set; }
    public long BulkDataStartOffset { get; set; }
    public int WorldTileInfoDataOffset { get; set; }
    public int ChunkIdsCount { get; set; }
    public List<int> ChunkIds { get; set; } = new();
    public int PreloadDependencyCount { get; set; }
    public int PreloadDependencyOffset { get; set; }
    public int SummaryEndOffset { get; set; }
    public int LocalizationIdPresent { get; set; }
    public string? LocalizationId { get; set; }
    public bool SummaryParsed { get; set; }
    public List<string> ValidationErrors { get; set; } = new();
}

public sealed class NameEntryRecord
{
    public int Index { get; set; }
    public string Name { get; set; } = string.Empty;
    public int RawLength { get; set; }
    public bool WasUtf16 { get; set; }
    public long Offset { get; set; }
    public bool HasHashes { get; set; }
    public ushort NonCasePreservingHash { get; set; }
    public ushort CasePreservingHash { get; set; }
}

public sealed class ImportRecord
{
    public int Index { get; set; }
    public FNameValue ClassPackage { get; set; } = new();
    public FNameValue ClassName { get; set; } = new();
    public int OuterIndex { get; set; }
    public FNameValue ObjectName { get; set; } = new();
    public FNameValue? PackageName { get; set; }
    public string PackageNameStatus { get; set; } = "not-serialized(filter-editor-only)";
    public string? ReferenceError { get; set; }
    public string ClassPackageText => ClassPackage.Display;
    public string ClassNameText => ClassName.Display;
    public string ObjectNameText => ObjectName.Display;
}

public sealed class ExportRecord
{
    public int Index { get; set; }
    public int ClassIndex { get; set; }
    public int SuperIndex { get; set; }
    public int TemplateIndex { get; set; }
    public int OuterIndex { get; set; }
    public FNameValue ObjectName { get; set; } = new();
    public uint ObjectFlags { get; set; }
    public long SerialSize { get; set; }
    public long SerialOffset { get; set; }
    public bool ForcedExport { get; set; }
    public bool NotForClient { get; set; }
    public bool NotForServer { get; set; }
    public string PackageGuid { get; set; } = string.Empty;
    public uint PackageFlags { get; set; }
    public bool NotAlwaysLoadedForEditorGame { get; set; }
    public bool IsAsset { get; set; }
    public int FirstExportDependency { get; set; }
    public int SerializationBeforeSerializationDependencies { get; set; }
    public int CreateBeforeSerializationDependencies { get; set; }
    public int SerializationBeforeCreateDependencies { get; set; }
    public int CreateBeforeCreateDependencies { get; set; }
    public int ExportFlags { get; set; }
    public string ClassName { get; set; } = string.Empty;
    public string OuterName { get; set; } = string.Empty;
    public string SerialFile { get; set; } = string.Empty;
    public long SerialFileOffset { get; set; } = -1;
    public string? ReferenceError { get; set; }
    public string? SerialRangeError { get; set; }
    public string? ParsedClassKind { get; set; }
}

public sealed class PropertyRecord
{
    public string OwnerExport { get; set; } = string.Empty;
    public int PropertyIndex { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public int Size { get; set; }
    public int ArrayIndex { get; set; }
    public string? StructName { get; set; }
    public string? EnumName { get; set; }
    public string? InnerType { get; set; }
    public string? ValueType { get; set; }
    public bool HasPropertyGuid { get; set; }
    public string? PropertyGuid { get; set; }
    public long TagOffset { get; set; }
    public long TagOffsetInFile { get; set; }
    public long ValueOffset { get; set; }
    public long ValueOffsetInFile { get; set; }
    public string Status { get; set; } = "Parsed";
    public string? Error { get; set; }
    public string ValueSummary { get; set; } = string.Empty;
    public object? Value { get; set; }
    public string RawSha256 { get; set; } = string.Empty;
    public string RawHexPrefix { get; set; } = string.Empty;
}

public sealed class BulkDataRecord
{
    public string Owner { get; set; } = string.Empty;
    public uint Flags { get; set; }
    public string FlagsText { get; set; } = string.Empty;
    public int ElementCount { get; set; }
    public long SizeOnDisk { get; set; }
    public long HeaderOffsetInFile { get; set; }
    public long OffsetInFileField { get; set; }
    public long EffectiveOffset { get; set; }
    public bool IsInline { get; set; }
    public string DataFile { get; set; } = string.Empty;
    public long DataFileOffset { get; set; } = -1;
    public int DataLength { get; set; }
    public string DataSha256 { get; set; } = string.Empty;
    public string Status { get; set; } = "Parsed";
    public string? Error { get; set; }
    [JsonIgnore] public byte[]? Data { get; set; }
}

public sealed class TextureMipRecord
{
    public int MipIndex { get; set; }
    public int SizeX { get; set; }
    public int SizeY { get; set; }
    public int SizeZ { get; set; }
    public bool CookedFlag { get; set; }
    public BulkDataRecord? BulkData { get; set; }
}

public sealed class TexturePlatformDataRecord
{
    public int SizeX { get; set; }
    public int SizeY { get; set; }
    public uint PackedData { get; set; }
    public string PixelFormat { get; set; } = string.Empty;
    public bool HasOptData { get; set; }
    public uint ExtData { get; set; }
    public uint NumMipsInTail { get; set; }
    public bool HasCpuCopy { get; set; }
    public int FirstMipToSerialize { get; set; }
    public int MipCount { get; set; }
    public List<TextureMipRecord> Mips { get; set; } = new();
    public bool IsVirtual { get; set; }
    public string? Error { get; set; }
}

public sealed class Texture2DRecord
{
    public string PixelFormat { get; set; } = string.Empty;
    public int Width { get; set; }
    public int Height { get; set; }
    public int MipCount { get; set; }
    public bool IsVirtual { get; set; }
    public List<TexturePlatformDataRecord> PlatformData { get; set; } = new();
    public BulkDataRecord? SourceArt { get; set; }
    public string DecodeStatus { get; set; } = "NotRun";
    public string? DecodeError { get; set; }
    public string DecodedImagePath { get; set; } = string.Empty;
    public string DecodedPngSha256 { get; set; } = string.Empty;
    public int DecodedWidth { get; set; }
    public int DecodedHeight { get; set; }
    public string DecodedRgbaSha256 { get; set; } = string.Empty;
    public string PngValidationStatus { get; set; } = "NotRun";
    public string? PngValidationError { get; set; }
}

public sealed class ExportParseResult
{
    public int ExportIndex { get; set; }
    public string ObjectName { get; set; } = string.Empty;
    public string ClassName { get; set; } = string.Empty;
    public string Status { get; set; } = "NotRun";
    public string? Error { get; set; }
    public string? NativeStatus { get; set; }
    public List<PropertyRecord> Properties { get; set; } = new();
    public int ParsedPropertyCount { get; set; }
    public int PartialPropertyCount { get; set; }
    public int UnknownPropertyCount { get; set; }
    public int FailedPropertyCount { get; set; }
    public bool UnknownTypeStopped { get; set; }
    public bool HasObjectGuid { get; set; }
    public string ObjectGuid { get; set; } = string.Empty;
    public int DataSize { get; set; }
    public int ConsumedSize { get; set; }
    public string TrailingSha256 { get; set; } = string.Empty;
    public int TrailingSize { get; set; }
    public byte StripGlobalFlags { get; set; }
    public byte StripClassFlags { get; set; }
    public bool Cooked { get; set; }
    public bool SerializeMipData { get; set; }
    public Texture2DRecord? Texture2D { get; set; }
    public List<BulkDataRecord> BulkData { get; set; } = new();
}

public sealed class PackageParseResult
{
    public string ParserVersion { get; set; } = UnrealPackageReader.Version;
    public string UassetPath { get; set; } = string.Empty;
    public string? UexpPath { get; set; }
    public string? UbulkPath { get; set; }
    public long FileSize { get; set; }
    public string Sha256 { get; set; } = string.Empty;
    public long UexpSize { get; set; }
    public string? UexpSha256 { get; set; }
    public PackageSummaryRecord? Summary { get; set; }
    public string SummaryStatus { get; set; } = "NotRun";
    public List<NameEntryRecord> NameMap { get; set; } = new();
    public string NameMapStatus { get; set; } = "NotRun";
    public List<ImportRecord> ImportMap { get; set; } = new();
    public string ImportMapStatus { get; set; } = "NotRun";
    public List<ExportRecord> ExportMap { get; set; } = new();
    public string ExportMapStatus { get; set; } = "NotRun";
    public List<ExportParseResult> Exports { get; set; } = new();
    public List<BulkDataRecord> AllBulkData { get; set; } = new();
    public Dictionary<string, int> UObjectTypeDistribution { get; set; } = new();
    public int PropertiesParsed { get; set; }
    public int PropertiesPartial { get; set; }
    public int PropertiesUnknown { get; set; }
    public int PropertiesFailed { get; set; }
    public string BulkDataStatus { get; set; } = "NotRun";
    public string Texture2DDecodeStatus { get; set; } = "NotRun";
    public string FailureReason { get; set; } = string.Empty;
    public ParseClassification Classification { get; set; } = ParseClassification.E;
    public List<string> Errors { get; set; } = new();
    public string VersionEvidence { get; set; } = string.Empty;
    public Dictionary<string, object?> Validation { get; set; } = new();
}
