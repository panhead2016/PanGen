namespace PanGenMac.Core;

/// Engine resident-memory cap policy.
///
/// Real-Mac failure (1.0-beta.1, M5 16 GB, first generation): mlx-serve
/// refused to load Qwen — "needs ~12.43 GB, more than --max-resident-mem
/// 11.84 GB on its own". PanGen set MLXSERVE_LOWMEM=1 and left the cap
/// automatic; the low-memory automatic cap (11.84 GB on 16 GB) sits
/// BELOW the Qwen 4-bit pack's own estimated size, so no canvas size
/// could ever load. That was a PanGen configuration bug, present in
/// 2.0-beta.1 too. The cap is now always explicit, derived from RAM.
///
/// The cap is an admission limit across loaded models (PanGen keeps
/// --max-resident-models 1), not an allocation: raising it does not use
/// more memory, it stops the engine refusing a model that fits the
/// machine. Actual residency is the model plus LoRA plus activations,
/// with low-memory staging freeing the text encoder before denoise.
///
/// Sizing, worst-case units (engine "GB" read as GiB, flag "MB" read as
/// decimal MB — the interpretation least favourable to us):
///   Qwen pack estimate (engine-reported)  12.43 GiB
///   ausboss LoRA                           0.15 GiB
///   16 GB tier cap 14336MB = 14.34e9 B = 13.35 GiB worst case
///     (14 GiB if MB means MiB) — margin 0.77–1.42 GiB over
///     model+LoRA for activation/workspace accounting, leaving
///     2–2.65 GiB of the 16 GiB for macOS and PanGen itself.
///   Klein pack 4.62 GB on disk; at Qwen's estimate/disk ratio
///     (12.43/11.21 ≈ 1.11) ≈ 5.1 GiB estimated — under every tier
///     cap down to the 8 GB tier (6144MB), so Klein loads are not
///     bitten by the same bug. Qwen on an 8/12 GB Mac still cannot
///     fit and gets the plain load-refusal error, not a fake retry.
public static class EngineMemory
{
    /// Engine-reported Qwen 4-bit load estimate, GiB (real Mac log).
    public const double QwenEstimateGiB = 12.43;
    /// ausboss LoRA size, GiB.
    public const double LoraGiB = 159436576 / 1073741824.0;
    /// Klein estimated load size, GiB (disk × Qwen's estimate ratio).
    public const double KleinEstimateGiB = 4619704367 / 1073741824.0 * (12.43 / 11.21);

    /// Explicit --max-resident-mem value in MB for a RAM size in bytes.
    /// Unknown RAM (0) gets the 16 GB design-target profile rather than
    /// the automatic cap that refused Qwen.
    public static long CapMB(long ramBytes)
    {
        var ramGiB = ramBytes <= 0 ? 16.0 : ramBytes / 1073741824.0;
        // Tiers leave headroom for macOS + PanGen: 2 GiB on the small
        // machines PanGen targets, growing on larger ones where the
        // model is a smaller share and other apps matter more.
        var capGiB = ramGiB switch
        {
            <= 8.5 => 6,
            <= 12.5 => 10,
            <= 17 => 14,     // 16 GB design target: 14336MB
            <= 20 => 16,     // 18 GB
            <= 26 => 20,     // 24 GB
            <= 34 => 28,     // 32 GB
            <= 40 => 32,     // 36 GB
            <= 52 => 42,     // 48 GB
            <= 70 => 56,     // 64 GB
            <= 100 => 88,    // 96 GB
            _ => Math.Max(14, ramGiB - Math.Max(8, ramGiB / 8)),
        };
        return (long)Math.Round(capGiB * 1024);
    }

    public static string CapArgument(long ramBytes) => $"{CapMB(ramBytes)}MB";

    /// MLXSERVE_LOWMEM only where it belongs: the engine already enables
    /// low-memory media mode at 17 GiB or less; forcing it on a large
    /// Mac would stage/free needlessly. Unknown RAM keeps it on (the
    /// 16 GB target is the safe assumption).
    public static bool LowMemory(long ramBytes) =>
        ramBytes <= 0 || ramBytes <= 17L * 1024 * 1024 * 1024;
}
