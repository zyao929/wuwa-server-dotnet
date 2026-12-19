namespace Wuwa.Unreal;

public static class NameMapReader
{
    public static List<NameEntryRecord> Read(UnrealArchiveReader reader, PackageSummaryRecord summary)
    {
        if (summary.NameCount == 0) return new List<NameEntryRecord>();
        reader.Seek(summary.NameOffset);
        var result = new List<NameEntryRecord>(summary.NameCount);
        for (var i = 0; i < summary.NameCount; i++)
        {
            var offset = reader.Position;
            var meta = reader.ReadFStringWithMeta();
            var hashes = summary.EffectiveUE4Version >= PackageSummaryReader.VerNameHashesSerialized;
            ushort nonCase = 0, casePres = 0;
            if (hashes)
            {
                nonCase = reader.ReadUInt16();
                casePres = reader.ReadUInt16();
            }
            if (meta.Value.Length == 0 && i != summary.NameCount - 1)
                throw new UnrealPackageException($"Empty NameMap entry at index {i}, offset {offset}");
            result.Add(new NameEntryRecord
            {
                Index = i,
                Name = meta.Value,
                RawLength = meta.RawLength,
                WasUtf16 = meta.WasUtf16,
                Offset = offset,
                HasHashes = hashes,
                NonCasePreservingHash = nonCase,
                CasePreservingHash = casePres,
            });
        }
        return result;
    }
}
