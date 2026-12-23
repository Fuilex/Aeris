using Aeris.Core.Models;

namespace Aeris.Core.Services;

public sealed record CaseAnimationSequenceSet(
    string OpenDirectory,
    int OpenFrameCount,
    string? RevealDirectory,
    int RevealFrameCount,
    bool IsExactModelMatch)
{
    public bool HasReveal => !string.IsNullOrEmpty(RevealDirectory) && RevealFrameCount > 0;

    public string GetOpenFramePath(int index) =>
        Path.Combine(OpenDirectory, $"{Math.Clamp(index, 0, Math.Max(0, OpenFrameCount - 1)):D3}.png");

    public string? GetRevealFramePath(int index) =>
        HasReveal
            ? Path.Combine(RevealDirectory!, $"{Math.Clamp(index, 0, Math.Max(0, RevealFrameCount - 1)):D3}.png")
            : null;
}

/// <summary>
/// Resolves local or licensed PNG frame sequences (Open/000..379, Reveal/000..125)
/// by device model, color, and explicit/local preview directories.
/// Never performs network access; falls back cleanly to null when frames are absent
/// or when a known non-Pro model has no dedicated sequence.
/// </summary>
public static class CaseAnimationResolver
{
    public const int DefaultOpenStaticFrame = 77;
    public const int DefaultOpenLastFrame = 379;
    public const int DefaultRevealTitleFrame = 41;
    public const int DefaultRevealLastFrame = 125;

    public static bool IsAirPodsProFamily(AirPodsModel model) => model is
        AirPodsModel.AirPodsPro1 or
        AirPodsModel.AirPodsPro2 or
        AirPodsModel.AirPodsPro2UsbC or
        AirPodsModel.AirPodsPro3;

    /// <summary>
    /// Builds the ordered list of candidate root directories to inspect for frame sequences.
    /// </summary>
    public static IReadOnlyList<string> BuildDefaultSearchRoots(
        string? explicitFramesDir = null,
        string? envFramesDir = null,
        string? localAppDataRoot = null,
        string? appBaseDirectory = null)
    {
        var roots = new List<string>(8);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                string full = Path.GetFullPath(path.Trim().Trim('"'));
                if (seen.Add(full))
                    roots.Add(full);
            }
            catch { }
        }

        Add(explicitFramesDir);
        Add(envFramesDir ?? Environment.GetEnvironmentVariable("AERIS_FRAMES_DIR"));

        string localRoot = localAppDataRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Aeris");
        Add(Path.Combine(localRoot, "CustomAssets", "CaseAnimation"));
        Add(Path.Combine(localRoot, "CaseAnimation"));

        string baseDir = appBaseDirectory ?? AppContext.BaseDirectory;
        Add(Path.Combine(baseDir, "Assets", "CaseAnimation"));
        Add(Path.Combine(baseDir, "Frames"));

        // Walk up parent directories for local dev/preview workspace frames (ignored if absent on end-user machines)
        string? probe = baseDir;
        for (int depth = 0; depth < 6 && !string.IsNullOrEmpty(probe); depth++)
        {
            string localAssets = Path.Combine(probe, "local-assets", "CaseAnimation");
            if (Directory.Exists(localAssets))
            {
                Add(localAssets);
                break;
            }
            probe = Directory.GetParent(probe)?.FullName;
        }

        return roots;
    }

    /// <summary>
    /// Resolves a frame sequence for the given device state.
    /// - Known models first search model+color and model-specific folders (for licensed/custom drop-in replacements).
    /// - All AirPods Pro generations (Pro 1, Pro 2 Lightning/USB-C, Pro 3) and unknown devices can use the shared Pro sequence.
    /// - Known non-Pro models (AirPods 1–5, AirPods Max) only animate when a matching model folder exists; otherwise returns null
    ///   so callers show that model's real hero.png via DeviceAssetManager.
    /// </summary>
    public static CaseAnimationSequenceSet? TryResolve(
        AirPodsModel model,
        AirPodsColor color,
        bool isDeviceKnown,
        IEnumerable<string> searchRoots,
        bool requireReveal = false)
    {
        bool allowSharedProSet = !isDeviceKnown || model == AirPodsModel.Unknown || IsAirPodsProFamily(model);
        var info = AirPodsModelCatalog.GetInfo(model);
        string colorKey = AirPodsModelCatalog.GetColorAssetKey(color);

        foreach (string root in searchRoots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                continue;

            // 1. Exact model + color / exact model folder (works for ALL models including Max colors & future custom renders)
            if (isDeviceKnown && model != AirPodsModel.Unknown)
            {
                var exactCandidates = new[]
                {
                    Path.Combine(root, $"{info.AssetFolder}-{colorKey}"),
                    Path.Combine(root, "Frames", $"{info.AssetFolder}-{colorKey}"),
                    Path.Combine(root, info.AssetFolder),
                    Path.Combine(root, "Frames", info.AssetFolder)
                };

                foreach (string candidate in exactCandidates)
                {
                    var found = TryInspectSequenceDirectory(candidate, requireReveal, isExactModelMatch: true);
                    if (found is not null)
                        return found;
                }
            }

            // 2. Shared AirPods Pro sequence (used for all AirPods Pro generations and pre-detection onboarding)
            if (allowSharedProSet)
            {
                var sharedCandidates = new[]
                {
                    Path.Combine(root, "AirPodsPro"),
                    Path.Combine(root, "Frames", "AirPodsPro"),
                    Path.Combine(root, "Frames"),
                    root
                };

                foreach (string candidate in sharedCandidates)
                {
                    var found = TryInspectSequenceDirectory(candidate, requireReveal, isExactModelMatch: isDeviceKnown && IsAirPodsProFamily(model));
                    if (found is not null)
                        return found;
                }
            }
        }

        return null;
    }

    private static CaseAnimationSequenceSet? TryInspectSequenceDirectory(
        string containerDir,
        bool requireReveal,
        bool isExactModelMatch)
    {
        if (!Directory.Exists(containerDir))
            return null;

        string openDir = Path.Combine(containerDir, "Open");
        int openCount = CountContiguousFrames(openDir);
        if (openCount <= 0)
            return null;

        string revealDir = Path.Combine(containerDir, "Reveal");
        int revealCount = CountContiguousFrames(revealDir);
        if (requireReveal && revealCount <= 0)
            return null;

        return new CaseAnimationSequenceSet(
            openDir,
            openCount,
            revealCount > 0 ? revealDir : null,
            revealCount,
            isExactModelMatch);
    }

    private static int CountContiguousFrames(string dir)
    {
        if (!Directory.Exists(dir))
            return 0;

        if (!File.Exists(Path.Combine(dir, "000.png")))
            return 0;

        // Fast binary probe for highest valid contiguous index (avoids scanning thousands of files)
        int lo = 0;
        int hi = 1;
        while (hi < 4096 && File.Exists(Path.Combine(dir, $"{hi:D3}.png")))
        {
            lo = hi;
            hi *= 2;
        }

        int left = lo;
        int right = Math.Min(hi, 4095);
        while (left < right)
        {
            int mid = left + (right - left + 1) / 2;
            if (File.Exists(Path.Combine(dir, $"{mid:D3}.png")))
                left = mid;
            else
                right = mid - 1;
        }

        return left + 1;
    }
}
