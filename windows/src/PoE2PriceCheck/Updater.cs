using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows.Threading;
using Velopack;
using Velopack.Exceptions;
using Velopack.Locators;
using Velopack.Sources;

namespace PoE2PriceCheck;

/// <summary>새 버전 확인·받기·적용(Velopack + 공개 GitHub Releases, 토큰 없음).
/// - 켤 때와 하루 한 번 새 버전이 있는지만 묻는다. 받기와 적용은 사용자가 누를 때만 한다.
/// - 무엇이 잘못돼도 창을 띄우지 않는다. 까닭은 설정 창에만 보이고 시세 기능은 그대로 된다.
/// - 받은 파일의 SHA-256 이 릴리스 목록에 적힌 값과 다르면 버린다. 목록과 파일은 HTTPS 로만 받는다.
/// - 바뀐 부분만 받는 방식(delta)은 쓰지 않는다: Velopack 1.2.161 은 합쳐 만든 결과의 해시를 확인하지 않는다(patch.rs). 늘 전체를 받는다.
/// 남는 위험: 서명이 없어, 저장소 계정이 뚫리면 목록과 파일을 함께 바꾼 가짜 업데이트를 막지 못한다.</summary>
internal sealed class Updater : IDisposable
{
    public enum Phase
    {
        /// <summary>쓸 수 없음(까닭은 Problem)</summary>
        Off,
        Idle, Checking, Available, Downloading,
        /// <summary>받아 두었고, 누르면 적용하고 다시 켠다</summary>
        Ready,
    }

    /// <param name="Problem">마지막에 잘못된 일(없으면 null)</param>
    /// <param name="Checked">마지막으로 확인을 마친 때</param>
    public sealed record Status(Phase Phase, string? Version = null, int Percent = 0, string? Problem = null, DateTime? Checked = null)
    {
        public bool HasUpdate => Phase is Phase.Available or Phase.Downloading or Phase.Ready;
    }

    public static readonly TimeSpan Every = TimeSpan.FromHours(24), RetryAfter = TimeSpan.FromHours(1);
    private static readonly TimeSpan CheckLimit = TimeSpan.FromSeconds(30);

