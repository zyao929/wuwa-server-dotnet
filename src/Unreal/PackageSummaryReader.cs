namespace Wuwa.Unreal;

public sealed class UnrealParseOptions
{
    public int DefaultUE4Version { get; set; } = 522;
    public bool WuwaProfile { get; set; } = true;
    public string? OutputImageDirectory { get; set; }
    public bool DecodeTextures { get; set; } = true;
}

public static class PackageSummaryReader
{
    // EUnrealEngineObjectUE4Version values used by the UE 4.26.2 loader (see ObjectVersion).
    public const int VerNameHashesSerialized = 504;
    public const int VerPreloadDependenciesInCookedExports = 507;
    public const int VerTemplateIndexInCookedExports = 508;
    public const int VerAddedSearchableNames = 510;
    public const int Ver64BitExportMapSerialSizes = 511;
    public const int VerAddedPackageSummaryLocalizationId = 516;
    public const int VerAddedPackageOwner = 518;
    public const int VerNonOuterPackageImport = 520;
    public const int VerPropertyGuidInPropertyTag = 503;
    public const int VerSerializeTextInPackages = 459;
    public const int VerLoadForEditorGame = 365;
    public const int VerCookedAssetsInEditorSupport = 485;
    public const int VerAddStringAssetReferencesMap = 384;
    public const int VerFolderAdded = 269;
    public const int VerMovedExportImportMapsAddedTotalHeaderSize = 214;
    public const int VerE64BitExportMapSerialSizes = 511;
    public const int Ue426AutomaticVersion = 522;
    public const uint PkgFilterEditorOnly = 0x80000000u;
    public const uint PkgUnversionedProperties = 0x00002000u;

