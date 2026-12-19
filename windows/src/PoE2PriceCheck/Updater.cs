using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Threading;
using Velopack;
using Velopack.Exceptions;
using Velopack.Locators;
using Velopack.Sources;

namespace PoE2PriceCheck;

/// <summary>새 버전 확인·받기·적용(Velopack + 공개 GitHub Releases, 토큰 없음).
/// - 켤 때 새 버전이 있으면 누르지 않아도 받아서 적용하고 다시 켠다. 켜 둔 동안에는 하루 한 번 묻기만 하고, 적용은 누를 때나 다음에 켤 때 한다.
/// - 적용했는데도 버전이 그대로면(실패) 그 버전은 다시 저절로 하지 않고 누르기를 기다린다: 끝없이 꺼졌다 켜지지 않게.
/// - 무엇이 잘못돼도 창을 띄우지 않는다. 까닭은 설정 창에만 보이고 시세 기능은 그대로 된다.
/// - 받은 파일의 SHA-256 이 릴리스 목록에 적힌 값과 다르면 버린다. 목록과 파일은 HTTPS 로만 받는다.
/// - 바뀐 부분만 받는 방식(delta)은 쓰지 않는다: Velopack 1.2.161 은 합쳐 만든 결과의 해시를 확인하지 않는다(patch.rs). 늘 전체를 받는다.
/// 남는 위험: 서명이 없어, 저장소 계정이 뚫리면 목록과 파일을 함께 바꾼 가짜 업데이트를 막지 못한다. 켤 때 저절로 적용하므로
/// 그런 가짜는 앱을 켜기만 해도 깔린다.</summary>
internal sealed class Updater : IDisposable
{
    public enum Phase
    {
        /// <summary>쓸 수 없음(까닭은 Problem)</summary>
        Off,
        Idle, Checking, Available, Downloading,
        /// <summary>받아 두었고, 누르면 적용하고 다시 켠다(켤 때 저절로 받은 것이면 하던 일이 끝나는 대로 적용한다)</summary>
        Ready,
    }

    /// <param name="Problem">마지막에 잘못된 일(없으면 null)</param>
    /// <param name="Checked">마지막으로 확인을 마친 때</param>
    public sealed record Status(Phase Phase, string? Version = null, int Percent = 0, string? Problem = null, DateTime? Checked = null)
    {
        public bool HasUpdate => Phase is Phase.Available or Phase.Downloading or Phase.Ready;
    }

    /// <summary>적용을 시작한 기록. 다시 켜졌을 때 이 버전이 되어 있으면 성공이다</summary>
    /// <param name="Automatic">켤 때 저절로 한 것인지(아니면 사용자가 누른 것)</param>
    public sealed record Attempt(string Version, bool Automatic);

    public static readonly TimeSpan Every = TimeSpan.FromHours(24), RetryAfter = TimeSpan.FromHours(1);
    private static readonly TimeSpan CheckLimit = TimeSpan.FromSeconds(30);

