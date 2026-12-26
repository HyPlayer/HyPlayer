using System;
using System.Text.RegularExpressions;
using Windows.ApplicationModel.DataTransfer;
using HyPlayer.Application.Loading;

namespace HyPlayer.Application.Notifications;

internal static partial class ErrorNotification
{
    public static void ShowException(this INotificationService notification, string title, Exception exception)
    {
        notification.ShowErrorDetails(title, exception.Message, LoadFailureClassifier.Describe(exception));
    }

    public static void ShowErrorDetails(this INotificationService notification, string title, string message,
        string detail)
    {
        if (string.IsNullOrWhiteSpace(detail))
        {
            notification.ShowMessage(title, message);
            return;
        }

        notification.ShowAction(title, message, "复制错误详情", () =>
        {
            try
            {
                var data = new DataPackage();
                data.SetText(FormatDetails(title, message, detail));
                Clipboard.SetContent(data);
            }
            catch (Exception)
            {
                notification.ShowMessage("复制错误详情失败", "无法写入剪贴板，请稍后重试");
                return;
            }

            notification.ShowMessage("已复制错误详情");
        });
    }

    internal static string FormatDetails(string title, string message, string detail)
    {
        var text = $"{title}\r\n{message}\r\n{detail.Replace(" <- ", "\r\n  ← ")}";
        return SensitiveText().Replace(text, "[已隐藏]");
    }

    [GeneratedRegex("""https?://[^\s"']+|\b(?:cookie|authorization|music_u|music_a|__csrf|[\w-]*token|password)["']?[ \t]*[:=][^\r\n]*""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveText();
}
