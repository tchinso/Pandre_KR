using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Pandre.Core.Baidu;

/// <summary>
/// 百度 passport 扫码登录（P0.5 实测链路）：
/// getqrcode 拿 sign+imgurl → 长轮询 unicast → qrbdusslogin 换凭证。
/// 关键坑：真凭证在响应体 session 字段（伪 JSON，正则抽取），Set-Cookie 里的 BDUSS 对 pan 接口无效。
/// </summary>
public sealed partial class BaiduQrLogin : IQrLoginFlow
{
    private readonly CookieContainer _jar = new();
    private readonly HttpClient _http;
    private string? _sign;

    public BaiduQrLogin()
    {
        _http = PanHttp.CreateClient(_jar, PanHttp.BrowserUa, timeoutSec: 70);
        _http.DefaultRequestHeaders.Referrer = new Uri("https://pan.baidu.com/");
    }

    public PanProvider Provider => PanProvider.Baidu;

    private static long Ts() => DateTimeOffset.Now.ToUnixTimeMilliseconds();

    public async Task<QrCodePayload> GetQrCodeAsync(CancellationToken ct = default)
    {
        using var json = JsonDocument.Parse(await _http.GetStringAsync(
            $"https://passport.baidu.com/v2/api/getqrcode?lp=pc&qrloginfrom=pc&qrcode=1&apiver=v3&tt={Ts()}&tpl=netdisk", ct).ConfigureAwait(false));
        if (!json.RootElement.TryGetProperty("sign", out var signEl) || signEl.GetString() is not { Length: > 0 } sign)
            throw new PanException("바이두가 QR 코드 확인값을 반환하지 않았습니다.");
        _sign = sign;
        if (!json.RootElement.TryGetProperty("imgurl", out var imgEl) || imgEl.GetString() is not { Length: > 0 } imageUrl)
            throw new PanException("바이두가 QR 코드 이미지 주소를 반환하지 않았습니다.");
        var imgurl = imageUrl.Replace("\\/", "/");
        if (!imgurl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            imgurl = "https://" + imgurl.TrimStart('/');
        var png = await _http.GetByteArrayAsync(imgurl, ct).ConfigureAwait(false);
        return new QrCodePayload(png, "바이두 넷디스크 또는 바이두 앱에서 QR 코드를 스캔해 주세요.");
    }

    public async Task<PanCredential> WaitAsync(IProgress<QrLoginState>? progress = null, CancellationToken ct = default)
    {
        if (_sign == null) throw new PanException("로그인용 QR 코드를 먼저 생성해 주세요.");
        progress?.Report(QrLoginState.Waiting);

        string? ticket = null;
        var deadline = DateTime.Now.AddMinutes(3);
        var netFailStreak = 0;   // 网络抖动连续计数（连续 5 次按网络故障收尾，不空转到 deadline）
        var unknownStreak = 0;   // 未知状态码连续计数（透传而非静默吞掉）
        while (DateTime.Now < deadline && ticket == null)
        {
            ct.ThrowIfCancellationRequested();
            string raw;
            try
            {
                raw = await _http.GetStringAsync(
                    $"https://passport.baidu.com/channel/unicast?channel_id={_sign}&u=&tpl=netdisk&apiver=v3&tt={Ts()}&callback=", ct).ConfigureAwait(false);
                netFailStreak = 0;
            }
            catch (HttpRequestException) when (++netFailStreak <= 5) { continue; }   // 长轮询本身会超时断连，重试即可
            catch (HttpRequestException)
            {
                // 第 6 次起不再裸透传：按网络故障收尾，原因并入消息
                throw new PanException("QR 코드 확인 중 네트워크 오류가 반복되었습니다. 연결을 확인하고 다시 시도해 주세요.");
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { continue; }

            using var uni = JsonDocument.Parse(raw);
            var cv = uni.RootElement.TryGetProperty("channel_v", out var cve) ? cve.GetString() ?? "" : "";
            if (cv.Length == 0) continue;
            using var cvj = JsonDocument.Parse(cv.Replace("\\/", "/"));
            if (!cvj.RootElement.TryGetProperty("status", out var statusEl))
                throw new PanException("바이두가 QR 코드 인증 상태를 반환하지 않았습니다.");
            var status = statusEl.GetInt32();
            if (status is 0 or 1) unknownStreak = 0; // 已知状态拍归零，只统计真正连续的未知拍
            if (status == 1)
            {
                progress?.Report(QrLoginState.Scanned);
            }
            else if (status == 0 && cvj.RootElement.TryGetProperty("v", out var ve)) ticket = ve.GetString();
            else if (status == 0) { /* status=0 暂未带票：下一拍再取 */ }
            else
            {
                // 未知状态码透传：连续多次未知按错误终止，避免静默空转到超时
                if (++unknownStreak >= 3)
                    throw new PanException($"바이두가 알 수 없는 QR 코드 인증 상태({status})를 반환했습니다.");
            }
        }

        if (ticket == null)
        {
            progress?.Report(QrLoginState.Expired);
            throw new PanException("QR 코드가 만료되었습니다. 다시 시도해 주세요.");
        }

        // 用票据换 BDUSS：返回 200 伪 JSON（单引号 + &quot; 转义），正则抽取
        var loginBody = await _http.GetStringAsync(
            $"https://passport.baidu.com/v3/login/main/qrbdusslogin?bduss={ticket}&u=https%3A%2F%2Fpan.baidu.com%2Fdisk%2Fmain&qrcode=1&tpl=netdisk&apiver=v3&tt={Ts()}", ct).ConfigureAwait(false);
        var mBduss = BdussRegex().Match(loginBody);
        var mStoken = StokenRegex().Match(loginBody);
        if (!mBduss.Success || !mStoken.Success)
            throw new PanException("QR 코드를 확인했지만 바이두 로그인 정보를 받지 못했습니다.");

        // 顺手尽力抽个用户名做展示
        var mName = UsernameRegex().Match(loginBody);
        var nickname = mName.Success ? Uri.UnescapeDataString(mName.Groups[1].Value) : null;

        progress?.Report(QrLoginState.Confirmed);
        var cookie = $"BDUSS={mBduss.Groups[1].Value}; STOKEN={mStoken.Groups[1].Value}";
        return new PanCredential(PanProvider.Baidu, cookie, nickname, DateTimeOffset.Now);
    }

    [GeneratedRegex("\"bduss\":\\s*\"([^\"]+)\"")]
    private static partial Regex BdussRegex();

    [GeneratedRegex("netdisk#([0-9a-f]{64})")]
    private static partial Regex StokenRegex();

    [GeneratedRegex("\"username\":\\s*\"([^\"]+)\"")]
    private static partial Regex UsernameRegex();

    public void Dispose() => _http.Dispose();
}
