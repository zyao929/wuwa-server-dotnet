namespace Wuwa.Unreal;

public static class ImportMapReader
{
    public static List<ImportRecord> Read(UnrealArchiveReader reader, PackageSummaryRecord summary, IReadOnlyList<NameEntryRecord> names)
    {
        if (summary.ImportCount == 0) return new List<ImportRecord>();
        reader.Seek(summary.ImportOffset);
        var list = new List<ImportRecord>(summary.ImportCount);
        for (var i = 0; i < summary.ImportCount; i++)
        {
            var r = new ImportRecord
            {
                Index = i,
                ClassPackage = reader.ReadFName(names),
                ClassName = reader.ReadFName(names),
                OuterIndex = reader.ReadInt32(),
                ObjectName = reader.ReadFName(names),
            };
            if (summary.EffectiveUE4Version >= PackageSummaryReader.VerNonOuterPackageImport &&
                !summary.IsFilterEditorOnly)
            {
                r.PackageName = reader.ReadFName(names);
                r.PackageNameStatus = "serialized";
            }
            list.Add(r);
        }
        return list;
    }
}