    private readonly UpdateManager? _manager;
    private readonly string _packages = "";
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(10) };
    private UpdateInfo? _found;
    private DateTime _nextCheck = DateTime.MinValue;

    public Status State { get; private set; } = new(Phase.Idle);
    public string CurrentVersion { get; }
    public event Action? Changed;

    /// <param name="repository">시험용: 다른 저장소 주소</param>
    /// <param name="locator">시험용: 설치된 앱인 척하는 자리</param>
    public Updater(string? repository = null, IVelopackLocator? locator = null)
    {
        var app = Assembly.GetExecutingAssembly();
        CurrentVersion = app.GetName().Version!.ToString(3);
        repository ??= app.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "UpdateRepository").Value!;
        if (!IsUsable(repository)) { State = new(Phase.Off, Problem: "업데이트를 받을 곳이 아직 정해지지 않은 버전이에요"); return; }
        _manager = new UpdateManager(new ReleaseSource(new Uri(repository)), new UpdateOptions { AllowVersionDowngrade = false, MaximumDeltasBeforeFallback = 0 }, locator);
        if (!_manager.IsInstalled) { _manager = null; State = new(Phase.Off, Problem: "설치 파일이나 배포용 zip 으로 켠 앱이 아니라 업데이트를 쓸 수 없어요"); return; }
        CurrentVersion = _manager.CurrentVersion!.ToString();
        _packages = (locator ?? VelopackLocator.Current).PackagesDir!;
    }

    /// <summary>GitHub 의 HTTPS 주소만. 이 컴퓨터 안(127.0.0.1)은 시험용 빌드에서 쓴다</summary>
    internal static bool IsUsable(string repository) =>
        !repository.Contains("__") && Uri.TryCreate(repository, UriKind.Absolute, out var u)
        && (u.IsLoopback || (u.Scheme == Uri.UriSchemeHttps && u.Host == "github.com"));

    /// <summary>켠 지 10초 뒤 처음 확인하고, 그 뒤로는 30분마다 시계만 봐서 하루가 지났으면 확인한다</summary>
    public void Start(Func<bool> wanted)
    {
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = TimeSpan.FromMinutes(30);
            if (wanted() && DateTime.UtcNow >= _nextCheck) await Check();
        };
        _timer.Start();
    }

    public void Dispose() => _timer.Stop();

    private void Set(Status s) { State = s; Changed?.Invoke(); }

    /// <summary>새 버전이 있는지 묻는다(받지는 않음)</summary>
    public async Task Check()
    {
        if (_manager == null || State.Phase is Phase.Checking or Phase.Downloading or Phase.Ready) return;
        var before = State;
        Set(before with { Phase = Phase.Checking });
        try
        {
            var work = _manager.CheckForUpdatesAsync();
            if (await Task.WhenAny(work, Task.Delay(CheckLimit)) != work) throw new TimeoutException();
            var found = await work;
            // 해시가 없는 릴리스는 받은 파일을 확인할 수 없으므로 없는 것으로 친다
            if (found != null && found.TargetFullRelease.SHA256 is not { Length: 64 })
                throw new InvalidDataException("릴리스 목록에 SHA-256 이 없어 쓰지 않았어요");
            _found = found;
            _nextCheck = DateTime.UtcNow + Every;
            Set(new(found == null ? Phase.Idle : Phase.Available, found?.TargetFullRelease.Version.ToString(), Checked: DateTime.UtcNow));
        }
        catch (Exception e)
        {
            _nextCheck = DateTime.UtcNow + RetryAfter;
            Set(before with { Problem = $"확인하지 못했어요 — {Explain(e)}" });
        }
    }

    /// <summary>사용자가 눌렀을 때: 받고, 게임이 앞에 없으면 바로 적용하고 다시 켠다. 그사이 게임으로 돌아갔으면 받아만 두고 다시 누르기를 기다린다.</summary>
    /// <param name="quit">앱을 끄는 일(꺼진 뒤 Update.exe 가 바꿔 끼우고 다시 켠다)</param>
    public async Task UpdateNow(Action quit)
    {
        if (_manager == null || _found == null || State.Phase is not (Phase.Available or Phase.Ready)) return;
        var target = _found.TargetFullRelease;
        var version = target.Version.ToString();
        var ready = State.Phase == Phase.Ready;
        try
        {
            if (!ready)
            {
                Set(new(Phase.Downloading, version));
                var ui = Dispatcher.CurrentDispatcher;
                await _manager.DownloadUpdatesAsync(_found, p => ui.BeginInvoke(() => { if (State.Phase == Phase.Downloading) Set(State with { Percent = p }); }));
            }
            // Velopack 도 받을 때 확인하지만, 전에 받아 둔 파일은 다시 보지 않는다. 적용하기 바로 전에 우리가 한 번 더 본다
            await Task.Run(() => Verify(target));
            if (!ready && GameWindow.IsActive) { Set(new(Phase.Ready, version)); return; }
            _manager.WaitExitThenApplyUpdates(target, silent: true, restart: true);
            quit();
        }
        catch (Exception e)
        {
            Set(new(Phase.Available, version, Problem: $"업데이트하지 못했어요 — {Explain(e)}", Checked: State.Checked));
        }
    }

    private void Verify(VelopackAsset target)
    {
        var path = Path.Combine(_packages, Path.GetFileName(target.FileName));
        string actual;
        using (var f = File.OpenRead(path)) actual = Convert.ToHexString(SHA256.HashData(f));
        if (actual.Equals(target.SHA256, StringComparison.OrdinalIgnoreCase)) return;
        File.Delete(path); // 다음에 새로 받게
        throw new ChecksumFailedException(path, "SHA-256 이 다름");
    }

    internal static string Explain(Exception e) => e switch
    {
        AggregateException { InnerException: { } inner } => Explain(inner),
        ChecksumFailedException => "받은 파일이 깨졌거나 바뀌어 적용하지 않았어요. 다시 눌러 주세요",
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests } => "GitHub 호출 한도에 걸렸어요. 한 시간쯤 뒤에 다시 확인합니다",
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } => "저장소나 릴리스를 찾지 못했어요",
        HttpRequestException { StatusCode: { } code } => $"GitHub 오류 {(int)code}",
        HttpRequestException or TimeoutException or OperationCanceledException => "인터넷이나 GitHub 에 연결하지 못했어요",
        _ => e.Message,
    };

    /// <summary>공개 저장소의 릴리스(토큰 없음). 이 컴퓨터 안의 시험 서버면 포트까지 붙인 주소를 쓴다</summary>
    private sealed class ReleaseSource(Uri repository) : GithubSource(repository.ToString(), accessToken: null, prerelease: false, new SafeDownloader(repository.IsLoopback))
    {
        protected override Uri GetApiBaseUrl(Uri repo) => repo.IsLoopback ? new Uri(repo, "/api/v3/") : base.GetApiBaseUrl(repo);
    }

    /// <summary>HTTPS 로만 받는다. 실패했을 때 소문자 주소로 한 번 더 부르는 기본 동작은 호출 한도만 쓰므로 끈다</summary>
    private sealed class SafeDownloader(bool testing) : HttpClientFileDownloader
    {
        private const double ListMinutes = 0.4;

        protected override Task<T> TryDownloadThenLowercase<T>(Func<string, Task<T>> download, string url) =>
            new Uri(url) is var u && (u.Scheme == Uri.UriSchemeHttps || (testing && u.IsLoopback))
                ? download(url) : throw new InvalidDataException("안전하지 않은(HTTPS 가 아닌) 주소라 받지 않았어요");

        public override Task<byte[]> DownloadBytes(string url, IDictionary<string, string>? headers, double timeout) => base.DownloadBytes(url, headers, ListMinutes);
        public override Task<string> DownloadString(string url, IDictionary<string, string>? headers, double timeout) => base.DownloadString(url, headers, ListMinutes);
    }
}
