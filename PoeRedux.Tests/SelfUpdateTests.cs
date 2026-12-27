using PoeRedux.Services;
using PoeRedux.ViewModels;
using System.Diagnostics;
using System.Net;
using System.Text;
using Xunit;

namespace PoeRedux.Tests;

/// <summary>The app replaces itself with a newer version. The SU rules are in docs/product/parts.</summary>
public sealed class SelfUpdateTests : IDisposable
{
    private const string Owner = "owner", Repo = "repo";
    private static readonly byte[] NewProgram = Encoding.UTF8.GetBytes("the new program");
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("poeredux-update-");
    private readonly string _exe;
    private readonly List<string> _started = [];

    public SelfUpdateTests()
    {
        _exe = Path.Combine(_folder.FullName, "PoeRedux.exe");
        File.WriteAllText(_exe, "the old program");
        BackupStore.BackupDirectory = Path.Combine(_folder.FullName, "data", "Backups");
        AppSettings.FilePath = Path.Combine(_folder.FullName, "data", "settings.json");
        RunLog.LogDirectory = Path.Combine(_folder.FullName, "data", "Logs");
    }

    public void Dispose() => _folder.Delete(true);

    private static UpdateFile FileOf(byte[] program) => new("https://example.invalid/PoeRedux.exe", program.Length, BackupStore.Hash(program).ToUpperInvariant());

    private AppUpdater Updater(Func<HttpResponseMessage> answer, Action<string>? start = null) =>
        new(_exe, new HttpClient(new Server(answer)), start ?? _started.Add);

