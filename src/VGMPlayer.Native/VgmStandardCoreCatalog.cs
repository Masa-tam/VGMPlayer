namespace VGMPlayer.Native;

/// <summary>
/// Thread-safe cached catalog of built-in standard cores reported by the loaded vgmplay.dll.
/// </summary>
public static class VgmStandardCoreCatalog
{
    private static readonly object Sync = new();
    private static IReadOnlyList<VgmCoreInfo>? _cores;

    public static IReadOnlyList<VgmCoreInfo> GetStandardCores()
    {
        lock (Sync)
        {
            if (_cores is not null)
                return _cores;

            using var player = new VgmPlayerHandle();
            player.AddStandard();
            _cores = player.GetCores().ToList();
            return _cores;
        }
    }

    public static VgmCoreInfo? ResolveEffectiveCore(
        uint chipId,
        uint variant,
        uint instance,
        IReadOnlyDictionary<VgmChipKey, string>? coreChoices)
    {
        var cores = GetStandardCores();

        string? explicitId = null;
        if (coreChoices is not null && coreChoices.Count > 0)
        {
            if (coreChoices.TryGetValue(new VgmChipKey(chipId, instance), out var instChoice) &&
                !string.IsNullOrWhiteSpace(instChoice))
            {
                explicitId = instChoice;
            }
            else if (coreChoices.TryGetValue(new VgmChipKey(chipId, VgmConstants.AllInstances), out var chipChoice) &&
                     !string.IsNullOrWhiteSpace(chipChoice))
            {
                explicitId = chipChoice;
            }
        }

        if (!string.IsNullOrWhiteSpace(explicitId))
        {
            var exact = cores.FirstOrDefault(c =>
                c.Chip == chipId && c.Variant == variant &&
                string.Equals(c.Id, explicitId, StringComparison.Ordinal));
            if (exact is not null)
                return exact;

            var byChip = cores.FirstOrDefault(c =>
                c.Chip == chipId &&
                string.Equals(c.Id, explicitId, StringComparison.Ordinal));
            if (byChip is not null)
                return byChip;
        }

        return cores.FirstOrDefault(c => c.Chip == chipId && c.Variant == variant)
               ?? cores.FirstOrDefault(c => c.Chip == chipId);
    }
}
