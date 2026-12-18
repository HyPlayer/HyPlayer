using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using CommunityToolkit.WinUI.Helpers;
using InfoBarSeverity = Microsoft.UI.Xaml.Controls.InfoBarSeverity;

namespace HyPlayer.Shell.Login;

public sealed partial class LoginDialog : ContentDialog
{
    private readonly ShellLoginService _loginService;
    private readonly WeakEventListener<LoginDialog, object?, QrLoginStatusChangedEventArgs> _qrLoginStatusListener;
    private CancellationTokenSource? _qrLoginCts;
    private Guid? _qrLoginStatusSessionId;

    public LoginDialog(ShellLoginService loginService)
    {
        _loginService = loginService;
        InitializeComponent();
        _qrLoginStatusListener = new WeakEventListener<LoginDialog, object?, QrLoginStatusChangedEventArgs>(this)
        {
            OnEventAction = static (instance, _, args) => instance.UpdateQrLoginStatus(args),
            // Capture only the long-lived service. Capturing `_loginService` here would also capture this dialog
            // and defeat WeakEventListener's weak-reference semantics.
            OnDetachAction = weakEventListener => { loginService.QrLoginStatusChanged -= weakEventListener.OnEvent; }
        };
        _loginService.QrLoginStatusChanged += _qrLoginStatusListener.OnEvent;

        Closed += OnDialogClosed;
        Opened += (_, _) => StartQrLoginPolling();
    }

    private void OnDialogClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        StopQrLoginPolling();
        _qrLoginStatusListener.Detach();
        Closed -= OnDialogClosed;
    }

    private void RefreshQr_Tapped(object sender, TappedRoutedEventArgs? e)
    {
        StartQrLoginPolling();
    }

    private void StartQrLoginPolling()
    {
        StopQrLoginPolling();
        InfoBarLoginHint.Severity = InfoBarSeverity.Informational;
        InfoBarLoginHint.Title = "正在加载二维码";
        InfoBarLoginHint.IsOpen = true;
        var cts = new CancellationTokenSource();
        _qrLoginCts = cts;
        var statusSessionId = Guid.NewGuid();
        _qrLoginStatusSessionId = statusSessionId;
        _ = RunQrLoginPollingAsync(cts, statusSessionId);
    }

    private async Task RunQrLoginPollingAsync(CancellationTokenSource cts, Guid statusSessionId)
    {
        try
        {
            await _loginService.StartQrLoginAsync(statusSessionId,
                async key =>
                {
                    var img = await ShellLoginService.GenerateQrImageAsync(key);
                    if (cts.IsCancellationRequested) return;
                    QrContainer.Source = img;
                }, cts.Token);
        }
        finally
        {
            if (ReferenceEquals(_qrLoginCts, cts))
            {
                _qrLoginCts = null;
                _qrLoginStatusSessionId = null;
            }

            cts.Dispose();
        }
    }

    private void StopQrLoginPolling()
    {
        _qrLoginCts?.Cancel();
        _qrLoginCts = null;
        _qrLoginStatusSessionId = null;
    }

    private void UpdateQrLoginStatus(QrLoginStatusChangedEventArgs message)
    {
        if (_qrLoginCts is null || message.SessionId != _qrLoginStatusSessionId) return;

        InfoBarLoginHint.IsOpen = true;
        InfoBarLoginHint.Severity = message.Severity;
        InfoBarLoginHint.Title = message.Title;
    }

}
