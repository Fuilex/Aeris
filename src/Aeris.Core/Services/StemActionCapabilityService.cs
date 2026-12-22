using Aeris.Core.Models;

namespace Aeris.Core.Services;

public sealed record StemSideCapabilities(
    bool SupportsSeparateLeftRightHardwarePressHold,
    string ControlSurfaceLabelRu,
    string ControlSurfaceLabelEn,
    string WindowsMediaAttributionNoteRu,
    string WindowsMediaAttributionNoteEn);

/// <summary>
/// Reports strictly real per-side hardware control capabilities (A09).
/// Never fabricates Left/Right ear attribution for generic OS media keys.
/// </summary>
public static class StemActionCapabilityService
{
    public static StemSideCapabilities GetCapabilities(AirPodsModel model)
    {
        var caps = DeviceCapabilitiesService.GetCapabilities(model);
        if (caps.UsesHeadControlButton)
        {
            return new StemSideCapabilities(
                SupportsSeparateLeftRightHardwarePressHold: false,
                ControlSurfaceLabelRu: "Кнопка управления шумом (AirPods Max)",
                ControlSurfaceLabelEn: "Noise Control Button (AirPods Max)",
                WindowsMediaAttributionNoteRu: "Системные медиакоманды Windows не различают сторону нажатия и не дублируются Aeris.",
                WindowsMediaAttributionNoteEn: "Windows system media keys do not report side attribution and are never duplicated by Aeris.");
        }

        return new StemSideCapabilities(
            SupportsSeparateLeftRightHardwarePressHold: caps.SupportsPressHoldConfig,
            ControlSurfaceLabelRu: caps.SupportsPressHoldConfig ? "Левая и правая ножка" : "Датчик нажатия",
            ControlSurfaceLabelEn: caps.SupportsPressHoldConfig ? "Left & Right Stems" : "Tap / Force Sensor",
            WindowsMediaAttributionNoteRu: "Системные команды Play/Skip обрабатываются Windows напрямую; Aeris не приписывает их конкретному уху без аппаратного события.",
            WindowsMediaAttributionNoteEn: "System Play/Skip commands are handled directly by Windows; Aeris never attributes them to a specific bud without hardware confirmation.");
    }
}
