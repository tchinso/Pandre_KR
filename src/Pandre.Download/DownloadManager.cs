using System.Diagnostics;
using System.Text.Json;
using Pandre.Core;

namespace Pandre.Download;

public enum DownloadStatus { Queued, Downloading, Paused, Complete, Error, Removed }

public sealed record DownloadEnqueueResult(int QueuedFiles, int PreparedFolders, int FailedItems, string? LastError);

public sealed class DownloadTask
{
    public required string Id { get; init; }
    public required string FileName { get; init; }
    public required string SaveDir { get; init; }
    public string? Gid { get; set; }
    public DownloadStatus Status { get; set; } = DownloadStatus.Queued;
    public long TotalBytes { get; set; }
    public long CompletedBytes { get; set; }
    public long SpeedBps { get; set; }
    public string? ErrorMessage { get; set; }
    internal int? EngineErrorCode { get; set; }
    internal bool IsSuperseded { get; set; }

    public double Progress => TotalBytes > 0 ? (double)CompletedBytes / TotalBytes : 0;
    public string SavePath => Path.Combine(SaveDir, FileName);
}

/// <summary>
/// 下载队列：任务进 aria2，1 秒轮询 tellActive/tellWaiting/tellStopped 刷新状态。
/// aria2 自带 .aria2 控制文件实现断点续传（仅对单个下载任务的分片续传有效；任务列表为内存态，
/// 应用重启后队列不恢复，见 README 功能说明）。
/// </summary>
public sealed class DownloadManager : IDisposable
{
    private readonly Aria2Engine _engine = new();
    private readonly List<DownloadTask> _tasks = new();
    // RPC 요청을 보내기 전에 저장 경로를 예약합니다.
    private readonly HashSet<string> _inflight = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private readonly object _startGate = new();
    private CancellationTokenSource? _pollCts;
    private bool _disposed;
    private int _connections = 16;
    private string? _lastExePath;
    private int _lastConnections = 16;
    private int _lastMaxConcurrent = 5;

    public event Action<DownloadTask>? TaskUpdated;

    public IReadOnlyList<DownloadTask> Tasks { get { lock (_gate) return _tasks.ToArray(); } }

