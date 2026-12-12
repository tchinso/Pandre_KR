namespace Pandre.Core;

/// <summary>
/// 网盘客户端抽象。P1 范围：配额 / 列表 / 搜索 / 取下载链。
/// P2 扩展：管理（建文件夹/重命名/移动/删除）、转存、分享、离线下载（仅百度）。
/// P2 方法带默认实现（抛 NotSupportedException），客户端按能力覆盖，不影响 P1 已实现方。
/// </summary>
public interface IPanClient : IDisposable
{
    PanProvider Provider { get; }

    /// <summary>是否已附着有效登录态。</summary>
    bool IsAuthenticated { get; }

    /// <summary>附着登录态（扫码结果或凭据存储恢复）。</summary>
    void Attach(PanCredential credential);

    /// <summary>解除会话：清空内存会话态（退出登录/会话过期用），调用后 IsAuthenticated 为 false。磁盘凭据由凭据存储负责。</summary>
    void Detach();

    /// <summary>저장에 사용할 현재 세션 쿠키를 반환합니다.</summary>
    string? ExportCookie();

    Task<PanAccountInfo> GetAccountAsync(CancellationToken ct = default);

    /// <summary>列目录。dir=null 表示根目录。</summary>
    Task<IReadOnlyList<PanFile>> ListAsync(PanFile? dir, CancellationToken ct = default);

    Task<IReadOnlyList<PanFile>> SearchAsync(string keyword, CancellationToken ct = default);

    /// <summary>取下载链。链接有时效，应取得后立即交给下载器。</summary>
    Task<IReadOnlyList<PanDownloadLink>> GetDownloadLinksAsync(IReadOnlyList<PanFile> files, CancellationToken ct = default);

    // ============ P2：管理与分享（默认抛 NotSupported，客户端按能力覆盖） ============

    /// <summary>新建文件夹，返回新目录。dir=null 表示根目录。</summary>
    Task<PanFile> CreateFolderAsync(PanFile? dir, string name, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task RenameAsync(PanFile file, string newName, CancellationToken ct = default) =>
        throw new NotSupportedException();

    /// <summary>移动到目标目录（targetDir=null 表示根目录）。</summary>
    Task MoveAsync(IReadOnlyList<PanFile> files, PanFile? targetDir, CancellationToken ct = default) =>
        throw new NotSupportedException();

    /// <summary>파일을 대상 폴더로 복사합니다. targetDir이 null이면 루트에 복사합니다.</summary>
    Task CopyAsync(IReadOnlyList<PanFile> files, PanFile? targetDir, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task DeleteAsync(IReadOnlyList<PanFile> files, CancellationToken ct = default) =>
        throw new NotSupportedException();

    /// <summary>转存外部分享链接到目标目录（targetDir=null 表示根目录）。</summary>
    Task<PanSaveShareResult> SaveShareAsync(string shareUrl, string? passcode, PanFile? targetDir, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<IReadOnlyList<PanShare>> ListSharesAsync(CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<PanShare> CreateShareAsync(PanShareOptions options, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task DeleteSharesAsync(IReadOnlyList<string> shareIds, CancellationToken ct = default) =>
        throw new NotSupportedException();

    /// <summary>离线下载（仅百度支持）。</summary>
    Task<PanOfflineTask> AddOfflineTaskAsync(string sourceUrl, PanFile? saveDir, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<IReadOnlyList<PanOfflineTask>> ListOfflineTasksAsync(CancellationToken ct = default) =>
        throw new NotSupportedException();

    /// <summary>
    /// 上传本地文件到目标目录（targetDir=null 表示根目录）。
    /// precreate로 업로드를 준비하고, 필요한 경우 superfile2로 조각을 전송한 후 create로 병합합니다.
    /// </summary>
    Task<PanUploadResult> UploadAsync(
        string localPath, PanFile? targetDir,
        IProgress<PanUploadProgress>? progress = null, CancellationToken ct = default) =>
        throw new NotSupportedException();
}

/// <summary>一次扫码登录会话：先取二维码展示，再轮询等待确认。</summary>
public interface IQrLoginFlow : IDisposable
{
    PanProvider Provider { get; }

    Task<QrCodePayload> GetQrCodeAsync(CancellationToken ct = default);

    /// <summary>확인, 만료 또는 취소까지 대기하고 progress를 통해 QR 로그인 상태를 알립니다.</summary>
    Task<PanCredential> WaitAsync(IProgress<QrLoginState>? progress = null, CancellationToken ct = default);
}
