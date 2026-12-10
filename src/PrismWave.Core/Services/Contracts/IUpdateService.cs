namespace PrismWave_WinUI.Services.Contracts;

public interface IUpdateService
{
    string CurrentVersion { get; }
    Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default);
}

public enum UpdateCheckStatus { UpToDate, UpdateAvailable, Failed }

public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    string CurrentVersion,
    string? LatestVersion = null,
    string? DownloadUrl = null,
    string? ReleaseNotesUrl = null,
    string? Error = null)
{
    public bool HasUpdate => Status == UpdateCheckStatus.UpdateAvailable;
    public bool Succeeded => Status != UpdateCheckStatus.Failed;
}