    public void Start(string? aria2ExePath = null, int connections = 16, int maxConcurrent = 5)
    {
        lock (_startGate)   // 幂等原子化：并发调用只起一次 aria2/轮询
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_pollCts != null) return;
            _lastExePath = aria2ExePath;
            _lastConnections = Math.Clamp(connections, 1, 16);
            _lastMaxConcurrent = maxConcurrent;
            _connections = _lastConnections;
            _engine.Start(aria2ExePath, _connections, maxConcurrent);
            _pollCts = new CancellationTokenSource();
            var ct = _pollCts.Token;
            _ = Task.Run(() => PollLoopAsync(ct));
        }
    }

    public async Task<DownloadEnqueueResult> EnqueueSelectionAsync(
        IPanClient client, IReadOnlyList<PanFile> items, string saveDir,
        IProgress<DownloadTask>? progress = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(saveDir));
        var selectedFolders = items.Where(item => item.IsDirectory)
            .Select(item => NormalizeRemotePath(item.Path)).ToHashSet(StringComparer.Ordinal);
        var pending = new Queue<(PanFile Item, string LocalDirectory)>();
        foreach (var item in items)
        {
            if (!HasSelectedAncestor(NormalizeRemotePath(item.Path), selectedFolders))
                pending.Enqueue((item, target));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queued = 0;
        var prepared = 0;
        var failed = 0;
        string? lastError = null;
        while (pending.TryDequeue(out var entry))
        {
            ct.ThrowIfCancellationRequested();
            var (item, localDirectory) = entry;
            if (!seen.Add(NormalizeRemotePath(item.Path))) continue;

            string? reserved = null;
            DownloadTask? task = null;
            try
            {
                ValidateName(item.Name);
                var destination = Path.Combine(localDirectory, item.Name);
                if (!destinations.Add(destination))
                    throw new PanException("대소문자만 다른 이름의 항목을 같은 위치에 다운로드할 수 없습니다.");
                reserved = destination;
                if (item.IsDirectory)
                {
                    RejectReparsePoint(destination);
                    var children = await client.ListAsync(item, ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    Directory.CreateDirectory(destination);
                    prepared++;
                    foreach (var child in children)
                        pending.Enqueue((child, destination));
                    continue;
                }

                var links = await client.GetDownloadLinksAsync([item], ct).ConfigureAwait(false);
                var link = links.FirstOrDefault(link => link.File.Path == item.Path);
                if (link == null)
                    throw new PanException("바이두가 다운로드 링크를 반환하지 않았습니다.");
                ct.ThrowIfCancellationRequested();
                task = await EnqueueAsync(link with { File = item }, localDirectory).ConfigureAwait(false);
                queued++;
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested) &&
                                       ex is not PanException { IsAuthExpired: true })
            {
                if (reserved != null) destinations.Remove(reserved);
                failed++;
                lastError = $"{item.Name} ({PanException.Describe(ex)})";
            }
            if (task != null) progress?.Report(task);
        }

        return new DownloadEnqueueResult(queued, prepared, failed, lastError);
    }

    private static string NormalizeRemotePath(string path) => path.Length > 1 ? path.TrimEnd('/') : path;

    private static bool HasSelectedAncestor(string path, HashSet<string> selectedFolders)
    {
        for (var slash = path.LastIndexOf('/'); slash > 0; slash = path.LastIndexOf('/', slash - 1))
            if (selectedFolders.Contains(path[..slash]))
                return true;

        return path != "/" && selectedFolders.Contains("/");
    }

    public async Task<DownloadTask> EnqueueAsync(PanDownloadLink link, string saveDir)
    {
        ValidateName(link.File.Name);
        saveDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(saveDir));
        var destination = Path.Combine(saveDir, link.File.Name);
        RejectReparsePoint(destination);
        RejectReparsePoint(destination + ".aria2");
        if (Directory.Exists(destination) || (File.Exists(destination) && !File.Exists(destination + ".aria2")))
            throw new PanException($"다운로드 폴더에 같은 이름의 항목이 있습니다. ({link.File.Name})");
        // 兜底：先用后启都自愈（沿用上次请求的配置，不经此路径绕过设置页）。
        // Start 同步等 RPC 就绪（最长 10s），不能占着 UI 线程，丢线程池
        if (_pollCts == null)
            await Task.Run(() => Start(_lastExePath, _lastConnections, _lastMaxConcurrent)).ConfigureAwait(false);
        Directory.CreateDirectory(saveDir);
        lock (_gate)
        {
            if (_tasks.Any(x => IsActive(x.Status) &&
                               string.Equals(x.SavePath, destination, StringComparison.OrdinalIgnoreCase)) ||
                !_inflight.Add(destination))
                throw new PanException($"같은 폴더에 같은 이름의 다운로드 작업이 있습니다. ({link.File.Name})");
        }
        try
        {
            var options = new Dictionary<string, object>
            {
                ["out"] = link.File.Name,
                ["dir"] = saveDir,
                ["header"] = link.Headers.Select(kv => $"{kv.Key}: {kv.Value}").ToArray(),
                ["allow-overwrite"] = "false",
                ["auto-file-renaming"] = "false",
                // 작업별 옵션이 전역 옵션을 덮어쓰므로 같은 설정값을 사용합니다.
                ["max-connection-per-server"] = _connections.ToString(),
                ["split"] = _connections.ToString(),
                ["min-split-size"] = "4194304",
            };
            var gid = (await _engine.CallAsync("aria2.addUri", new[] { link.Url }, options).ConfigureAwait(false)).GetString()!;
            var task = new DownloadTask
            {
                Id = Guid.NewGuid().ToString("N"),
                FileName = link.File.Name,
                SaveDir = saveDir,
                Gid = gid,
                TotalBytes = link.File.Size,
            };
            lock (_gate)
            {
                foreach (var previous in _tasks.Where(previous =>
                             string.Equals(previous.SavePath, destination, StringComparison.OrdinalIgnoreCase)))
                    previous.IsSuperseded = true;
                _tasks.Add(task);
            }
            return task;
        }
        finally
        {
            lock (_gate) _inflight.Remove(destination);
        }
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.EndsWith(' ') || name.EndsWith('.') ||
            name.Any(c => c < ' ' || "<>:\"/\\|?*".Contains(c)) || IsWindowsDeviceName(name))
            throw new PanException("Windows에서 이 파일 또는 폴더 이름을 사용할 수 없습니다.");
    }

    private static bool IsWindowsDeviceName(string name)
    {
        var dot = name.IndexOf('.');
        var stem = (dot < 0 ? name : name[..dot]).TrimEnd(' ').ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
               (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                                     stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                "0123456789¹²³".Contains(stem[3]));
    }

    private static void RejectReparsePoint(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new PanException("바로 가기나 연결 폴더에 다운로드할 수 없습니다.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    public async Task PauseAsync(DownloadTask t)
    {
        if (t.Gid != null) await _engine.CallAsync("aria2.pause", t.Gid).ConfigureAwait(false);
    }

    public async Task ResumeAsync(DownloadTask t)
    {
        if (t.Gid != null) await _engine.CallAsync("aria2.unpause", t.Gid).ConfigureAwait(false);
    }

    /// <summary>
    /// 移除任务：活动中的先强制停，再清结果记录。
    /// 未完成的任务总是连过程文件一起删（分片残件 + .aria2 控制文件）；
    /// 已完成的任务仅在 deleteLocalFiles 为真时删除成品文件（由界面询问决定）。
    /// </summary>
    public async Task RemoveAsync(DownloadTask t, bool deleteLocalFiles = false)
    {
        var effective = t.Status;
        var errorCode = t.EngineErrorCode;
        if (t.Gid is { } gid && _engine.IsAlive)
        {
            // 先问 aria2 要权威状态：完成刚落 aria2 但 UI 轮询未刷时，内存态仍显示「下载中」，
            // 按内存态判会误把成品当过程文件删掉
            try
            {
                var st = await _engine.CallAsync("aria2.tellStatus", gid).ConfigureAwait(false);
                effective = ReadStatus(st, effective);
                errorCode = ReadErrorCode(st);
            }
            catch when (!IsActive(effective)) { /* 완료 결과가 aria2에서 만료되면 기록된 상태를 사용합니다. */ }

            if (IsActive(effective))
            {
                try { await _engine.CallAsync("aria2.forceRemove", gid).ConfigureAwait(false); }
                catch (PanException)
                {
                    // 정지 요청과 다운로드 완료가 겹치면 다시 조회해 완료된 파일을 보호합니다.
                    var st = await _engine.CallAsync("aria2.tellStatus", gid).ConfigureAwait(false);
                    effective = ReadStatus(st, effective);
                    errorCode = ReadErrorCode(st);
                    if (IsActive(effective)) throw;
                }
            }
            if (!IsActive(effective))
            {
                try { await _engine.CallAsync("aria2.removeDownloadResult", gid).ConfigureAwait(false); }
                catch (PanException) { /* 결과가 이미 삭제된 경우에도 로컬 정리는 할 수 있습니다. */ }
            }
        }
        // 磁盘清理只允许落在下载目录之内（FileName 来自服务端，防 ../ 越界）；越界路径无从清理，
        // 记录行照常移除——留在列表里也无法对目录外的文件做重试
        var fullDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(t.SaveDir));
        var fullPath = Path.GetFullPath(t.SavePath);
        if (!string.Equals(Path.GetDirectoryName(fullPath), fullDir, StringComparison.OrdinalIgnoreCase))
        {
            lock (_gate) _tasks.Remove(t);
            return;
        }

        var deletePartial = effective != DownloadStatus.Complete;
        bool cleanupFiles;
        // aria2 오류 11과 13은 다른 다운로드나 기존 파일을 건드리지 못한 경우입니다.
        lock (_gate)
            cleanupFiles = !t.IsSuperseded && errorCode is not (11 or 13) &&
                (deletePartial || deleteLocalFiles) && _inflight.Add(fullPath);
        if (cleanupFiles)
        {
            // 清理失败时记录行留在列表：aria2 侧已停，重走删除入口即可对同一行重跑清理；
            // 行先消失会让「移除失败」提示与仍在的残件对不上，错误也失去重试载体
            try
            {
                TryDelete(fullPath);
                // aria2 在 forceRemove 返回之后才把 .aria2 控制文件落盘（供断点续传），
                // 只删一遍会被它重建——短轮询盯着，写回来就再删，连续两轮不在才收手（实测）。
                await WatchDeleteAsync(fullPath + ".aria2").ConfigureAwait(false);
            }
            catch (IOException)
            {
                // 行留在列表就要显一致的错误态：置 Error 也防轮询把活跃行改写成「与引擎失去联系」
                t.Status = DownloadStatus.Error;
                t.ErrorMessage = "다운로드를 중지했지만 로컬 파일을 정리하지 못했습니다.";
                throw new PanException(t.ErrorMessage);
            }
            catch (UnauthorizedAccessException)
            {
                t.Status = DownloadStatus.Error;
                t.ErrorMessage = "다운로드를 중지했습니다. 로컬 파일을 삭제할 권한이 없습니다.";
                throw new PanException(t.ErrorMessage);
            }
            finally
            {
                lock (_gate) _inflight.Remove(fullPath);
            }
        }
        lock (_gate) _tasks.Remove(t);
    }

    private static async Task WatchDeleteAsync(string path)
    {
        for (var round = 0; round < 12; round++)
        {
            TryDelete(path);
            await Task.Delay(220).ConfigureAwait(false);
            if (!File.Exists(path))
            {
                await Task.Delay(220).ConfigureAwait(false);
                if (!File.Exists(path)) return;
            }
        }
        if (File.Exists(path)) throw new IOException();
    }

    private static void TryDelete(string path)
    {
        // forceRemove 之后 aria2 可能还握着句柄，撞锁时短等重试一次；重试耗尽或无删除权限
        // 都上抛交由调用方统一处置——在此吞掉会把「已删净」变成假象，用户无从补救
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
                return;
            }
            catch (IOException) when (attempt == 1) { Thread.Sleep(200); }
        }
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                List<DownloadTask> snapshot;
                lock (_gate) snapshot = _tasks.ToList();
                var active = await _engine.CallAsync("aria2.tellActive").ConfigureAwait(false);
                // waiting/stopped 各取 1000 条：任务多于默认页（100 条）时不丢状态更新
                var waiting = await _engine.CallAsync("aria2.tellWaiting", 0, 1000).ConfigureAwait(false);
                var stopped = await _engine.CallAsync("aria2.tellStopped", 0, 1000).ConfigureAwait(false);
                var byGid = new Dictionary<string, JsonElement>();
                foreach (var el in active.EnumerateArray()) byGid[el.GetProperty("gid").GetString()!] = el;
                foreach (var el in waiting.EnumerateArray()) byGid[el.GetProperty("gid").GetString()!] = el;
                foreach (var el in stopped.EnumerateArray()) byGid[el.GetProperty("gid").GetString()!] = el;

                foreach (var t in snapshot)
                {
                    try
                    {
                        if (t.Gid == null || !byGid.TryGetValue(t.Gid, out var st))
                        {
                            // gid 不在 aria2 三张表里且任务仍处活跃态：引擎重启过或结果被清理，
                            // 置 Error 防任务行冻结在「下载中」；终态行不动
                            if (t.Gid != null && IsActive(t.Status))
                            {
                                try
                                {
                                    var status = await _engine.CallAsync("aria2.tellStatus", t.Gid).ConfigureAwait(false);
                                    UpdateTask(t, status);
                                }
                                catch (PanException)
                                {
                                    t.Status = DownloadStatus.Error;
                                    t.ErrorMessage = "다운로드 엔진에서 작업을 찾을 수 없습니다. 파일을 다시 추가해 주세요.";
                                }
                                TaskUpdated?.Invoke(t);
                            }
                            continue;
                        }
                        UpdateTask(t, st);
                        TaskUpdated?.Invoke(t);
                    }
                    catch (Exception ex)
                    {
                        // 单个任务坏字段只影响该任务，不冻结整轮刷新
                        Debug.WriteLine($"[DownloadManager] 작업 {t.Id} 업데이트 실패 ({ex.GetType().Name})");
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                // 轮询失败（aria2 暂时不可用）下个周期再试；留调试痕迹不静默
                Debug.WriteLine($"[DownloadManager] 다운로드 상태 조회 실패 ({ex.GetType().Name})");
                // 引擎进程死了（CallAsync 连不上即知）：自动拉起，不再整轮空转。
                // 队列是 aria2 内存态，重启后旧 gid 全失效，上面的 gid 失配逻辑会把活跃行转 Error
                // 令牌已取消就不再拉起：正常退出会先停轮询再收引擎，收尾之后复活的 aria2c 无人收尸
                if (!ct.IsCancellationRequested && !_engine.IsAlive)
                {
                    try
                    {
                        lock (_startGate)
                        {
                            if (!ct.IsCancellationRequested && !_engine.IsAlive)
                            {
                                _engine.Dispose();
                                _engine.Start(_lastExePath, _lastConnections, _lastMaxConcurrent);
                                Debug.WriteLine("[DownloadManager] 다운로드 엔진을 다시 시작했습니다.");
                            }
                        }
                    }
                    catch (Exception re) { Debug.WriteLine($"[DownloadManager] 엔진 재시작 실패 ({re.GetType().Name})"); }
                }
            }
            try { await Task.Delay(1000, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
        }
    }

    private static long SafeLong(JsonElement st, string key)
    {
        var v = st.TryGetProperty(key, out var e) ? e.GetString() : null;
        return long.TryParse(v, out var n) ? n : 0;
    }

    private static bool IsActive(DownloadStatus status) =>
        status is DownloadStatus.Queued or DownloadStatus.Downloading or DownloadStatus.Paused;

    private static DownloadStatus ReadStatus(JsonElement st, DownloadStatus fallback) =>
        st.GetProperty("status").GetString() switch
        {
            "active" => DownloadStatus.Downloading,
            "waiting" => DownloadStatus.Queued,
            "paused" => DownloadStatus.Paused,
            "complete" => DownloadStatus.Complete,
            "error" => DownloadStatus.Error,
            "removed" => DownloadStatus.Removed,
            _ => fallback,
        };

    private static int? ReadErrorCode(JsonElement st) =>
        st.TryGetProperty("errorCode", out var value) && value.ValueKind == JsonValueKind.String &&
        int.TryParse(value.GetString(), out var code) ? code : null;

    private static void UpdateTask(DownloadTask t, JsonElement st)
    {
        t.Status = ReadStatus(st, t.Status);
        // aria2 返回字符串数字：坏字段按 0 处理（安全解析，不炸整轮）
        // waiting 阶段总长未探明会回 0：0 值不清掉入队时已知的文件大小，否则尺寸与进度闪归零
        var total = SafeLong(st, "totalLength");
        if (total > 0) t.TotalBytes = total;
        t.CompletedBytes = SafeLong(st, "completedLength");
        t.SpeedBps = SafeLong(st, "downloadSpeed");
        t.EngineErrorCode = ReadErrorCode(st);
        t.ErrorMessage = t.Status == DownloadStatus.Error ? ExplainDownloadError(t.EngineErrorCode) : null;
    }

    // https://aria2.github.io/manual/en/html/aria2c.html#exit-status
    private static string ExplainDownloadError(int? code) => code switch
    {
        2 => "연결 시간이 초과되었습니다.",
        3 or 4 => "서버에서 파일을 찾을 수 없습니다.",
        5 => "다운로드 속도가 너무 낮아 연결이 끊어졌습니다.",
        6 or 19 => "네트워크에 연결할 수 없습니다.",
        8 or 10 => "이 파일의 다운로드를 이어받을 수 없습니다.",
        9 => "디스크 공간이 부족합니다.",
        11 or 13 => "다운로드 폴더에 같은 이름의 항목이 있습니다.",
        14 or 15 or 16 or 17 or 18 => "다운로드 파일이나 폴더를 열거나 저장할 수 없습니다.",
        22 or 23 => "서버가 올바른 다운로드 응답을 반환하지 않았습니다.",
        24 => "다운로드 링크를 인증하지 못했습니다. 파일을 다시 추가해 주세요.",
        29 => "서버가 일시적으로 다운로드를 처리할 수 없습니다.",
        32 => "다운로드 파일의 무결성 검사에 실패했습니다.",
        { } number => $"다운로드에 실패했습니다(aria2 오류 코드 {number}).",
        _ => "다운로드에 실패했습니다.",
    };

    public void Dispose()
    {
        lock (_startGate)
        {
            if (_disposed) return;
            _disposed = true;
            _pollCts?.Cancel();
            _pollCts?.Dispose();
            _engine.Dispose();
        }
    }
}
