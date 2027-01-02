using System.Collections.Concurrent;
using HackNyang.Frc.Check;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Media;
using HackNyang.Frc.Native;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Jobs;

public enum JobPhase
{
    Idle,
    Copying,
    Quick,
    Deep
}

/// <summary>다시 열었을 때 보여 주는 상태. 멈춘 검색을 이어 하지는 않는다.</summary>
public enum JobStatus
{
    Stopped,
    Kept,
    DeviceStopped,
    /// <summary>찾는 도중에 장치 연결이 끊겼다. 다시 꽂으면 처음부터 찾을 수 있다.</summary>
    Unplugged
}

/// <summary>
/// 작업 하나. 화면은 이 클래스만 부른다. 검색은 한 번에 하나만 돌고, 검사와 미리보기는 뒤에서 함께 돈다.
/// 장치를 바로 읽는 방식에서는 정밀 검색이 도는 동안 원본을 다시 읽지 않는다.
/// </summary>
public sealed class RecoveryJob : IAsyncDisposable
{
    readonly FileStream _lock;
    readonly CancellationTokenSource _life = new();
    readonly SemaphoreSlim _search = new(1, 1), _big = new(1, 1);
    readonly SemaphoreSlim _wake = new(0, 1);
    CancellationTokenSource? _stop;
    Task _checking = Task.CompletedTask;
    Task _saving = Task.CompletedTask;
    readonly Lock _saveGate = new();
    SourceReader? _source;
    readonly IDeviceCatalog _devices;
    readonly Lock _reconnect = new();
    public EngineCatalog Engines { get; }
    public Workspace Ws { get; }
    public JobStore Store => Ws.Store;
    /// <summary>화면이 보이는 줄을 읽는 연결과, 거르기처럼 오래 걸리는 질의에 쓰는 연결. 서로 기다리지 않는다.</summary>
    public JobStore View { get; }
    public JobStore Queries { get; }
    public JobPlan Plan { get; }
    public Extractor Extractor { get; }
    public Checker Checker { get; }
    public Thumbs Thumbs { get; }
    public JobPhase Phase { get; private set; }
    public QuickResult? Quick { get; private set; }
    public CarveResult? Deep { get; private set; }
    public CarveProgress? DeepProgress { get; private set; }
    public ImageProgress? CopyProgress { get; private set; }
    public long QuickFound { get; private set; }
    /// <summary>빠른 검색이 지금까지 원본에서 읽은 바이트 수. FAT32와 exFAT은 이름 기록이 곳곳에 흩어져 있어 장치를 거의 다 읽는다.</summary>
    public long QuickRead { get; private set; }
    public DateTime PhaseStarted { get; private set; }
    public TimeSpan QuickTook { get; private set; }
    public long CheckingLeft { get; private set; }
    /// <summary>결과가 바뀔 때마다 커진다. 화면은 이 수가 달라졌을 때만 다시 읽는다.</summary>
    public long Version => Interlocked.Read(ref _version);

    long _version;
    void Touch() => Interlocked.Increment(ref _version);
    /// <summary>원본을 지금 읽어도 되는지. 아니면 까닭을 돌려준다.</summary>
    public string? SourceBlocked => SourceLost ? SourceReader.LostMessage + " 장치를 다시 꽂고, 찾은 파일 화면 위쪽의 \"다시 연결\"을 눌러 주세요." : _source is null ? "원본이 연결돼 있지 않습니다. 원본을 연결하고 작업을 다시 열어 주세요." : Phase == JobPhase.Quick ? "빠른 검색이 끝나면 볼 수 있습니다." : _source.IsDevice && Phase == JobPhase.Deep ? "정밀 검색이 끝나면 미리 볼 수 있습니다." : null; // 빠른 검색은 목록을 다 옮긴 뒤에야 덮어쓴 자리를 표시한다. 그 전에는 아무것도 검사하지 않는다

    public bool Readable(Candidate c) => c.Stage is not null || SourceBlocked is null;
    /// <summary>빠른 검색을 끝까지 했는지. 멈췄거나 실패했으면 다시 할 수 있다.</summary>
    /// <summary>이 작업에서 정밀 검색을 한 번이라도 끝냈거나 멈췄는지. 화면이 1초마다 물으므로 목록 파일을 읽지 않고 답한다.</summary>
    public bool DeepTried { get; private set; }

