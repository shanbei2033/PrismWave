namespace PrismWave_WinUI.Services.Contracts;

public interface IUpdateService
{
    string CurrentVersion { get; }
    Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default);
}

public enum UpdateCheckStatus { UpToDate, UpdateAvailable, Failed }

public sealed record UpdatePatch(string Url, long Size, string Sha256);

public interface IIncrementalUpdateService
{
    Task PrepareAsync(UpdateCheckResult release, IProgress<int> progress, CancellationToken token);
    Task StartInstallerAsync(UpdateCheckResult release, CancellationToken token);
}

public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    string CurrentVersion,
    string? LatestVersion = null,
    string? DownloadUrl = null,
    string? ReleaseNotesUrl = null,
    string? Error = null,
    UpdatePatch? Patch = null)
{
    public bool HasUpdate => Status == UpdateCheckStatus.UpdateAvailable;
    public bool Succeeded => Status != UpdateCheckStatus.Failed;
}