    private static HttpResponseMessage Ok(byte[] content) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };

    private string[] Programs() => _folder.GetFiles().Select(f => f.Name).Order(StringComparer.Ordinal).ToArray();

    private static string Release(string tag = "v1.3.0", string? name = null, string? url = null, string? digest = null, string size = "23000000", string pre = "false")
    {
        name ??= $"PoeRedux-{tag}-win-x64.exe";
        url ??= $"https://github.com/{Owner}/{Repo}/releases/download/{tag}/{name}";
        digest ??= "\"sha256:" + new string('a', 64) + "\"";
        return $$"""{"tag_name":"{{tag}}","html_url":"https://github.com/page","prerelease":{{pre}},"assets":[{"name":"other.txt","size":1},{"name":"{{name}}","size":{{size}},"digest":{{digest}},"browser_download_url":"{{url}}"}]}""";
    }

    private static GitHubUpdateChecker.UpdateInfo? Read(string json) => GitHubUpdateChecker.Read(json, "v1.2.4", Owner, Repo);

    // ReleaseWindowTests gives the release exe these answers on Windows. Here everybody can see that the app takes them.
    [Theory, InlineData(true), InlineData(false)]
    public async Task The_stand_in_gives_a_release_that_can_be_installed(bool server)
    {
        using var releases = new FakeReleases { Tag = "v1.3.0", Program = NewProgram, OnServer = server };
        using var http = new HttpClient(new HttpClientHandler
        {
            Proxy = new WebProxy(releases.Proxy),
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) => certificate!.Thumbprint == releases.Certificate.Thumbprint,
        });
        var file = (await GitHubUpdateChecker.CheckForUpdatesAsync(http, GitHubUpdateChecker.Owner, GitHubUpdateChecker.Repository, "v1.2.4"))!.File!;
        Assert.StartsWith(server ? GitHubUpdateChecker.UpdateServer : "https://github.com/", file.Url, StringComparison.Ordinal);
        var updater = new AppUpdater(_exe, http, _started.Add);

        releases.Sent = [.. NewProgram.Reverse()];
        await Assert.ThrowsAsync<InvalidDataException>(() => updater.DownloadAsync(file, cancel: TestContext.Current.CancellationToken));
        releases.Sent = null;
        await updater.DownloadAsync(file, cancel: TestContext.Current.CancellationToken);
        updater.ReplaceAndStart();

        Assert.Equal(NewProgram, File.ReadAllBytes(_exe));
        Assert.Equal([_exe], _started);
    }

    [Fact]
    public void A_newer_release_is_offered_with_its_file() // SU-1, SU-2
    {
        var update = Read(Release())!;

        Assert.True(update.IsUpdateAvailable);
        Assert.Equal(new UpdateFile($"https://github.com/{Owner}/{Repo}/releases/download/v1.3.0/PoeRedux-v1.3.0-win-x64.exe", 23000000, new string('A', 64)), update.File);
    }

    [Theory]
    [InlineData("v1.2.4")]
    [InlineData("v1.2.3")]
    [InlineData("nonsense")]
    public void The_same_or_an_older_version_is_not(string tag) => Assert.False(Read(Release(tag))!.IsUpdateAvailable); // SU-1

    [Fact]
    public void A_file_that_is_not_as_expected_is_never_installed() // SU-2: the page is offered instead
    {
        string[] releases =
        [
            Release(name: "PoeRedux.exe"),
            Release(url: "https://example.com/PoeRedux-v1.3.0-win-x64.exe"),
            Release(url: "https://github.com/other/repo/releases/download/v1.3.0/PoeRedux-v1.3.0-win-x64.exe"),
            Release(url: "http://github.com/owner/repo/releases/download/v1.3.0/PoeRedux-v1.3.0-win-x64.exe"),
            Release(digest: "null"),
            Release(digest: "\"sha256:abc\""),
            Release(digest: "\"md5:" + new string('a', 64) + "\""),
            Release(size: "0"),
            Release(size: "999999999999"),
            """{"tag_name":"v1.3.0","html_url":"https://github.com/page"}""",
        ];
        Assert.All(releases, r =>
        {
            var update = Read(r)!;
            Assert.True(update.IsUpdateAvailable);
            Assert.Null(update.File);
            Assert.Equal("https://github.com/page", update.DownloadUrl);
        });
        Assert.Null(Read(Release(pre: "true")));
        Assert.Null(Read("not json"));
    }

    private const string ServerFile = "https://poeredux.fungamingvn.shop/download/v1.3.0/PoeRedux-v1.3.0-win-x64.exe";
    private const string GitHubFile = $"https://github.com/{Owner}/{Repo}/releases/download/v1.3.0/PoeRedux-v1.3.0-win-x64.exe";

    [Fact]
    public void Each_source_offers_only_its_own_files() // SU-2
    {
        var server = GitHubUpdateChecker.Read(Release(url: ServerFile), "v1.2.4", GitHubUpdateChecker.ServerDownloads)!;
        Assert.Equal(ServerFile, server.File?.Url);

        Assert.Null(GitHubUpdateChecker.Read(Release(url: GitHubFile), "v1.2.4", GitHubUpdateChecker.ServerDownloads)!.File);
        Assert.Null(Read(Release(url: ServerFile))!.File);
        Assert.Null(GitHubUpdateChecker.Read(Release(url: "http://poeredux.fungamingvn.shop/download/v1.3.0/PoeRedux-v1.3.0-win-x64.exe"), "v1.2.4", GitHubUpdateChecker.ServerDownloads)!.File);
    }

    private const string OnServer = "https://poeredux.fungamingvn.shop/download/", OnGitHub = $"https://github.com/{Owner}/{Repo}/releases/download/";

    private static HttpResponseMessage Published(string downloads, string tag, char hash = 'a') => new(HttpStatusCode.OK)
        { Content = new StringContent(Release(tag, url: $"{downloads}{tag}/PoeRedux-{tag}-win-x64.exe", digest: "\"sha256:" + new string(hash, 64) + "\"")) };

    private static Task<GitHubUpdateChecker.UpdateInfo?> Check(Func<Task<HttpResponseMessage>> server, Func<Task<HttpResponseMessage>> gitHub, TimeSpan? patience = null) =>
        GitHubUpdateChecker.CheckForUpdatesAsync(new HttpClient(new Router((request, cancel) => request.RequestUri!.ToString() switch
        {
            "https://poeredux.fungamingvn.shop/v1/releases/latest" => server().WaitAsync(cancel),
            $"https://api.github.com/repos/{Owner}/{Repo}/releases/latest" => gitHub().WaitAsync(cancel),
            var url => throw new HttpRequestException(url),
        })), Owner, Repo, "v1.2.4", patience);

    [Theory]
    [InlineData("v1.3.0", "v1.3.0", OnServer, "v1.3.0")]
    [InlineData("v1.3.1", "v1.3.0", OnServer, "v1.3.1")]
    [InlineData("v1.3.0", "v1.3.1", OnGitHub, "v1.3.1")]
    [InlineData("v1.2.4", "v1.10.0", OnGitHub, "v1.10.0")] // published only on GitHub: the server still has the version that runs
    [InlineData(null, "v1.3.0", OnGitHub, "v1.3.0")] // no release there yet
    [InlineData("v1.3.0", null, OnServer, "v1.3.0")]
    public async Task The_newer_answer_counts(string? server, string? gitHub, string downloads, string latest) // SU-1
    {
        static Task<HttpResponseMessage> Answer(string downloads, string? tag) =>
            Task.FromResult(tag is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : Published(downloads, tag));

        var update = (await Check(() => Answer(OnServer, server), () => Answer(OnGitHub, gitHub)))!;

        Assert.Equal((true, latest), (update.IsUpdateAvailable, update.LatestVersion));
        Assert.Equal($"{downloads}{latest}/PoeRedux-{latest}-win-x64.exe", update.File?.Url);
    }

    [Fact]
    public async Task Two_files_of_one_version_that_differ_are_not_installed() // SU-2
    {
        var update = (await Check(() => Task.FromResult(Published(OnServer, "v1.3.0", 'b')), () => Task.FromResult(Published(OnGitHub, "v1.3.0"))))!;

        Assert.True(update.IsUpdateAvailable);
        Assert.Null(update.File);
        Assert.Equal("https://github.com/page", update.DownloadUrl);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task One_that_does_not_answer_does_not_hold_back_the_other(bool serverHangs) // SU-1
    {
        var never = new TaskCompletionSource<HttpResponseMessage>().Task;
        var clock = Stopwatch.StartNew();

        var update = await Check(() => serverHangs ? never : Task.FromResult(Published(OnServer, "v1.3.0")),
            () => serverHangs ? Task.FromResult(Published(OnGitHub, "v1.3.0")) : never, TimeSpan.FromMilliseconds(50));

        Assert.StartsWith(serverHangs ? OnGitHub : OnServer, update?.File?.Url, StringComparison.Ordinal);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), clock.Elapsed.ToString());
    }

    [Fact]
    public async Task No_answer_from_either_means_no_update() // SU-1
    {
        var http = new HttpClient(new Router((_, _) => throw new HttpRequestException("offline")));
        Assert.Null(await GitHubUpdateChecker.CheckForUpdatesAsync(http, Owner, Repo, "v1.2.4"));
    }

    [Fact]
    public void The_app_tells_the_server_its_version() => // SU-10
        Assert.Matches(@"^PoeRedux/\d+\.\d+\.\d+$", GitHubUpdateChecker.Http.DefaultRequestHeaders.UserAgent.ToString());

    [Fact]
    public async Task The_new_program_takes_the_name_of_the_old_one() // SU-3, SU-5
    {
        var updater = Updater(() => Ok(NewProgram));

        await updater.DownloadAsync(FileOf(NewProgram), cancel: TestContext.Current.CancellationToken);
        Assert.Equal("the old program", File.ReadAllText(_exe));
        updater.ReplaceAndStart();

        Assert.Equal(NewProgram, File.ReadAllBytes(_exe));
        Assert.Equal([_exe], _started);
        Assert.Equal(["PoeRedux.exe", "PoeRedux.exe.old"], Programs());
        Assert.True(await updater.CleanUpAsync());
        Assert.Equal(["PoeRedux.exe"], Programs());
        Assert.False(await updater.CleanUpAsync());
    }

    [Theory]
    [InlineData("the bad program")] // same length, other bytes
    [InlineData("short")]
    [InlineData("much longer than the release says")]
    public async Task A_wrong_download_is_thrown_away(string content) // SU-3
    {
        var updater = Updater(() => Ok(Encoding.UTF8.GetBytes(content)));

        await Assert.ThrowsAsync<InvalidDataException>(() => updater.DownloadAsync(FileOf(NewProgram), cancel: TestContext.Current.CancellationToken));

        Assert.Equal(["PoeRedux.exe"], Programs());
        Assert.Equal("the old program", File.ReadAllText(_exe));
    }

    [Fact]
    public async Task A_virus_scanner_that_holds_the_download_is_waited_for() // SU-5
    {
        var updater = Updater(() => Ok(NewProgram));
        await updater.DownloadAsync(FileOf(NewProgram), cancel: TestContext.Current.CancellationToken);

        var replacing = Task.CompletedTask;
        if (OperatingSystem.IsWindows())
        {
            using var held = File.OpenRead(_exe + ".new");
            replacing = Task.Run(updater.ReplaceAndStart, TestContext.Current.CancellationToken);
            await Task.Delay(400, TestContext.Current.CancellationToken);
            Assert.False(replacing.IsCompleted);
        }
        else // an open file can be renamed there, but not one in a folder that nobody may change
        {
            var mode = File.GetUnixFileMode(_folder.FullName);
            File.SetUnixFileMode(_folder.FullName, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            replacing = Task.Run(updater.ReplaceAndStart, TestContext.Current.CancellationToken);
            await Task.Delay(400, TestContext.Current.CancellationToken);
            File.SetUnixFileMode(_folder.FullName, mode);
        }
        await replacing;

        Assert.Equal(NewProgram, File.ReadAllBytes(_exe));
        Assert.Equal([_exe], _started);
    }

    [Fact]
    public async Task A_program_that_does_not_start_is_taken_back() // SU-5
    {
        var updater = Updater(() => Ok(NewProgram), _ => throw new InvalidOperationException("blocked"));
        await updater.DownloadAsync(FileOf(NewProgram), cancel: TestContext.Current.CancellationToken);

        Assert.Throws<InvalidOperationException>(updater.ReplaceAndStart);

        Assert.Equal("the old program", File.ReadAllText(_exe));
        Assert.Equal(["PoeRedux.exe"], Programs());
    }

    [Fact]
    public async Task A_running_program_can_be_replaced() // SU-5, only Windows locks a running exe
    {
        if (!OperatingSystem.IsWindows())
            return;
        File.Copy(Path.Combine(System.Environment.SystemDirectory, "PING.EXE"), _exe, true);
        using var running = Process.Start(new ProcessStartInfo(_exe, "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            Assert.ThrowsAny<Exception>(() => File.WriteAllText(_exe, "")); // the reason for the renaming
            var updater = Updater(() => Ok(NewProgram));
            await updater.DownloadAsync(FileOf(NewProgram), cancel: TestContext.Current.CancellationToken);
            updater.ReplaceAndStart();
            Assert.False(running.HasExited);
            Assert.Equal(NewProgram, File.ReadAllBytes(_exe));

            var cleaning = updater.CleanUpAsync(); // it waits for the old program to close
            Assert.False(cleaning.IsCompleted);
            running.Kill();
            Assert.True(await cleaning);
            Assert.Equal(["PoeRedux.exe"], Programs());
        }
        finally
        {
            if (!running.HasExited)
                running.Kill();
            running.WaitForExit();
        }
    }

    private MainWindowViewModel Window(AppUpdater? updater, FakeWindow window, UpdateFile? file)
    {
        var vm = new MainWindowViewModel(checkForUpdate: false, updater: updater) { Window = window };
        vm.OfferUpdate(new GitHubUpdateChecker.UpdateInfo(true, "v1.3.0", "v1.2.4", "https://github.com/page", file));
        Assert.Equal("Update 1.3.0", vm.UpdateText);
        return vm;
    }

    [Fact]
    public async Task One_click_and_a_yes_install_it() // SU-4, SU-6
    {
        var window = new FakeWindow(true);
        window.OnSave = () => Assert.Empty(_started); // the new program reads what is saved here
        var vm = Window(Updater(() => Ok(NewProgram)), window, FileOf(NewProgram));

        await vm.UpdateCommand.ExecuteAsync(null);

        Assert.Equal((1, 1, 1), (window.Saved, _started.Count, window.Closed));
        Assert.Empty(window.Pages);
        Assert.Equal(NewProgram, File.ReadAllBytes(_exe));
        Assert.False(vm.IsBusy); // or the window would refuse to close
    }

    [Fact]
    public async Task Nothing_happens_without_a_yes() // SU-4
    {
        var window = new FakeWindow(false);
        var vm = Window(Updater(() => throw new InvalidOperationException("nothing may be downloaded")), window, FileOf(NewProgram));

        await vm.UpdateCommand.ExecuteAsync(null);

        Assert.Equal((0, 0), (window.Closed, _started.Count));
        Assert.Equal(["PoeRedux.exe"], Programs());
        Assert.Null(vm.Notice);
    }

    [Theory]
    [InlineData("damaged", "The download was damaged")]
    [InlineData("offline", "The download did not finish")]
    [InlineData("missing", "The download did not finish")]
    [InlineData("blocked", "Windows does not let PoeRedux change its own folder")]
    public async Task A_failed_update_leaves_this_version_and_opens_the_page(string fault, string text) // SU-7
    {
        var window = new FakeWindow(true);
        var updater = Updater(() => fault switch
        {
            "damaged" => Ok(Encoding.UTF8.GetBytes("the bad program")),
            "offline" => throw new HttpRequestException("no network"),
            "missing" => new HttpResponseMessage(HttpStatusCode.NotFound),
            _ => Ok(NewProgram),
        }, _ => throw new UnauthorizedAccessException());
        var vm = Window(updater, window, FileOf(NewProgram));

        await vm.UpdateCommand.ExecuteAsync(null);

        Assert.Equal($"{text}. This version still works. Try again, or get 1.3.0 from the page that opened", vm.StatusText);
        Assert.Equal(0, window.Closed);
        Assert.Equal(["https://github.com/page"], window.Pages);
        Assert.Equal("the old program", File.ReadAllText(_exe));
        Assert.Equal(["PoeRedux.exe"], Programs());
        Assert.True(vm.UpdateCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(true)] // a release without a file that can be checked
    [InlineData(false)] // a debug build
    public async Task Otherwise_the_button_opens_the_page(bool canInstall) // SU-2
    {
        var window = new FakeWindow(true);
        var vm = Window(canInstall ? Updater(() => throw new InvalidOperationException()) : null, window, canInstall ? null : FileOf(NewProgram));

        await vm.UpdateCommand.ExecuteAsync(null);

        Assert.Equal(["https://github.com/page"], window.Pages);
        Assert.Equal(0, window.Asked);
    }

    [Fact]
    public void Not_while_the_game_is_written() // SU-6
    {
        var vm = Window(Updater(() => Ok(NewProgram)), new FakeWindow(true), FileOf(NewProgram));
        vm.IsBusy = true;
        Assert.False(vm.UpdateCommand.CanExecute(null));
    }

    private sealed class Server(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) => Task.FromResult(answer());
    }

    private sealed class Router(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) => answer(request, cancel);
    }

    private sealed class FakeWindow(bool answer) : IWindowServices
    {
        public int Asked, Saved, Closed;
        public Action? OnSave;
        public List<string> Pages { get; } = [];
        public Task<string?> PickGameFileAsync(string? startFolder) => Task.FromResult<string?>(null);
        public Task<bool> ConfirmAsync(string title, string message, string confirm, string cancel) { Asked++; return Task.FromResult(answer); }
        public void Open(string pathOrUrl) => Pages.Add(pathOrUrl);
        public void SaveState() { Saved++; OnSave?.Invoke(); }
        public void Close() => Closed++;
    }
}
