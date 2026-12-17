namespace Grail.Core.Voice;

public sealed record ChatReplyDelivery(
    bool ShowText,
    bool SpeakVoice,
    bool ShowWindowsNotification);

public sealed record NotificationDelivery(
    bool SpeakVoice,
    bool ShowWindowsNotification);

/// <summary>
/// Deterministic routing rules for voice replies and background notifications.
/// Guarantees:
/// - Voicechat ON = voice + text, OFF = text only (never duplicate chat reply with a toast).
/// - Voice notifications ONLY for background activity or when the window is closed/hidden.
/// - NEVER duplicate voice + Windows toast for the same event.
/// </summary>
public static class VoiceResponseRouter
{
    public static ChatReplyDelivery DecideChatReply(bool voiceChatModeEnabled, bool isMuted, bool isKillSwitchEngaged)
    {
        bool speak = voiceChatModeEnabled && !isMuted && !isKillSwitchEngaged;
        return new ChatReplyDelivery(
            ShowText: true,
            SpeakVoice: speak,
            ShowWindowsNotification: false);
    }

    public static NotificationDelivery DecideNotification(
        bool isBackgroundActivity,
        bool isWindowClosedOrHidden,
        bool voiceChatModeEnabled,
        bool isMuted,
        bool isAlreadySpeaking,
        bool isKillSwitchEngaged)
    {
        if (isKillSwitchEngaged)
        {
            return new NotificationDelivery(SpeakVoice: false, ShowWindowsNotification: false);
        }

        if (!isBackgroundActivity && !isWindowClosedOrHidden)
        {
            return new NotificationDelivery(SpeakVoice: false, ShowWindowsNotification: false);
        }

        bool canSpeak = voiceChatModeEnabled && !isMuted && !isAlreadySpeaking;
        if (canSpeak)
        {
            // Never duplicate voice + toast notification.
            return new NotificationDelivery(SpeakVoice: true, ShowWindowsNotification: false);
        }

        return new NotificationDelivery(SpeakVoice: false, ShowWindowsNotification: true);
    }
}