    public static PackageSummaryRecord Read(UnrealArchiveReader reader, UnrealParseOptions options, string sourceFile)
    {
        var s = new PackageSummaryRecord { SourceFile = sourceFile };
        s.Magic = reader.ReadUInt32();
        if (s.Magic != UnrealArchiveReader.PackageFileTag)
            throw new UnrealPackageException($"Invalid package magic 0x{s.Magic:X8}; expected 0x{UnrealArchiveReader.PackageFileTag:X8}");
        s.LegacyFileVersion = reader.ReadInt32();
        if (s.LegacyFileVersion > 0)
            throw new UnrealPackageException($"Unsupported legacy file version {s.LegacyFileVersion}; expected negative modern UE4/UE5 version");
        if (s.LegacyFileVersion != -4)
            s.LegacyUE3Version = reader.ReadInt32();
        if (s.LegacyFileVersion <= -2)
            s.FileVersionUE4 = reader.ReadInt32();
        if (s.LegacyFileVersion <= -5)
            s.FileVersionLicenseeUE = reader.ReadInt32();
        if (s.LegacyFileVersion <= -8)
            s.FileVersionUE5 = reader.ReadInt32();
        if (s.LegacyFileVersion <= -6)
        {
            var count = reader.ReadInt32();
            if (count < 0 || count > 1_000_000)
                throw new UnrealPackageException($"Invalid CustomVersions count {count}");
            for (var i = 0; i < count; i++)
                s.CustomVersions.Add(new CustomVersionRecord { Guid = reader.ReadGuidHex(), Version = reader.ReadInt32() });
        }

        s.IsUnversioned = s.FileVersionUE4 == 0 && (s.FileVersionUE5 is null or 0) && s.FileVersionLicenseeUE == 0;
        if (s.IsUnversioned)
        {
            s.EffectiveUE4Version = options.DefaultUE4Version;
            s.EffectiveLicenseeVersion = 0;
            s.VersionSource = $"summary unversioned (LegacyFileVersion={s.LegacyFileVersion}, UE4=0, Licensee=0, CustomVersions=0); WuWa effective UE4 version {options.DefaultUE4Version} from UE4.26.2 client evidence";
        }
        else
        {
            if (s.FileVersionUE5 is > 0)
                throw new UnrealPackageException($"Unsupported UE5 package version {s.FileVersionUE5}");
            s.EffectiveUE4Version = s.FileVersionUE4;
            s.EffectiveLicenseeVersion = s.FileVersionLicenseeUE;
            s.VersionSource = $"package summary versioned (UE4={s.FileVersionUE4}, Licensee={s.FileVersionLicenseeUE})";
        }
        if (s.EffectiveUE4Version < VerMovedExportImportMapsAddedTotalHeaderSize || s.EffectiveUE4Version > Ue426AutomaticVersion)
            throw new UnrealPackageException($"Unsupported/out-of-range effective UE4 package version {s.EffectiveUE4Version}");

        s.TotalHeaderSize = reader.ReadInt32();
        s.PackageName = reader.ReadFString();
        s.PackageFlags = reader.ReadUInt32();
        s.IsFilterEditorOnly = (s.PackageFlags & PkgFilterEditorOnly) != 0;

        s.NameCount = reader.ReadInt32();
        s.NameOffset = reader.ReadInt32();
        if (s.IsFilterEditorOnly == false && s.EffectiveUE4Version >= VerAddedPackageSummaryLocalizationId)
        {
            s.LocalizationIdPresent = 1;
            s.LocalizationId = reader.ReadFString();
        }
        if (s.EffectiveUE4Version >= VerSerializeTextInPackages)
        {
            s.GatherableTextDataCount = reader.ReadInt32();
            s.GatherableTextDataOffset = reader.ReadInt32();
        }
        s.ExportCount = reader.ReadInt32();
        s.ExportOffset = reader.ReadInt32();
        s.ImportCount = reader.ReadInt32();
        s.ImportOffset = reader.ReadInt32();
        s.DependsOffset = reader.ReadInt32();
        if (s.EffectiveUE4Version >= VerAddStringAssetReferencesMap)
        {
            s.SoftPackageReferencesCount = reader.ReadInt32();
            s.SoftPackageReferencesOffset = reader.ReadInt32();
        }
        if (s.EffectiveUE4Version >= VerAddedSearchableNames)
            s.SearchableNamesOffset = reader.ReadInt32();
        s.ThumbnailTableOffset = reader.ReadInt32();
        s.Guid = reader.ReadGuidHex();
        if (!s.IsFilterEditorOnly && s.EffectiveUE4Version >= VerAddedPackageOwner)
            s.PersistentGuid = reader.ReadGuidHex();

        s.GenerationCount = reader.ReadInt32();
        if (s.GenerationCount < 0 || s.GenerationCount > 1_000_000)
            throw new UnrealPackageException($"Invalid Generations count {s.GenerationCount}");
        for (var i = 0; i < s.GenerationCount; i++)
            s.Generations.Add(new GenerationRecord { ExportCount = reader.ReadInt32(), NameCount = reader.ReadInt32() });

        s.SavedByEngineVersion = ReadEngineVersion(reader);
        s.CompatibleWithEngineVersion = ReadEngineVersion(reader);
        s.CompressionFlags = reader.ReadUInt32();
        s.CompressedChunkCount = reader.ReadInt32();
        if (s.CompressedChunkCount < 0 || s.CompressedChunkCount > 10_000_000)
            throw new UnrealPackageException($"Invalid CompressedChunks count {s.CompressedChunkCount}");
        for (var i = 0; i < s.CompressedChunkCount; i++)
        {
            s.CompressedChunks.Add(new CompressedChunkRecord
            {
                UncompressedOffset = reader.ReadInt32(),
                UncompressedSize = reader.ReadInt32(),
                CompressedOffset = reader.ReadInt32(),
                CompressedSize = reader.ReadInt32(),
            });
        }
        s.PackageSource = reader.ReadInt32();
        s.AdditionalPackagesToCookCount = reader.ReadInt32();
        if (s.AdditionalPackagesToCookCount < 0 || s.AdditionalPackagesToCookCount > 1_000_000)
            throw new UnrealPackageException($"Invalid AdditionalPackagesToCook count {s.AdditionalPackagesToCookCount}");
        for (var i = 0; i < s.AdditionalPackagesToCookCount; i++)
            s.AdditionalPackagesToCook.Add(reader.ReadFString());

        if (s.LegacyFileVersion > -7)
        {
            // UE4.26 (LegacyFileVersion == -7) removes TextureAllocations from the summary.
            var count = reader.ReadInt32();
            if (count != 0)
                throw new UnrealPackageException($"Unsupported non-empty TextureAllocations count={count} for LegacyFileVersion={s.LegacyFileVersion}");
        }
        s.AssetRegistryDataOffset = reader.ReadInt32();
        s.BulkDataStartOffset = reader.ReadInt64();
        s.WorldTileInfoDataOffset = reader.ReadInt32();
        s.ChunkIdsCount = reader.ReadInt32();
        if (s.ChunkIdsCount < 0 || s.ChunkIdsCount > 10_000_000)
            throw new UnrealPackageException($"Invalid ChunkIds count {s.ChunkIdsCount}");
        for (var i = 0; i < s.ChunkIdsCount; i++)
            s.ChunkIds.Add(reader.ReadInt32());
        s.PreloadDependencyCount = reader.ReadInt32();
        s.PreloadDependencyOffset = reader.ReadInt32();

        if (s.FileVersionUE5 is > 0)
            throw new UnrealPackageException("UE5 package summary tail (NamesReferencedFromExportDataCount/PayloadTocOffset/DataResourceOffset) is not enabled in this UE4.26 parser");

        s.SummaryEndOffset = (int)reader.Position;
        Validate(s, reader.Length);
        s.SummaryParsed = true;
        return s;
    }

