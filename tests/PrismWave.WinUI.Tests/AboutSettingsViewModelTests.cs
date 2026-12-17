using System.Text.Json;
using PrismWave_WinUI.Infrastructure.Persistence;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using PrismWave_WinUI.ViewModels.Settings;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class AboutSettingsViewModelTests
{
    [Fact]
    public async Task DismissingPersistsIgnoredVersionAndFutureVersionsStillNotify()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"PrismWave.AboutTests.{Guid.NewGuid():N}");
        var file = Path.Combine(directory, "settings.json");
        try
        {
            var settings = new SettingsService(new FlutterPreferencesMigrationService(), file);
            var update = new UpdateStub("2.1.0");
            var firstLaunch = new AboutSettingsViewModel(settings, update, new ImmediateDispatcher());
            await firstLaunch.CheckAtStartupAsync();
            Assert.True(firstLaunch.IsUpdateNotificationVisible);
            await firstLaunch.DismissUpdateAsync();
            Assert.False(firstLaunch.IsUpdateNotificationVisible);
            var restored = new SettingsService(new FlutterPreferencesMigrationService(), file);
            Assert.Equal("2.1.0", restored.Current.IgnoredUpdateVersion);
            var secondLaunch = new AboutSettingsViewModel(restored, update, new ImmediateDispatcher());
            await secondLaunch.CheckAtStartupAsync();
            Assert.False(secondLaunch.IsUpdateNotificationVisible);
            await secondLaunch.CheckManuallyAsync();
            Assert.True(secondLaunch.HasUpdate);
            Assert.Equal(secondLaunch.Text.NewVersionAvailable("2.1.0"), secondLaunch.UpdateStatusText);
            var thirdLaunch = new AboutSettingsViewModel(restored, new UpdateStub("2.2.0"), new ImmediateDispatcher());
            await thirdLaunch.CheckAtStartupAsync();
            Assert.True(thirdLaunch.IsUpdateNotificationVisible);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task DisabledAutoCheckIsSavedAndDoesNotBlockManualChecks()
    {
        var settings = new MemorySettings();
        var update = new UpdateStub("2.1.0");
        var vm = new AboutSettingsViewModel(settings, update, new ImmediateDispatcher());
        Assert.True(vm.AutoCheckUpdate);
        vm.AutoCheckUpdate = false;
        Assert.False(settings.Current.AutoCheckUpdate);
        await vm.CheckAtStartupAsync();
        Assert.Equal(0, update.Calls);
        await vm.CheckManuallyAsync();
        Assert.Equal(1, update.Calls);
        Assert.True(vm.HasUpdate);
        Assert.False(vm.IsUpdateNotificationVisible);
    }

    [Fact]
    public async Task StartupChecksOnlyOnceAndSwitchingOffHidesTheReminder()
    {
        var settings = new MemorySettings();
        var update = new UpdateStub("2.1.0");
        var vm = new AboutSettingsViewModel(settings, update, new ImmediateDispatcher());
        await vm.CheckAtStartupAsync();
        await vm.CheckAtStartupAsync();
        Assert.Equal(1, update.Calls);
        Assert.True(vm.IsUpdateNotificationVisible);
        vm.AutoCheckUpdate = false;
        Assert.False(vm.IsUpdateNotificationVisible);
        Assert.Empty(settings.Current.IgnoredUpdateVersion);
    }

    [Fact]
    public async Task ManualCheckBusyStatePreventsDuplicateRequests()
    {
        var completion = new TaskCompletionSource<UpdateCheckResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var update = new DeferredUpdate(completion.Task);
        var vm = new AboutSettingsViewModel(new MemorySettings(), update, new ImmediateDispatcher());
        var pending = vm.CheckManuallyAsync();
        Assert.True(vm.IsCheckingUpdate);
        Assert.False(vm.CheckUpdateCommand.CanExecute(null));
        await vm.CheckManuallyAsync();
        Assert.Equal(1, update.Calls);
        completion.SetResult(new UpdateCheckResult(UpdateCheckStatus.UpToDate, "2.0.0", "2.0.0"));
        await pending;
        Assert.False(vm.IsCheckingUpdate);
        Assert.True(vm.CheckUpdateCommand.CanExecute(null));
        Assert.Equal(vm.Text.UpdateUpToDate, vm.UpdateStatusText);
    }

    [Fact]
    public async Task SwitchingLanguageRefreshesAboutStatusAndNotificationText()
    {
        var settings = new MemorySettings();
        var vm = new AboutSettingsViewModel(settings, new UpdateStub("2.1.0"), new ImmediateDispatcher());
        await vm.CheckAtStartupAsync();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        await settings.SaveAsync(settings.Current with { Language = "en-US" });
        Assert.Equal("About", vm.Text.AboutTab);
        Assert.Equal("Version 2.1.0 is available.", vm.UpdateStatusText);
        Assert.Contains("You’re using 2.0.0.", vm.UpdateNotificationMessage);
        Assert.Contains(nameof(vm.Text), changed);
        Assert.Contains(nameof(vm.UpdateNotificationMessage), changed);
        await settings.SaveAsync(settings.Current with { Language = "zh-TW" });
        Assert.Equal("關於", vm.Text.AboutTab);
        Assert.Contains("已發佈", vm.UpdateNotificationMessage);
    }

    [Fact]
    public async Task ManualUpdateOpensTheReleasePageWhenNoCompatibleAssetExists()
    {
        string? opened = null;
        var vm = new AboutSettingsViewModel(new MemorySettings(), new UpdateStub("2.1.0"), new ImmediateDispatcher(), url => opened = url);
        await vm.CheckManuallyAsync();
        Assert.True(vm.DownloadUpdateCommand.CanExecute(null));
        vm.DownloadUpdateCommand.Execute(null);
        Assert.Equal("https://github.com/shanbei2033/PrismWave/releases/tag/v2.1.0", opened);
    }

    [Fact]
    public async Task NetworkFailureHasRetryStateAndNeverShowsAnUpdateReminder()
    {
        var result = new UpdateCheckResult(UpdateCheckStatus.Failed, "2.0.0", Error: "offline");
        var vm = new AboutSettingsViewModel(new MemorySettings(), new DeferredUpdate(Task.FromResult(result)), new ImmediateDispatcher());
        await vm.CheckAtStartupAsync();
        Assert.Equal(vm.Text.UpdateFailed, vm.UpdateStatusText);
        Assert.False(vm.IsUpdateNotificationVisible);
        Assert.False(vm.DownloadUpdateCommand.CanExecute(null));
        Assert.True(vm.CheckUpdateCommand.CanExecute(null));
    }

    [Fact]
    public void OlderSettingsWithoutUpdateFieldsUseEnabledDefault()
    {
        var original = new MemorySettings().Current;
        var json = JsonSerializer.SerializeToNode(original)!;
        json.AsObject().Remove(nameof(SettingsSnapshot.AutoCheckUpdate));
        json.AsObject().Remove(nameof(SettingsSnapshot.IgnoredUpdateVersion));
        var loaded = json.Deserialize<SettingsSnapshot>()!;
        Assert.True(loaded.AutoCheckUpdate);
        Assert.Equal("", loaded.IgnoredUpdateVersion);
    }

    [Fact]
    public async Task PatchCanBeCancelledAndRetriedAndOnlyClosesAfterExplicitRestart()
    {
        var updater = new PatchStub();
        var exits = 0;
        string? opened = null;
        var vm = new AboutSettingsViewModel(new MemorySettings(), updater, new ImmediateDispatcher(), url => opened = url, () => exits++);
        await vm.CheckManuallyAsync();
        var download = vm.DownloadUpdateCommand.ExecuteAsync(null);
        Assert.True(vm.IsDownloading);
        Assert.False(vm.CheckUpdateCommand.CanExecute(null));
        await vm.CheckManuallyAsync();
        Assert.Equal(1, updater.Checks);
        vm.CancelDownloadCommand.Execute(null);
        await download;
        Assert.False(vm.IsDownloading);
        Assert.True(vm.ShowFullUpdate);
        vm.FullUpdateCommand.Execute(null);
        Assert.Equal("https://example.org/full.exe", opened);
        await vm.DownloadUpdateCommand.ExecuteAsync(null);
        Assert.Equal(vm.Text.PatchFailed, vm.UpdateStatusText);
        await vm.DownloadUpdateCommand.ExecuteAsync(null);
        Assert.Equal(vm.Text.RestartUpdate, vm.DownloadButtonText);
        Assert.Equal(0, updater.Starts);
        await vm.DownloadUpdateCommand.ExecuteAsync(null);
        Assert.Equal(0, exits);
        Assert.Equal(vm.Text.RestartUpdate, vm.DownloadButtonText);
        await vm.DownloadUpdateCommand.ExecuteAsync(null);
        Assert.Equal(1, exits);
        Assert.Equal(2, updater.Starts);
    }

    private sealed class PatchStub : IUpdateService, IIncrementalUpdateService
    {
        public string CurrentVersion => "2.4.0";
        public int Checks, Starts;
        private int _downloads;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
        {
            Checks++;
            return Task.FromResult(new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, CurrentVersion, "2.5.0",
                "https://example.org/full.exe", Patch: new UpdatePatch("patch", 1234, "hash")));
        }
        public Task PrepareAsync(UpdateCheckResult release, IProgress<int> progress, CancellationToken token) => ++_downloads switch
        {
            1 => Task.Delay(Timeout.Infinite, token),
            2 => throw new HttpRequestException(),
            _ => Task.CompletedTask
        };
        public Task StartInstallerAsync(UpdateCheckResult release, CancellationToken token) =>
            ++Starts == 1 ? throw new System.ComponentModel.Win32Exception(1223) : Task.CompletedTask;
    }

    private sealed class UpdateStub(string version) : IUpdateService
    {
        public string CurrentVersion => "2.0.0";
        public int Calls { get; private set; }
        public Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, CurrentVersion, version,
                ReleaseNotesUrl: "https://github.com/shanbei2033/PrismWave/releases/tag/v" + version));
        }
    }

    private sealed class DeferredUpdate(Task<UpdateCheckResult> task) : IUpdateService
    {
        public string CurrentVersion => "2.0.0";
        public int Calls { get; private set; }
        public Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default) { Calls++; return task; }
    }

    private sealed class MemorySettings : ISettingsService
    {
        public SettingsSnapshot Current { get; private set; } = SettingsService.CreateFromMigration(new FlutterPreferencesMigrationResult(
            "", false, 0, DateTimeOffset.UtcNow, new Dictionary<string, object?>()));
        public event EventHandler? SettingsChanged;
        public Task SaveAsync(SettingsSnapshot snapshot) { Current = snapshot; SettingsChanged?.Invoke(this, EventArgs.Empty); return Task.CompletedTask; }
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public bool HasThreadAccess => true;
        public void Enqueue(Action action) => action();
        public IUiDispatcherTimer CreateTimer(TimeSpan interval) => throw new NotSupportedException();
    }
}
