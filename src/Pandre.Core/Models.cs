using System.Text.Json;

namespace Pandre.Core;

public enum PanProvider
{
    Baidu = 0,
}

/// <summary>바이두 넷디스크 파일 또는 폴더. Id는 서버의 fs_id이고 Path는 전체 경로입니다.</summary>
public sealed record PanFile(
    string Id,
    string Path,
    string Name,
    long Size,
    bool IsDirectory,
    DateTimeOffset? ModifiedAt,
    string? ThumbnailUrl,
    PanProvider Provider);

/// <summary>账号配额与显示信息。</summary>
public sealed record PanAccountInfo(
    string? Nickname,
    long TotalBytes,
    long UsedBytes,
    string? MemberNote);

/// <summary>一条可直接交给下载器的下载链（含必备请求头与保守过期时刻）。</summary>
public sealed record PanDownloadLink(
    PanFile File,
    string Url,
    IReadOnlyDictionary<string, string> Headers,
    DateTimeOffset ExpiresAt);

/// <summary>바이두 넷디스크 오류. Code는 서버가 반환한 오류 코드입니다.</summary>
public sealed class PanException(string message, long? code = null) : Exception(message)
{
    public long? Code { get; } = code;

    /// <summary>
    /// 로그인 만료를 의미하는 공통 오류 코드입니다. 공유 저장에서의 -4는 해당 단계에서 따로 처리합니다.
    /// </summary>
    public bool IsAuthExpired => Code is -6 or 110;

    public static string Describe(Exception error) => error switch
    {
        PanException serverError => serverError.Message,
        HttpRequestException { StatusCode: { } status } => $"서버 요청에 실패했습니다(HTTP {(int)status}).",
        HttpRequestException => "서버에 연결할 수 없습니다. 네트워크 연결을 확인해 주세요.",
        OperationCanceledException => "요청이 취소되었거나 응답 시간이 초과되었습니다.",
        JsonException or KeyNotFoundException => "서버 응답 형식이 올바르지 않습니다.",
        FileNotFoundException => "로컬 파일을 찾을 수 없습니다.",
        DirectoryNotFoundException => "로컬 폴더를 찾을 수 없습니다.",
        UnauthorizedAccessException => "파일이나 폴더에 접근할 권한이 없습니다.",
        IOException => "파일을 읽거나 쓸 수 없습니다.",
        _ => "처리 중 오류가 발생했습니다.",
    };
}

/// <summary>扫码登录状态机。</summary>
public enum QrLoginState
{
    Waiting,
    Scanned,
    Confirmed,
    Expired,
    Failed,
}

/// <summary>QR 코드 이미지와 스캔 안내입니다.</summary>
public sealed record QrCodePayload(byte[] ImagePng, string Hint);

// ============ P2：管理与分享 ============

/// <summary>转存一份外部分享链接到自己网盘的结果。</summary>
public sealed record PanSaveShareResult(
    string SavedToDirName,
    int SavedCount,
    int SkippedInvalid = 0);

/// <summary>一条分享记录（我的分享列表项）。</summary>
public sealed record PanShare(
    string ShareId,
    string ShareUrl,
    string Title,
    string? Passcode,
    long FileCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    PanProvider Provider);

/// <summary>创建分享的参数。</summary>
public sealed record PanShareOptions(
    IReadOnlyList<PanFile> Files,
    string Title,
    /// <summary>유효 기간(일). 0이면 영구입니다.</summary>
    int ExpireDays,
    /// <summary>4자리 공유 암호. 지정하지 않으면 임의로 생성합니다.</summary>
    string? Passcode);

/// <summary>离线下载任务。</summary>
public sealed record PanOfflineTask(
    string TaskId,
    string Name,
    long SizeBytes,
    long FinishedBytes,
    /// <summary>0成功/1进行中/2系统错误/3资源不存在/4超时/5失败/6空间不足/7取消。</summary>
    int Status,
    string SavePath,
    string SourceUrl,
    PanProvider Provider);

// ============ P2：上传 ============

/// <summary>上传进度上报。</summary>
public readonly record struct PanUploadProgress(
    long TotalBytes,
    long DoneBytes,
    int TotalParts,
    int DoneParts,
    string Phase);

/// <summary>上传结果。Rapid=true 表示秒传命中（未走真实分片传输）。</summary>
public sealed record PanUploadResult(
    bool Rapid,
    PanFile File);
