using Aeris.Core.Models;

namespace Aeris.Core.Services;

public enum FindMyChannelTarget
{
    Both = 0,
    Left = 1,
    Right = 2
}

public sealed record FindMySafetyDecision(
    bool Allowed,
    string ReasonCode,
    string UserMessage);

/// <summary>
/// Hearing-protection safety guard for local Find My Nearby chime playback (A22).
/// Refuses playback whenever the target earbud is InEar or Unknown; allows only OutOfEar or InCase.
/// Never pretends to connect to Apple's Find My network or GPS tracking.
/// </summary>
public static class FindMySafetyGuard
{
    public static FindMySafetyDecision Evaluate(
        bool isConnected,
        bool isOverEar,
        EarDetectionState leftEar,
        EarDetectionState rightEar,
        FindMyChannelTarget target,
        bool isEnglish = false)
    {
        if (!isConnected)
        {
            return new FindMySafetyDecision(
                false,
                "disconnected",
                isEnglish
                    ? "AirPods are not connected to this PC. Local sound locator works only over an active Bluetooth connection (not Apple Find My / GPS)."
                    : "AirPods не подключены к этому ПК. Локальный звуковой сигнал работает только при активном Bluetooth-соединении (не сеть Apple Find My / GPS).");
        }

        if (isOverEar)
        {
            if (leftEar == EarDetectionState.InEar || leftEar == EarDetectionState.Unknown)
            {
                return new FindMySafetyDecision(
                    false,
                    leftEar == EarDetectionState.InEar ? "worn-on-head" : "wear-state-unknown",
                    isEnglish
                        ? "Blocked for hearing safety: remove AirPods Max from your head (wear state must be confirmed Out of Ear)."
                        : "Заблокировано для защиты слуха: снимите AirPods Max с головы (датчик должен подтвердить снятие).");
            }
            return new FindMySafetyDecision(true, "safe", string.Empty);
        }

        bool checkLeft = target is FindMyChannelTarget.Left or FindMyChannelTarget.Both;
        bool checkRight = target is FindMyChannelTarget.Right or FindMyChannelTarget.Both;

        if ((checkLeft && leftEar == EarDetectionState.InEar) || (checkRight && rightEar == EarDetectionState.InEar))
        {
            return new FindMySafetyDecision(
                false,
                "bud-in-ear",
                isEnglish
                    ? "Blocked for hearing safety: the target AirPod is currently in an ear."
                    : "Заблокировано для защиты слуха: выбранный наушник находится в ухе.");
        }

        if ((checkLeft && leftEar == EarDetectionState.Unknown) || (checkRight && rightEar == EarDetectionState.Unknown))
        {
            return new FindMySafetyDecision(
                false,
                "ear-state-unknown",
                isEnglish
                    ? "Blocked for hearing safety: ear sensor state is unknown. Cannot confirm the AirPod is out of the ear."
                    : "Заблокировано для защиты слуха: состояние датчика уха неизвестно, нельзя подтвердить, что наушник снят.");
        }

        return new FindMySafetyDecision(true, "safe", string.Empty);
    }
}