    private readonly UpdateManager? _manager;
    private readonly string _packages = "";
    private readonly bool _needsAdmin;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(30) };
    private UpdateInfo? _found;
    private DateTime _nextCheck = DateTime.MinValue;
    private bool _applying;

    public Status State { get; private set; } = new(Phase.Idle);
    public string CurrentVersion { get; }
    public event Action? Changed;
    /// <summary>지난번에 시작한 적용. 없으면 null</summary>
    public Attempt? Last { get; }
    public bool LastSucceeded => Last?.Version == CurrentVersion;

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
        locator ??= VelopackLocator.Current;
        _packages = locator.PackagesDir!;
        // 설치 폴더에 쓸 수 없으면 Velopack 은 묶음을 다른 곳에 받고, 적용할 때 관리자 허락 창을 띄운다
        _needsAdmin = !_packages.StartsWith(locator.RootAppDir!, StringComparison.OrdinalIgnoreCase);
        if (SafeFile.Read(TriedPath) is not { } data || Encoding.UTF8.GetString(data).Split(' ') is not [var version, var how]) return;
        Last = new(version, how == "auto");
        if (!LastSucceeded) State = new(Phase.Idle, Problem: $"새 버전 {version} 을 지난번에 적용하지 못했어요");
        else try { File.Delete(TriedPath); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>적용을 시작한 기록을 두는 파일. 설치 폴더는 업데이트 때 통째로 바뀌므로 설정 폴더에 둔다</summary>
    private static string TriedPath => Path.Combine(AppSettings.Folder, "update-tried.txt");

    /// <summary>GitHub 의 HTTPS 주소만. 이 컴퓨터 안(127.0.0.1)은 시험용 빌드에서 쓴다</summary>
    internal static bool IsUsable(string repository) =>
        !repository.Contains("__") && Uri.TryCreate(repository, UriKind.Absolute, out var u)
        && (u.IsLoopback || (u.Scheme == Uri.UriSchemeHttps && u.Host == "github.com"));

    /// <summary>바로 확인해 새 버전이 있으면 저절로 업데이트한다. 그 뒤로는 30분마다 시계만 봐서 하루가 지났으면 확인만 한다.</summary>
    /// <param name="wanted">설정에서 켜 두었는지</param>
    /// <param name="inUse">지금 끄면 사용자가 하던 일이 끊기는지</param>
    /// <param name="quit">앱을 끄는 일</param>
    public async void Start(Func<bool> wanted, Func<bool> inUse, Action quit)
    {
        _timer.Tick += async (_, _) => { if (wanted() && DateTime.UtcNow >= _nextCheck) await Check(); };
        _timer.Start();
        if (!wanted()) return;
        await Check();
        if (State.Phase != Phase.Available || State.Version == Last?.Version) return; // 지난번에 실패한 버전이면 누르기를 기다린다
        if (_needsAdmin) Set(State with { Problem = "설치한 폴더를 바꾸려면 관리자 허락이 필요해 저절로 하지 않았어요. 업데이트를 눌러 주세요" });
        else await Update(new(State.Version!, Automatic: true), () => !wanted(), inUse, quit);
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
            var work = Task.Run(() => _manager.CheckForUpdatesAsync()); // 프록시를 찾는 일 등이 화면을 멈추지 않게 따로
            if (await Task.WhenAny(work, Task.Delay(CheckLimit)) != work) throw new TimeoutException();
            var found = await work;
            // 해시가 없는 릴리스는 받은 파일을 확인할 수 없으므로 없는 것으로 친다
            if (found != null && found.TargetFullRelease.SHA256 is not { Length: 64 })
                throw new InvalidDataException("릴리스 목록에 SHA-256 이 없어 쓰지 않았어요");
            _found = found;
            _nextCheck = DateTime.UtcNow + Every;
            var version = found?.TargetFullRelease.Version.ToString();
            Set(new(found == null ? Phase.Idle : Phase.Available, version, Checked: DateTime.UtcNow,
                    Problem: version != null && version == Last?.Version ? $"새 버전 {version} 을 지난번에 적용하지 못했어요. 업데이트를 눌러 다시 해 보세요" : null));
        }
        catch (Exception e)
        {
            _nextCheck = DateTime.UtcNow + RetryAfter;
            Set(before with { Problem = $"확인하지 못했어요 — {Explain(e)}" });
        }
    }

    /// <summary>사용자가 눌렀을 때: 받고, 게임이 앞에 없으면 바로 적용하고 다시 켠다. 그사이 게임으로 돌아갔으면 받아만 두고 다시 누르기를 기다린다.</summary>
    /// <param name="quit">앱을 끄는 일(꺼진 뒤 Update.exe 가 바꿔 끼우고 다시 켠다)</param>
    public Task UpdateNow(Action quit) => Update(new(State.Version ?? "", Automatic: false), () => false, () => false, quit);

    /// <param name="cancelled">저절로 할 때: 그사이 설정에서 껐는지</param>
    private async Task Update(Attempt attempt, Func<bool> cancelled, Func<bool> inUse, Action quit)
    {
        if (_manager == null || _found == null || State.Phase is not (Phase.Available or Phase.Ready)) return;
        var target = _found.TargetFullRelease;
        var version = attempt.Version;
        var ready = State.Phase == Phase.Ready;
        try
        {
            if (!ready)
            {
                Set(new(Phase.Downloading, version));
                var ui = Dispatcher.CurrentDispatcher;
                var found = _found;
                await Task.Run(() => _manager.DownloadUpdatesAsync(found, p => ui.BeginInvoke(() => { if (State.Phase == Phase.Downloading) Set(State with { Percent = p }); })));
            }
            // Velopack 도 받을 때 확인하지만, 전에 받아 둔 파일은 다시 보지 않는다. 적용하기 바로 전에 우리가 한 번 더 본다
            await Task.Run(() => Verify(target));
            if (attempt.Automatic)
            {
                // 게임이 앞에 있어도 한다. 하던 일만 끝나기를 기다리고, 그사이 파일이 바뀌지 않았는지 다시 본다
                Set(new(Phase.Ready, version, Checked: State.Checked));
                while (inUse())
                {
                    while (inUse()) await Task.Delay(300);
                    await Task.Run(() => Verify(target));
                }
                if (cancelled()) return;
            }
            else if (!ready && GameWindow.IsActive) { Set(new(Phase.Ready, version, Checked: State.Checked)); return; }
            if (_applying) return; // 기다리는 사이 사용자가 먼저 눌렀다
            // 실패해도 되풀이하지 않게 먼저 적는다. 적을 수 없으면 저절로는 하지 않는다
            if (!SafeFile.Write(TriedPath, Encoding.UTF8.GetBytes($"{version} {(attempt.Automatic ? "auto" : "pressed")}")) && attempt.Automatic)
                throw new IOException("설정 폴더에 쓸 수 없어 저절로 적용하지 않았어요. 업데이트를 눌러 주세요");
            _applying = true;
            try { _manager.WaitExitThenApplyUpdates(target, silent: true, restart: true); }
            catch { _applying = false; throw; }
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