    private static EngineVersionRecord ReadEngineVersion(UnrealArchiveReader reader) => new()
    {
        Major = reader.ReadUInt16(),
        Minor = reader.ReadUInt16(),
        Patch = reader.ReadUInt16(),
        Changelist = reader.ReadUInt32(),
        Branch = reader.ReadFString(),
    };

    private static void Validate(PackageSummaryRecord s, long fileLength)
    {
        void Err(string m) { s.ValidationErrors.Add(m); }
        if (s.TotalHeaderSize < s.SummaryEndOffset) Err($"TotalHeaderSize {s.TotalHeaderSize} < summary end {s.SummaryEndOffset}");
        if (s.TotalHeaderSize > fileLength) Err($"TotalHeaderSize {s.TotalHeaderSize} > uasset length {fileLength}");
        if (s.NameCount < 0 || s.NameCount > 10_000_000) Err($"invalid NameCount {s.NameCount}");
        if (s.NameOffset < 0 || s.NameOffset > fileLength) Err($"NameOffset {s.NameOffset} outside uasset 0..{fileLength}");
        if (s.NameCount > 0 && s.NameOffset < s.SummaryEndOffset) Err($"NameOffset {s.NameOffset} overlaps summary end {s.SummaryEndOffset}");
        if (s.ImportCount < 0 || s.ImportCount > 10_000_000) Err($"invalid ImportCount {s.ImportCount}");
        if (s.ImportOffset < 0 || s.ImportOffset > fileLength) Err($"ImportOffset {s.ImportOffset} outside uasset 0..{fileLength}");
        if (s.ExportCount < 0 || s.ExportCount > 10_000_000) Err($"invalid ExportCount {s.ExportCount}");
        if (s.ExportOffset < 0 || s.ExportOffset > fileLength) Err($"ExportOffset {s.ExportOffset} outside uasset 0..{fileLength}");
        if (s.ImportCount > 0 && s.ImportOffset < s.SummaryEndOffset) Err($"ImportOffset {s.ImportOffset} overlaps summary end {s.SummaryEndOffset}");
        if (s.ExportCount > 0 && s.ExportOffset < s.SummaryEndOffset) Err($"ExportOffset {s.ExportOffset} overlaps summary end {s.SummaryEndOffset}");
        if (s.DependsOffset < 0 || s.DependsOffset > fileLength) Err($"DependsOffset {s.DependsOffset} outside uasset 0..{fileLength}");
        if (s.SoftPackageReferencesOffset < 0 || s.SoftPackageReferencesOffset > fileLength) Err($"SoftPackageReferencesOffset {s.SoftPackageReferencesOffset} outside uasset");
        if (s.SearchableNamesOffset < 0 || s.SearchableNamesOffset > fileLength) Err($"SearchableNamesOffset {s.SearchableNamesOffset} outside uasset");
        if (s.ThumbnailTableOffset < 0 || s.ThumbnailTableOffset > fileLength) Err($"ThumbnailTableOffset {s.ThumbnailTableOffset} outside uasset");
        if (s.AssetRegistryDataOffset < 0 || s.AssetRegistryDataOffset > fileLength) Err($"AssetRegistryDataOffset {s.AssetRegistryDataOffset} outside uasset");
        if (s.WorldTileInfoDataOffset < 0 || s.WorldTileInfoDataOffset > fileLength) Err($"WorldTileInfoDataOffset {s.WorldTileInfoDataOffset} outside uasset");
        if (s.BulkDataStartOffset < 0) Err($"BulkDataStartOffset {s.BulkDataStartOffset} is negative");
        if (s.ValidationErrors.Count > 0)
            throw new UnrealPackageException("Summary validation failed: " + string.Join("; ", s.ValidationErrors));
    }
}