    public bool QuickDone => View.Get("quick_done") == "1";
    /// <summary>저장하는 중인지. 이때 작업을 닫으려면 먼저 물어야 한다.</summary>
    public bool Saving => !_saving.IsCompleted;
    public bool HasSource => _source is { Lost: false };
    /// <summary>찾거나 저장하는 도중에 장치가 사라졌다. 다시 꽂은 뒤 검색을 다시 하면 새로 연결한다.</summary>
    public bool SourceLost => _source is { Lost: true };
    public bool NeedsCopy => Plan.Method == Method.Preserve && Store.Get("image_sha256") is null;

    RecoveryJob(EngineCatalog engines, WriteGuard guard, IDeviceCatalog devices, string folder, JobPlan? plan)
    {
        Engines = engines;
        _devices = devices;
        Ws = new Workspace(guard, folder);
        try
        {
            try
            {
                _lock = new FileStream(Path.Combine(Ws.Path, "using.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException)
            {
                throw new IOException("이 작업은 다른 복구냥 창에서 열려 있습니다.");
            }

            if (plan is not null)
            {
                Ws.Store.Set("plan", plan.ToJson());
                Ws.Store.Set("product_version", Product.Version);
                Ws.Store.Set("engines", string.Join(", ", EngineCatalog.Manifest.Packages.Select(p => $"{p.Id} {p.Version} {p.PackageSha256}")));
                Ws.Store.Set("created", DateTime.UtcNow.ToString("O"));
                SetStatus(JobStatus.Stopped);
                Ws.Store.Checkpoint(); // 전원이 나가도 작업 목록에서 이 작업을 알아볼 수 있게 한다
            }

            Plan = plan ?? JobPlan.FromJson(Ws.Store.Get("plan")) ?? throw new IOException("작업 정보를 읽을 수 없습니다.");
            Extractor = new Extractor(engines, () => SourceBlocked is { } why ? throw new SourceBusyException(why) : _source!, Ws)
            {
                Lost = () => SourceLost
            };
            Checker = new Checker(engines, Extractor, Ws);
            Thumbs = new Thumbs(this);
            View = Store.OpenView();
            try
            {
                Queries = Store.OpenView();
                DeepTried = View.Get("deep") is not null;
            }
            catch
            {
                View.Dispose();
                throw;
            }
        }
        catch
        {
            _lock?.Dispose();
            Ws.Dispose();
            throw;
        }
    }

    public static RecoveryJob Create(EngineCatalog engines, IDiskLocator locator, IDeviceCatalog devices, string folder, JobPlan plan)
    {
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any(f => !(plan.Practice && Path.GetFileName(f) == Learn.Practice.FileName)))
            throw new IOException("작업 폴더가 비어 있지 않습니다.");
        var job = new RecoveryJob(engines, new WriteGuard(locator, devices, plan.Protects()), devices, folder, plan);
        try
        {
            if (!job.NeedsCopy)
                job.OpenSource(first: true);
            job.StartChecking();
            return job;
        }
        catch
        {
            job.DisposeAsync().AsTask().GetAwaiter().GetResult();
            throw;
        }
    }

    /// <summary>지난 작업을 다시 연다. 원본이 없거나 바뀌었으면 이미 꺼내 둔 파일만 볼 수 있다.</summary>
    public static RecoveryJob Open(EngineCatalog engines, IDiskLocator locator, IDeviceCatalog devices, string folder)
    {
        if (!File.Exists(Path.Combine(folder, "job.db")))
            throw new IOException("작업 폴더가 아닙니다.");
        Workspace.WaitForHeaders(Path.Combine(folder, "job.db"));
        JobPlan plan;
        using (var db = JobStore.Peek(Path.Combine(folder, "job.db"))) // 원본과 같은 디스크인지 판정하기 전이므로 고치지 않고 읽는다
            plan = JobPlan.FromJson(db.Get("plan")) ?? throw new IOException("작업 정보를 읽을 수 없습니다.");
        var job = new RecoveryJob(engines, new WriteGuard(locator, devices, plan.Protects()), devices, folder, null);
        try
        {
            try
            {
                if (!job.NeedsCopy)
                    job.OpenSource();
            }
            catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
            {
                job.Store.Log("source", "원본을 열지 못함 " + e.GetType().Name);
            }

            job.StartChecking();
            return job;
        }
        catch
        {
            job.DisposeAsync().AsTask().GetAwaiter().GetResult();
            throw;
        }
    }

    // Keep the read-only handle open across identity verification and search.
    static SourceReader VerifiedImage(string path, string? expected, JobStore? initial = null)
    {
        var s = SourceReader.OpenImage(path);
        try
        {
            using var stream = File.OpenRead(path);
            string hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream));
            if (initial is not null)
            {
                initial.Set("input_sha256", hash);
                initial.Checkpoint();
            }
            else if (!hash.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new IOException("이전 기록과 같은 이미지인지 확인할 수 없어 연결하지 않았습니다.");
            return s;
        }
        catch
        {
            s.Dispose();
            throw;
        }
    }

    void OpenSource(bool first = false)
    {
        if (Plan.Method == Method.Preserve)
        {
            _source = VerifiedImage(Ws.Full(Imager.FileName), Store.Get("image_sha256"));
            return;
        }

        if (Plan.ImagePath is { } image)
        {
            var s = VerifiedImage(image, Store.Get("input_sha256"), first ? Store : null);
            if (s.Length != Plan.SourceLength || File.GetLastWriteTimeUtc(image) != Plan.ImageTime)
            {
                s.Dispose();
                throw new IOException("이미지 파일이 작업을 만든 뒤에 바뀌었습니다.");
            }

            _source = s;
            return;
        }

        var matches = _devices.List().Where(d => d.Fingerprint == Plan.Fingerprint).Take(2).ToArray();
        if (matches.Length == 0) throw new IOException("원본 장치가 연결돼 있지 않습니다. 원래 장치를 확인해 주세요.");
        if (matches is not [var d])
            throw new IOException("원본 장치를 하나로 구별할 수 없습니다. 연결 상태를 확인해 주세요.");
        // 다시 꽂으면 드라이브 글자가 바뀌기도 한다. 같은 장치에서 크기가 같은 드라이브가 하나뿐이면 그것이다.
        var same = d.Volumes.Where(v => v.Letter is not null && v.Size == Plan.SourceLength).ToList();
        string letter = (same.FirstOrDefault(v => v.Letter == Plan.Letter) ?? (same.Count == 1 ? same[0] : null))?.Letter ?? throw new IOException("아까 고른 드라이브를 이 장치에서 찾지 못했습니다. 처음 화면에서 새로 시작해 주세요.");
        _source = _devices.OpenVolume(letter[0], Plan.SourceLength, Plan.SectorSize);
    }

    void SetStatus(JobStatus s) => Ws.Store.Set("status", s.ToString());
    /// <summary>장치가 사라졌다가 돌아왔으면 새로 연다. 같은 장치가 아니거나 아직 없으면 까닭을 던진다.</summary>
    public void Reconnect()
    {
        lock (_reconnect) // 단추를 빨리 두 번 눌러도 장치를 한 번만 연다
        {
            if (!SourceLost)
                return;
            var old = _source!;
            OpenSource();
            old.Dispose();
        }

        SetStatus(JobStatus.Kept);
        Touch();
        Wake();
    }

    long _searches;
    async Task<T> Searching<T>(JobPhase phase, Func<CancellationToken, Task<T>> work)
    {
        if (!await _search.WaitAsync(0).ConfigureAwait(false))
            throw new InvalidOperationException("이미 검색하는 중입니다.");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        _stop = stop;
        Interlocked.Increment(ref _searches);
        Phase = phase;
        PhaseStarted = DateTime.UtcNow;
        Store.Set("saved_all", null);
        Touch();
        using var awake = new KeepAwake();
        try
        {
            return await Task.Run(() => work(stop.Token), CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _stop = null;
            Phase = JobPhase.Idle;
            Touch();
            _search.Release();
            Wake();
        }
    }

    public void StopSearch()
    {
        try
        {
            _stop?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>원본 보존 복구의 첫 단계. 끝나면 그 뒤로는 복사본만 읽는다.</summary>
    public Task<ImageResult> CopyAsync(IBlockWalk walk) => Searching(JobPhase.Copying, async ct =>
    {
        var r = await Imager.CopyAsync(walk, Ws, new Direct<ImageProgress>(p =>
        {
            CopyProgress = p;
            Touch();
        }), ct).ConfigureAwait(false);
        if (r.End == ImageEnd.Completed)
            _source = VerifiedImage(Ws.Full(Imager.FileName), Store.Get("image_sha256"));
        else if (r.End is ImageEnd.ReadErrors or ImageEnd.Disconnected)
            SetStatus(JobStatus.DeviceStopped);
        return r;
    });
    public Task<QuickResult> QuickAsync() => Searching(JobPhase.Quick, async ct =>
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (QuickDone)
            throw new InvalidOperationException("빠른 검색은 이미 했습니다.");
        Reconnect();
        QuickFound = QuickRead = 0;
        long lastRead = 0;
        Store.Set("quick_bytes", "0");
        var r = await QuickSearch.RunAsync(Engines, Source(), Ws, new Direct<long>(n =>
        {
            QuickFound = n;
            Touch();
        }), ct, Unread(), n =>
        {
            QuickRead = n;
            if (n - lastRead >= 64L << 20)
            {
                Store.Set("quick_bytes", n.ToString(System.Globalization.CultureInfo.InvariantCulture));
                lastRead = n;
            }
        }).ConfigureAwait(false);
        Store.Set("quick_bytes", QuickRead.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Quick = r;
        QuickFound = r.Found;
        QuickTook = clock.Elapsed;
        Store.Set("quick", r.Message);
        Store.Set("quick_done", r.Done ? "1" : null);
        if (r.Lost)
        {
            SetStatus(JobStatus.Unplugged);
            return r;
        }

        // 정밀 검색을 먼저 했으면 지금 있는 파일의 자리를 이제야 안다
        Store.MarkOnLive(Engine.PhotoRec);
        Store.MarkOnLive(Engine.Structure);
        if (r.Partitions.Any(p => p.IsFat || p.IsExFat))
            Store.Set("guessed_names", "1");
        SetStatus(JobStatus.Kept);
        return r;
    });
    /// <summary>정밀 검색. 이어하기가 없으므로 다시 하면 앞서 정밀 검색으로 찾은 목록을 비우고 처음부터 한다.</summary>
    public Task<CarveResult> DeepAsync(IReadOnlyCollection<FileKind> kinds) => Searching(JobPhase.Deep, async ct =>
    {
        Reconnect();
        // 도중에 꺼지면 이 말이 남는다. 앞선 검색의 "끝났습니다"가 비운 목록 옆에 남아 있으면 안 되므로 목록과 한 묶음으로 적는다.
        Store.Transaction(() =>
        {
            Store.Set("deep_end", "Running");
            Store.Set("pdf_review", Follow ? "1" : null);
            Store.Set("deep_pass", null);
            Store.Set("deep_kinds", string.Join(",", kinds));
            Store.Set("deep", "정밀 검색이 끝나지 못하고 멈췄습니다. 다시 하면 처음부터 찾습니다.");
            Store.Set("deep_gaps", null);
            Store.Remove(Engine.PhotoRec, Engine.Structure);
        });
        // 파일은 목록 다음에 지운다. 거꾸로 하면 도중에 꺼졌을 때 파일이 없는 후보가 "검사 통과"로 남는다.
        // 목록이 비어 있었어도 치운다. 하나도 올리지 못하고 꺼진 검색이 쓰다 만 파일을 남겼을 수 있다.
        Carve.FollowUp.Clear(Ws);
        foreach (string old in Directory.GetDirectories(Ws.Root.Folder("engine"), "photorec-*"))
            Ws.Clean(old);

        DeepProgress = null;
        Deep = null;
        int percent = -1;
        var r = await new PhotoRecEngine(Engines).RunAsync(Source(), Ws, kinds, new Direct<CarveProgress>(p =>
        {
            DeepProgress = p;
            if ((int)(100 * p.Fraction) != percent)
            {
                percent = (int)(100 * p.Fraction);
                Store.Set("deep_pass", $"PhotoRec {p.Pass}회차 {percent}% (엔진 추정, 다시 찾으면 처음부터)");
            }
            Touch();
            Wake();
        }), ct, Unread()).ConfigureAwait(false);
        Store.MarkOnLive(Engine.PhotoRec);
        if (r.End == CarveEnd.Completed && Follow)
            r = await FollowAsync(r, kinds, ct).ConfigureAwait(false);
        if (r.Gaps.Length > 0)
            r = r with { Message = $"{r.Message} {r.Gaps}" };
        Deep = r;
        Store.Set("deep", r.Message);
        Store.Set("deep_gaps", r.Gaps.Length > 0 ? r.Gaps : null);
        DeepTried = true;
        Store.Set("deep_end", r.End.ToString());
        Store.Set("saved_all", null); // 찾는 동안 저장한 것이 있어도, 그 뒤에 새로 찾은 것은 아직 보지 않았다
        SetStatus(SourceLost ? JobStatus.Unplugged : r.End == CarveEnd.EngineFailed && _source!.IsDevice ? JobStatus.DeviceStopped : JobStatus.Kept);
        return r;
    });
    /// <summary>정밀 검색 뒤에 구조를 따라가며 한 번 더 찾을지. 채점에서 둘을 견줄 때만 끈다.</summary>
    internal bool Follow { get; set; } = true;
    async Task<CarveResult> FollowAsync(CarveResult r, IReadOnlyCollection<FileKind> kinds, CancellationToken ct)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Carve.FollowResult f;
        string? why = null;
        try
        {
            f = await new Carve.FollowUp(Source(), Ws, Checker) { Saving = () => Saving }.RunAsync(kinds, (part, found) =>
            {
                DeepProgress = new CarveProgress(CarveProgress.FollowPass, part, r.Found + found, part > 0.02 ? clock.Elapsed / part - clock.Elapsed : null, 0);
                Touch();
            }, ct, Unread()).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException) // 덤으로 하는 단계다. 무엇이 잘못돼도 PhotoRec이 찾은 것은 그대로 보여 준다
        {
            Store.Log("follow", e.GetType().Name);
            why = e is SourceLostException ? e.Message : e is IOException ? "장치에서 읽지 못한 곳이 많습니다." : "예상하지 못한 내용을 만났습니다.";
            f = new(CarveEnd.EngineFailed, 0, 0, 0, false, false);
        }

        return After(r, f, why, Math.Max(r.Found, Store.CountOf(new Filter { DeletedOnly = true, CarvedOnly = true })));
    }

    /// <summary>정밀 검색이 다 보지 못했으면 그 까닭. 다 봤거나 한 적이 없으면 null이다. 조금 못 본 것도, 도중에 멈춘 것도 여기로 모은다.</summary>
    public static string? Unseen(JobStore s) => s.Get("deep_end") switch
    {
        null => null,
        nameof(CarveEnd.Completed) => s.Get("deep_gaps"),
        _ => s.Get("deep")
    };

    /// <summary>두 단계의 끝을 한마디로. 앞 단계가 보지 못한 곳은 뒤 단계가 어떻게 끝나든 지우지 않는다.</summary>
    internal static CarveResult After(CarveResult r, Carve.FollowResult f, string? why, long found) =>
        r with
        {
            End = f.End,
            Found = found,
            Gaps = string.Join(' ', new[]
            {
                r.Gaps,
                f.Holes ? "장치에서 읽지 못한 곳이 있어, 그 자리에 있던 파일은 찾지 못했을 수 있습니다." : "",
                f.Limited ? "내용이 매우 복잡해 일부는 끝까지 따라가 보지 못했습니다." : ""
            }.Where(x => x.Length > 0)),
            Message = f.End switch
            {
                CarveEnd.Completed => r.Message,
                CarveEnd.OutOfSpace => $"임시 파일을 둘 공간이 부족해 정밀 검색의 마지막 확인을 멈췄습니다. 그때까지 찾은 {Text.Count(found)}개는 볼 수 있습니다.",
                CarveEnd.Cancelled => $"정밀 검색을 멈췄습니다. 그때까지 찾은 {Text.Count(found)}개는 볼 수 있습니다.",
                _ => $"정밀 검색의 마지막 확인을 끝까지 하지 못했습니다. {why} 그때까지 찾은 {Text.Count(found)}개는 볼 수 있습니다."
            }
        };

    /// <summary>복사할 때 장치에서 읽지 못해 0으로 채운 자리.</summary>
    List<Extent> Unread() => [.. (Store.Get("image_bad") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split('+')).Select(p => new Extent(long.Parse(p[0]), long.Parse(p[1])))];
    SourceReader Source() => _source ?? throw new IOException("원본이 연결돼 있지 않습니다.");
    // ── 뒤에서 도는 검사 ──
    void Wake()
    {
        try
        {
            if (_wake.CurrentCount == 0)
                _wake.Release();
        }
        catch (SemaphoreFullException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    void StartChecking() => _checking = Task.Run(async () =>
    {
        var tried = new HashSet<long>();
        var ct = _life.Token;
        try
        {
            for (; ; )
            {
                var ids = Store.Unchecked(null, Checker.InMemory, Checker.Automatic).Concat(Store.Unchecked(null, long.MaxValue, [.. Checker.Automatic.Where(Checker.IsVideo)])).Distinct().Where(i => !tried.Contains(i)).ToList();
                CheckingLeft = ids.Count;
                await Parallel.ForEachAsync(ids, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 4, 1, 4), CancellationToken = ct }, async (id, t) =>
                {
                    if (Store.Find(id) is { } c && Readable(c))
                    {
                        lock (tried)
                            tried.Add(id);
                        try
                        {
                            await CheckOne(c, false, null, t).ConfigureAwait(false);
                        }
                        catch (Exception e) when (e is SourceBusyException or SourceLostException)
                        {
                            lock (tried)
                                tried.Remove(id);
                        }
                        catch (Exception e) when (e is not OperationCanceledException && !t.IsCancellationRequested)
                        {
                            Store.Log("check", $"{id} {e.GetType().Name}"); // 파일 하나 때문에 나머지 검사까지 멈추지 않는다
                        }
                    }

                    CheckingLeft = Math.Max(0, CheckingLeft - 1);
                }).ConfigureAwait(false);
                CheckingLeft = 0;
                await _wake.WaitAsync(TimeSpan.FromSeconds(Phase == JobPhase.Idle ? 30 : 2), ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e) when (e is Native.SqliteException or ObjectDisposedException)
        {
        }
    }, CancellationToken.None);
    async Task<CheckResult> CheckOne(Candidate c, bool full, IProgress<double>? p, CancellationToken ct)
    {
        bool heavy = c.Size > 32 << 20;
        if (heavy)
            await _big.WaitAsync(ct).ConfigureAwait(false); // 큰 파일은 한 번에 하나만 메모리에 올린다
        try
        {
            var r = await Checker.CheckAsync(c, full, p, ct).ConfigureAwait(false);
            Touch();
            return r;
        }
        finally
        {
            if (heavy)
                _big.Release();
        }
    }

    /// <summary>고른 파일을 끝까지 검사한다. 이미 끝까지 본 파일은 건너뛴다.</summary>
    public async Task<int> CheckFullyAsync(IReadOnlyList<long> ids, IProgress<(int Done, int Total, double Part)>? progress, CancellationToken cancel)
    {
        using var ct = CancellationTokenSource.CreateLinkedTokenSource(cancel, _life.Token);
        using var awake = new KeepAwake();
        int done = 0;
        int i = -1;
        foreach (var group in ids.Chunk(128))
        {
            ct.Token.ThrowIfCancellationRequested();
            // A changing search needs the newest marks and stage path on every read.
            var page = Phase == JobPhase.Idle ? Store.Many(group).DistinctBy(x => x.Id).ToDictionary(x => x.Id) : null;
            foreach (var id in group)
            {
                i++;
                ct.Token.ThrowIfCancellationRequested();
                if (i % 32 == 0) progress?.Report((i, ids.Count, 0));
                var c = page is null || Phase != JobPhase.Idle ? Store.Find(id) : page.GetValueOrDefault(id);
                if (c is null || !NeedsFull(c) || !Readable(c))
                    continue;
                await Task.Run(() => CheckOne(c, true, new Direct<double>(d => progress?.Report((i, ids.Count, d))), ct.Token), CancellationToken.None).ConfigureAwait(false);
                done++;
            }
        }

        progress?.Report((ids.Count, ids.Count, 0));
        return done;
    }

    public static bool NeedsFull(Candidate c) => c.State is CheckState.NotChecked or CheckState.FormatOnly or CheckState.PreviewOnly && Checker.HasFull(c.Extension) && c.Size > 0;
    /// <summary>고른 파일을 저장한다. 한 번에 하나만 돌고, 작업을 닫으면 멈춘 뒤에 닫힌다.</summary>
    public async Task<SaveResult> SaveAsync(string folder, IReadOnlyList<long> ids, SaveOptions o, IProgress<SaveProgress>? p, CancellationToken ct)
    {
        var done = new TaskCompletionSource();
        lock (_saveGate)
        {
            if (Saving)
                throw new InvalidOperationException("이미 저장하는 중입니다.");
            _saving = done.Task;
        }

        try
        {
            var v = Ws.CheckSave(folder);
            if (!v.Ok)
                throw new GuardException(v);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, _life.Token);
            using var awake = new KeepAwake();
            Store.Set("saved_all", null);
            long searches = Interlocked.Read(ref _searches);
            bool searching = Phase != JobPhase.Idle;
            var r = await Task.Run(() => new Saver(Extractor, Ws).SaveAsync(folder, ids, o, p, stop.Token), CancellationToken.None).ConfigureAwait(false);
            Touch();
            try
            {
                // 저장하는 동안 검색이 돌았으면, 그사이 새로 찾은 것을 사용자가 아직 보지 못했다
                if (r.End == SaveEnd.Completed && r.Failed == 0 && r.Partial == 0 && !searching && searches == Interlocked.Read(ref _searches))
                    Store.Set("saved_all", "1");
            }
            catch (SqliteException)
            {
                return r.WithNote(Saver.NotNoted); // 표시가 없으면 임시 파일 지우기를 권하지 않을 뿐이다. 파일은 저장돼 있다
            }

            return r;
        }
        finally
        {
            done.SetResult();
        }
    }

    /// <summary>작업 정리의 기본값. 검색이 다 끝났고 고른 파일을 모두 저장했을 때만 지우기를 권한다.</summary>
    public bool SuggestDelete
    {
        get
        {
            try
            {
                return Store.Get("saved_all") == "1" && (Store.Get("deep_end") is null or "Completed");
            }
            catch (SqliteException)
            {
                return false; // 다 저장했는지 알 수 없으면 권하지 않는다. 저장 결과를 보여 주는 일까지 막지 않는다
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _life.Cancel();
        StopSearch();
        // 저장은 쓰던 임시 파일을 치우고 나서 멈춘다. 어느 것도 창을 영원히 붙잡지는 못한다.
        await Task.WhenAny(Task.WhenAll(_saving, _checking), Task.Delay(TimeSpan.FromSeconds(30))).ConfigureAwait(false);
        await _search.WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        await Thumbs.DisposeAsync().ConfigureAwait(false);
        View.Dispose();
        Queries.Dispose();
        _source?.Dispose();
        Ws.Dispose();
        _lock.Dispose();
        _life.Dispose();
        _search.Dispose();
        _big.Dispose();
        _wake.Dispose();
    }

    sealed class Direct<T>(Action<T> a) : IProgress<T>
    {
        public void Report(T v) => a(v);
    }

    /// <summary>검색과 저장이 도는 동안 PC가 잠들지 않게 한다. 화면은 꺼져도 된다.</summary>
    sealed class KeepAwake : IDisposable
    {
        static int _n;
        static readonly Lock Gate = new();
        static Thread? _t;
        static readonly AutoResetEvent Bell = new(false);
        public KeepAwake()
        {
            lock (Gate)
            {
                _n++;
                if (_t is null)
                {
                    _t = new Thread(Loop)
                    {
                        IsBackground = true,
                        Name = "keep-awake"
                    };
                    _t.Start();
                }

                Bell.Set();
            }
        }

        public void Dispose()
        {
            lock (Gate)
                _n--;
            Bell.Set();
        }

        // 이 설정은 부른 스레드에 붙으므로 한 스레드가 맡아 켜고 끈다.
        static void Loop()
        {
            for (; ; )
            {
                Bell.WaitOne();
                int n;
                lock (Gate)
                    n = _n;
                Native.Win32.SetThreadExecutionState(n > 0 ? 0x80000001 : 0x80000000);
            }
        }
    }
}
