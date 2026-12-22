using Aeris.Core.Models;
using Aeris.Core.Services;
using Xunit;

namespace Aeris.Core.Tests;

public sealed class CaseAnimationResolverTests : IDisposable
{
    private readonly string _tempRoot;

    public CaseAnimationResolverTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"AerisCaseAnimTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    private static void SeedSequence(string containerDir, int openCount, int revealCount)
    {
        string openDir = Path.Combine(containerDir, "Open");
        Directory.CreateDirectory(openDir);
        for (int i = 0; i < openCount; i++)
            File.WriteAllBytes(Path.Combine(openDir, $"{i:D3}.png"), [0x89, 0x50, 0x4E, 0x47]);

        if (revealCount > 0)
        {
            string revealDir = Path.Combine(containerDir, "Reveal");
            Directory.CreateDirectory(revealDir);
            for (int i = 0; i < revealCount; i++)
                File.WriteAllBytes(Path.Combine(revealDir, $"{i:D3}.png"), [0x89, 0x50, 0x4E, 0x47]);
        }
    }

    [Theory]
    [InlineData(AirPodsModel.AirPodsPro1)]
    [InlineData(AirPodsModel.AirPodsPro2)]
    [InlineData(AirPodsModel.AirPodsPro2UsbC)]
    [InlineData(AirPodsModel.AirPodsPro3)]
    public void TryResolve_AllAirPodsProGenerations_UseSharedProSequence(AirPodsModel proModel)
    {
        string framesRoot = Path.Combine(_tempRoot, "Frames");
        SeedSequence(framesRoot, openCount: 10, revealCount: 6);

        var seq = CaseAnimationResolver.TryResolve(proModel, AirPodsColor.White, isDeviceKnown: true, [_tempRoot]);

        Assert.NotNull(seq);
        Assert.Equal(10, seq!.OpenFrameCount);
        Assert.Equal(6, seq.RevealFrameCount);
        Assert.True(seq.HasReveal);
        Assert.True(seq.IsExactModelMatch);
    }

    [Fact]
    public void TryResolve_UnknownDevice_UsesLocalPrototypeSequence()
    {
        string framesRoot = Path.Combine(_tempRoot, "Frames");
        SeedSequence(framesRoot, openCount: 8, revealCount: 4);

        var seq = CaseAnimationResolver.TryResolve(AirPodsModel.Unknown, AirPodsColor.White, isDeviceKnown: false, [_tempRoot]);

        Assert.NotNull(seq);
        Assert.Equal(8, seq!.OpenFrameCount);
        Assert.Equal(4, seq.RevealFrameCount);
        Assert.False(seq.IsExactModelMatch);
    }

    [Theory]
    [InlineData(AirPodsModel.AirPods1)]
    [InlineData(AirPodsModel.AirPods3)]
    [InlineData(AirPodsModel.AirPods4)]
    [InlineData(AirPodsModel.AirPods4Anc)]
    [InlineData(AirPodsModel.AirPodsMax)]
    [InlineData(AirPodsModel.AirPodsMaxUsbC)]
    public void TryResolve_NonProKnownModelWithoutModelFolder_ReturnsNullForStaticHeroFallback(AirPodsModel nonProModel)
    {
        string framesRoot = Path.Combine(_tempRoot, "Frames");
        SeedSequence(framesRoot, openCount: 12, revealCount: 6);

        var seq = CaseAnimationResolver.TryResolve(nonProModel, AirPodsColor.Midnight, isDeviceKnown: true, [_tempRoot]);

        Assert.Null(seq);
    }

    [Fact]
    public void TryResolve_ExactModelAndColorFolder_TakesPriorityOverSharedProSet()
    {
        SeedSequence(Path.Combine(_tempRoot, "Frames"), openCount: 5, revealCount: 3);
        SeedSequence(Path.Combine(_tempRoot, "AirPodsMax-midnight"), openCount: 15, revealCount: 0);

        var seq = CaseAnimationResolver.TryResolve(AirPodsModel.AirPodsMaxUsbC, AirPodsColor.Midnight, isDeviceKnown: true, [_tempRoot]);

        Assert.NotNull(seq);
        Assert.Equal(15, seq!.OpenFrameCount);
        Assert.False(seq.HasReveal);
        Assert.True(seq.IsExactModelMatch);
    }

    [Fact]
    public void TryResolve_MissingFramesOrRequireRevealWithoutReveal_ReturnsNull()
    {
        Assert.Null(CaseAnimationResolver.TryResolve(AirPodsModel.AirPodsPro2UsbC, AirPodsColor.White, true, [Path.Combine(_tempRoot, "missing")]));

        SeedSequence(Path.Combine(_tempRoot, "Frames"), openCount: 12, revealCount: 0);
        Assert.Null(CaseAnimationResolver.TryResolve(AirPodsModel.AirPodsPro2UsbC, AirPodsColor.White, true, [_tempRoot], requireReveal: true));
    }
}
