using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Pandre.Core;

namespace Pandre.Download;

/// <summary>
/// aria2c 子进程守护：随机端口 + 随机 rpc-secret 启动 JSON-RPC。
/// 进程只在应用正常退出路径收尾（Dispose）；引擎崩溃后由 DownloadManager 轮询感知并自动重启，
/// 进程并非只在应用退出时结束。
/// 鉴权边界：rpc-secret 以命令行参数 <c>--rpc-secret=…</c> 传给子进程，同机同用户的其它进程可读到该命令行。
/// 缓解为三重叠加——每次启动重新生成 secret、<c>--rpc-listen-all=false</c> 只监听回环、端口随机；
/// aria2 没有从文件读 secret 的通道，此可见性在本进程模型内无法消除。
/// aria2 是 GPL-2.0 独立子进程（聚合分发，不传染本项目许可证），发布包须附带 assets/windows/aria2-COPYING.txt。
/// </summary>
public sealed class Aria2Engine : IDisposable
{
    private Process? _proc;
    private HttpClient? _http;
    private string _rpcUrl = "";
    private string _secret = "";
    private int _idSeq;

    /// <summary>aria2c 进程是否存活（供调用方做死亡感知与自动重启）。</summary>
    public bool IsAlive
    {
        get
        {
            try { return _proc is { HasExited: false }; }
            catch (InvalidOperationException) { return false; }
        }
    }

    /// <summary>aria2c.exe 的约定位置：应用目录 assets/windows/aria2c.exe（Desktop 项目负责拷贝到输出目录）。</summary>
    public static string ResolveExePath(string? explicitPath = null)
    {
        if (explicitPath != null && File.Exists(explicitPath)) return explicitPath;
        var besideApp = Path.Combine(AppContext.BaseDirectory, "assets", "windows", "aria2c.exe");
        if (File.Exists(besideApp)) return besideApp;
        throw new PanException($"다운로드 엔진을 찾을 수 없습니다. ({besideApp})");
    }

    /// <summary>
    /// 启动 aria2c 并等 RPC 就绪（最多 10 秒）。
    /// 同步等待发生在 Task.Run 启动链上（非 UI 线程），不会死锁。
    /// FreePort 与 aria2 实际绑定之间有竞态窗口：进程立即退出（端口被占/参数错）时换端口重试，最多 3 次。
    /// </summary>
    public void Start(string? exePath = null, int connections = 16, int maxConcurrent = 5)
    {
        if (_proc != null) return;
        var exe = ResolveExePath(exePath);
        for (var attempt = 1; ; attempt++)
        {
            _secret = Convert.ToHexString(Guid.NewGuid().ToByteArray()).ToLowerInvariant();
            var port = FreePort();
            _rpcUrl = $"http://127.0.0.1:{port}/jsonrpc";
            try
            {
                _proc = SpawnProcess(exe, port, connections, maxConcurrent);
                WaitRpcReady();
                break;
            }
            catch (Win32Exception ex)
            {
                Dispose();
                throw new PanException($"다운로드 엔진을 실행하지 못했습니다(시스템 오류 코드 {ex.NativeErrorCode}).");
            }
            catch
            {
                Dispose();
                if (attempt >= 3) throw;
            }
        }
    }

    private Process SpawnProcess(string exe, int port, int connections, int maxConcurrent)
    {
        var startInfo = new ProcessStartInfo(exe,
            $"--enable-rpc --rpc-listen-all=false --rpc-listen-port={port} --rpc-secret={_secret} " +
            $"--max-connection-per-server={connections} --split={connections} --max-concurrent-downloads={maxConcurrent} " +
            "--continue=true --allow-overwrite=true --auto-save-interval=1 " +
            "--max-tries=5 --retry-wait=2 " +
            // 只走 IPv4：本机 DNS 对 d.pcs.baidu.com 这类 CDN 会返回 AAAA，但 IPv6 没有出口路由，
            // aria2 一旦选中 AAAA 就直接以 "unreachable network" 失败、不会回退 IPv4（实测）。
            "--disable-ipv6=true " +
            "--file-allocation=none --summary-interval=0 --show-console-readout=false")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        // 不继承系统代理：下载链都是境内直连（实测直连 IPv4 通、且比经代理快一个量级），
        // 而经代理时 aria2 的 WinTLS 在并发连接上会随机报 "SSL/TLS handshake failure"。
        foreach (var name in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY" })
        {
            startInfo.Environment.Remove(name);
        }

        var proc = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        proc.Exited += (_, _) => Debug.WriteLine("[aria2] 다운로드 엔진이 종료되었습니다.");
        try
        {
            proc.Start();
            // 서명된 다운로드 주소가 포함될 수 있는 자식 프로세스 출력은 버립니다.
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            return proc;
        }
        catch
        {
            StopProcess(proc);
            throw;
        }
    }

    private void WaitRpcReady()
    {
        _http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(10) };
        var deadline = Stopwatch.StartNew();
        for (;;)
        {
            if (_proc!.HasExited)
                throw new PanException($"다운로드 엔진이 시작 중 종료되었습니다(종료 코드 {_proc.ExitCode}).");
            try
            {
                CallAsync("aria2.getVersion").GetAwaiter().GetResult();
                break;
            }
            catch when (deadline.Elapsed < TimeSpan.FromSeconds(10)) { Thread.Sleep(200); }
            catch { throw new PanException("다운로드 엔진을 시작했지만 응답을 받지 못했습니다."); }
        }
    }

    private static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    /// <summary>调 aria2 JSON-RPC，自动带 rpc-secret token。</summary>
    public async Task<JsonElement> CallAsync(string method, params object?[] args)
    {
        var client = _http ?? throw new PanException("다운로드 엔진이 실행 중이 아닙니다.");
        var id = Interlocked.Increment(ref _idSeq);
        var payload = new
        {
            jsonrpc = "2.0",
            id,
            method,
            @params = new object?[] { "token:" + _secret }.Concat(args).ToArray(),
        };
        using var request = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var resp = await client.PostAsync(_rpcUrl, request).ConfigureAwait(false);
        // JsonDocument 用完即须释放；RootElement 是文档内存的视图，返回前克隆成独立副本，
        // 调用方（轮询的按 gid 状态缓存等）长期持有时才不会踩到已释放的文档
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
        var root = doc.RootElement;
        if (root.TryGetProperty("error", out var err))
        {
            var code = err.TryGetProperty("code", out var value) && value.TryGetInt32(out var n) ? n : 0;
            var action = method switch
            {
                "aria2.addUri" => "다운로드 추가",
                "aria2.pause" => "다운로드 일시 중지",
                "aria2.unpause" => "다운로드 재개",
                "aria2.forceRemove" or "aria2.removeDownloadResult" => "다운로드 제거",
                _ => "다운로드 엔진 상태 조회",
            };
            throw new PanException($"{action}에 실패했습니다(aria2 오류 코드 {code}).");
        }
        return root.GetProperty("result").Clone();
    }

    public void Dispose()
    {
        var http = _http;
        _http = null;
        http?.Dispose();
        var proc = _proc;
        _proc = null;
        if (proc != null) StopProcess(proc);
    }

    private static void StopProcess(Process proc)
    {
        try
        {
            if (proc.HasExited) return;
            proc.Kill();
            proc.WaitForExit(3000);
        }
        catch (InvalidOperationException) { }
        catch (Win32Exception ex) { Debug.WriteLine($"[aria2] 프로세스 종료 실패. 시스템 오류 코드 {ex.NativeErrorCode}"); }
        finally { proc.Dispose(); }
    }
}
