namespace Wuwa.Unreal;

public static class ExportMapReader
{
    public static List<ExportRecord> Read(UnrealArchiveReader reader, PackageSummaryRecord summary, IReadOnlyList<NameEntryRecord> names)
    {
        if (summary.ExportCount == 0) return new List<ExportRecord>();
        reader.Seek(summary.ExportOffset);
        var list = new List<ExportRecord>(summary.ExportCount);
        for (var i = 0; i < summary.ExportCount; i++)
        {
            var e = new ExportRecord
            {
                Index = i,
                ClassIndex = reader.ReadInt32(),
                SuperIndex = reader.ReadInt32(),
                TemplateIndex = summary.EffectiveUE4Version >= PackageSummaryReader.VerTemplateIndexInCookedExports ? reader.ReadInt32() : 0,
                OuterIndex = reader.ReadInt32(),
                ObjectName = reader.ReadFName(names),
                ObjectFlags = reader.ReadUInt32(),
            };
            if (summary.EffectiveUE4Version >= PackageSummaryReader.Ver64BitExportMapSerialSizes)
            {
                e.SerialSize = reader.ReadInt64();
                e.SerialOffset = reader.ReadInt64();
            }
            else
            {
                e.SerialSize = reader.ReadInt32();
                e.SerialOffset = reader.ReadInt32();
            }
            // UE4 FArchive serializes bool fields as uint32 (verified against the 4.26.2 packages).
            e.ForcedExport = reader.ReadBool32();
            e.NotForClient = reader.ReadBool32();
            e.NotForServer = reader.ReadBool32();
            e.PackageGuid = reader.ReadGuidHex();
            e.PackageFlags = reader.ReadUInt32();
            if (summary.EffectiveUE4Version >= PackageSummaryReader.VerLoadForEditorGame)
                e.NotAlwaysLoadedForEditorGame = reader.ReadBool32();
            if (summary.EffectiveUE4Version >= PackageSummaryReader.VerCookedAssetsInEditorSupport)
                e.IsAsset = reader.ReadBool32();
            if (summary.EffectiveUE4Version >= PackageSummaryReader.VerPreloadDependenciesInCookedExports)
            {
                e.FirstExportDependency = reader.ReadInt32();
                e.SerializationBeforeSerializationDependencies = reader.ReadInt32();
                e.CreateBeforeSerializationDependencies = reader.ReadInt32();
                e.SerializationBeforeCreateDependencies = reader.ReadInt32();
                e.CreateBeforeCreateDependencies = reader.ReadInt32();
            }
            if (e.SerialSize < 0) throw new UnrealPackageException($"Export[{i}] has negative SerialSize {e.SerialSize}");
            if (e.SerialOffset < 0) throw new UnrealPackageException($"Export[{i}] has negative SerialOffset {e.SerialOffset}");
            list.Add(e);
        }
        return list;
    }
}
