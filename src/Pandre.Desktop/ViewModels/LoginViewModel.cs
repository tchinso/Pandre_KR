using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pandre.Core;
using Pandre.Core.Baidu;
using Pandre.Desktop.Services;

namespace Pandre.Desktop.ViewModels;

public partial class LoginViewModel : ViewModelBase
{
    private const string SignedOut = "로그인되지 않음";
    private const string SignedIn = "로그인됨";
    private const string Unverified = "로그인 정보 확인 필요";
    private const string Expired = "로그인 세션이 만료되었습니다. QR 코드로 다시 로그인하세요.";

    private CancellationTokenSource? _waitCts;

    public string Title => "바이두 넷디스크";
    public string Icon => AppIcons.BaiduNetdisk;

    [ObservableProperty] private string _scanHint = "바이두 넷디스크 앱 또는 바이두 앱에서 QR 코드를 스캔하세요.";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowQr))]
    private Bitmap? _qrImage;
    [ObservableProperty] private string _statusText = SignedOut;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ButtonText))]
    private bool _isLoggedIn;
    [ObservableProperty] private string _accountText = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ButtonText))]
    private string _accountName = "";

    public bool ShowQr => QrImage != null;
    public string ButtonText => IsLoggedIn
        ? (string.IsNullOrEmpty(AccountName) ? SignedIn : AccountName)
        : "QR 로그인";

    partial void OnQrImageChanged(Bitmap? oldValue, Bitmap? newValue) => oldValue?.Dispose();

    [RelayCommand]
    private async Task StartLoginAsync()
    {
        if (IsBusy || IsLoggedIn) return;
        IsBusy = true;
        StatusText = "QR 코드 생성 중…";
        using var cancellation = new CancellationTokenSource();
        _waitCts = cancellation;
        try
        {
            using var flow = new BaiduQrLogin();
            var payload = await flow.GetQrCodeAsync(cancellation.Token);
            ScanHint = payload.Hint;
            using (var imageStream = new MemoryStream(payload.ImagePng))
                QrImage = new Bitmap(imageStream);

            var progress = new Progress<QrLoginState>(state =>
            {
                if (!ReferenceEquals(_waitCts, cancellation) || cancellation.IsCancellationRequested) return;
                StatusText = state switch
                {
                    QrLoginState.Waiting => "QR 코드 스캔 대기 중…",
                    QrLoginState.Scanned => "휴대폰에서 로그인을 확인하세요.",
                    QrLoginState.Confirmed => "로그인 완료 처리 중…",
                    QrLoginState.Expired => "QR 코드가 만료되었습니다. 다시 시도하세요.",
                    _ => StatusText,
                };
            });

            var credential = await flow.WaitAsync(progress, cancellation.Token);
            // Once the server approves the sign-in, persist the session even if the dialog closes.
            await AppServices.SaveCredentialAsync(credential);
            QrImage = null;
            await ApplyAccountAsync(credential);
            SessionChanged?.Invoke();
            if (IsLoggedIn) LoginSucceeded?.Invoke();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            StatusText = "로그인이 취소되었습니다.";
        }
        catch (Exception ex)
        {
            StatusText = $"로그인 실패: {PanException.Describe(ex)}";
        }
        finally
        {
            _waitCts = null;
            QrImage = null;
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Cancel() => _waitCts?.Cancel();

    [RelayCommand]
    private async Task LogoutAsync()
    {
        if (IsBusy || !IsLoggedIn) return;
        try
        {
            await AppServices.Credentials.ClearAsync(PanProvider.Baidu);
        }
        catch (Exception ex)
        {
            StatusText = $"로그아웃 실패: {PanException.Describe(ex)}";
            return;
        }

        ResetAccount(SignedOut);
        SessionChanged?.Invoke();
    }

    public async Task RefreshAccountAsync()
    {
        var credential = await AppServices.Credentials.LoadAsync(PanProvider.Baidu);
        if (credential == null)
        {
            ResetAccount(SignedOut);
            return;
        }

        AppServices.Baidu.Attach(credential);
        await ApplyAccountAsync(credential);
    }

    private async Task ApplyAccountAsync(PanCredential credential)
    {
        try
        {
            var info = await AppServices.Baidu.GetAccountAsync();
            AccountName = info.Nickname ?? credential.Nickname ?? "";
            AccountText = $"사용량 {Fmt.Size(info.UsedBytes)} / {Fmt.Size(info.TotalBytes)}";
            StatusText = SignedIn;
            IsLoggedIn = true;
        }
        catch (PanException ex) when (ex.IsAuthExpired)
        {
            ResetAccount(Expired);
            try { await AppServices.Credentials.ClearAsync(PanProvider.Baidu); }
            catch (Exception clearEx)
            {
                StatusText = $"{Expired} 저장된 로그인 정보 삭제 실패: {PanException.Describe(clearEx)}";
            }
        }
        catch (Exception)
        {
            AccountName = credential.Nickname ?? "";
            AccountText = "";
            IsLoggedIn = AppServices.Baidu.IsAuthenticated;
            StatusText = IsLoggedIn ? Unverified : SignedOut;
        }
    }

    private void ResetAccount(string status)
    {
        AppServices.Baidu.Detach();
        IsLoggedIn = false;
        AccountName = "";
        AccountText = "";
        StatusText = status;
        QrImage = null;
    }

    public event Action? SessionChanged;
    public event Action? LoginSucceeded;
}
