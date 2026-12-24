using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Packages;

namespace NurMarketKassa.Tests.Modules;

/// <summary>2026-12-23 (ТЗ «Докачка модулей Маркетплейса», этапы 0–1): формат пакета, подпись, хэши, защита от «..» и zip-бомбы, установка (staging → rename),
/// не больше 2 версий, откат, отзыв, карантин, сверка каталога, докачка Range. Ключи — свои тестовые; папки — временные (никаких настоящих данных кассы).</summary>
public sealed class ModulePackageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-mod-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private static readonly Version App = new(1, 18, 15);

    public ModulePackageTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        _key.Dispose();
        _otherKey.Dispose();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private IReadOnlyList<byte[]> Keys => [_key.ExportSubjectPublicKeyInfo()];

    private static Dictionary<string, string> Five(string ru) => new() { ["ru"] = ru, ["ky"] = ru + " ky", ["en"] = ru + " en", ["tr"] = ru + " tr", ["uz"] = ru + " uz" };

    private static readonly string Svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><path d=\"M4,4 L20,4 L20,20 Z\"/></svg>";

    private static Dictionary<string, byte[]> DefaultFiles() => new()
    {
        ["icon.svg"] = Encoding.UTF8.GetBytes(Svg),
        ["card.json"] = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["schema"] = "nurcrm.module-card/1", ["module"] = "meat_counter", ["color"] = "#8A2432",
            ["title"] = Five("Мясной отдел"), ["short_line"] = Five("Наборы для плова"), ["description"] = Five("Что делает модуль"),
            ["how_to_use"] = new[] { Five("Шаг 1"), Five("Шаг 2") }, ["for_whom"] = new[] { Five("Мясные магазины") },
        })),
    };

    /// <summary>Собрать пакет как tools/release/pack_module.py. Ручки для порчи: tamper — правка после подписи, extra — лишний файл, signer — чужой ключ.</summary>
    private string Build(string version = "1.0.0", Dictionary<string, byte[]>? files = null, Action<Dictionary<string, object?>>? editManifest = null,
        ECDsa? signer = null, Action<Dictionary<string, byte[]>>? tamper = null, Dictionary<string, byte[]>? extra = null, string? name = null, bool forgeSig = false)
    {
        files ??= DefaultFiles();
        var manifest = new Dictionary<string, object?>
        {
            ["schema_version"] = 1, ["module"] = "meat_counter", ["package_id"] = "meat_counter.content", ["version"] = version, ["kind"] = "content",
            ["engine_level"] = 1, ["platforms"] = new[] { "win", "linux", "android" }, ["min_app_version"] = "1.18.15", ["max_app_version"] = null,
            ["icon"] = "icon.svg", ["title"] = Five("Мясной отдел"), ["description"] = Five("Что делает модуль"),
            ["files"] = files.Select(f => new Dictionary<string, object> { ["path"] = f.Key, ["size"] = f.Value.LongLength, ["sha256"] = Convert.ToHexString(SHA256.HashData(f.Value)).ToLowerInvariant() }).ToList(),
        };
        editManifest?.Invoke(manifest);
        var mBytes = JsonSerializer.SerializeToUtf8Bytes(manifest);
        var sig = (signer ?? _key).SignData(mBytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        if (forgeSig)
            sig[^1] ^= 0x55;
        var content = files.ToDictionary(k => k.Key, v => v.Value);
        tamper?.Invoke(content);
        if (extra is not null)
            foreach (var (k, v) in extra)
                content[k] = v;
        var path = Path.Combine(_dir, name ?? $"pkg-{Guid.NewGuid():N}.zip");
        using (var fs = File.Create(path))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            void Add(string n, byte[] b)
            {
                using var s = zip.CreateEntry(n, CompressionLevel.Optimal).Open();
                s.Write(b);
            }
            Add("manifest.json", mBytes);
            Add("manifest.sig", Encoding.ASCII.GetBytes(Convert.ToBase64String(sig)));
            foreach (var (k, v) in content)
                Add(k, v);
        }
        return path;
    }

    private ModuleStore NewStore() => new(Path.Combine(_dir, "Modules"), () => Keys, () => App);

    private static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    // ───────────────────────────── этап 0: проверка пакета ─────────────────────────────

    [Fact]
    public void Valid_package_passes()
    {
        var r = ModulePackageVerifier.VerifyFile(Build(), Keys);
        r.Status.Should().Be(ModuleVerifyStatus.Ok);
        r.Manifest!.Module.Should().Be("meat_counter");
        r.Manifest.Files.Should().HaveCount(2);
    }

    [Fact]
    public void Forged_signature_is_rejected() =>
        ModulePackageVerifier.VerifyFile(Build(forgeSig: true), Keys).Status.Should().Be(ModuleVerifyStatus.BadSignature);

    [Fact]
    public void Foreign_key_is_rejected() =>
        ModulePackageVerifier.VerifyFile(Build(signer: _otherKey), Keys).Status.Should().Be(ModuleVerifyStatus.BadSignature);

    [Fact]
    public void Changed_file_is_rejected() =>
        ModulePackageVerifier.VerifyFile(Build(tamper: c => c["card.json"] = Encoding.UTF8.GetBytes("{\"x\":1}")), Keys)
            .Status.Should().BeOneOf(ModuleVerifyStatus.HashMismatch, ModuleVerifyStatus.SizeMismatch);

    [Fact]
    public void Changed_file_same_size_is_rejected_by_hash()
    {
        var path = Build(tamper: c =>
        {
            var b = (byte[])c["icon.svg"].Clone();
            b[^3] = (byte)(b[^3] == (byte)'a' ? 'b' : 'a');
            c["icon.svg"] = b;
        });
        ModulePackageVerifier.VerifyFile(path, Keys).Status.Should().Be(ModuleVerifyStatus.HashMismatch);
    }

    [Fact]
    public void Extra_file_is_rejected() =>
        ModulePackageVerifier.VerifyFile(Build(extra: new() { ["evil.json"] = "{}"u8.ToArray() }), Keys).Status.Should().Be(ModuleVerifyStatus.ExtraFile);

    [Fact]
    public void Executable_file_is_rejected() =>
        ModulePackageVerifier.VerifyFile(Build(extra: new() { ["plugin.dll"] = [1, 2, 3] }), Keys).Status.Should().Be(ModuleVerifyStatus.UnsafePath);

    [Theory]
    [InlineData("../evil.json")]
    [InlineData("media/../../evil.json")]
    [InlineData("/abs.json")]
    [InlineData("C:/abs.json")]
    [InlineData("media\\evil.json")]
    public void Unsafe_path_in_zip_is_rejected(string path) =>
        ModulePackageVerifier.VerifyFile(Build(extra: new() { [path] = "{}"u8.ToArray() }), Keys).Status.Should().Be(ModuleVerifyStatus.UnsafePath);

    [Fact]
    public void Unsafe_path_in_signed_manifest_is_rejected()
    {
        var files = DefaultFiles();
        files["../up.json"] = "{}"u8.ToArray();
        // В zip такой файл не попадёт (отсеется раньше), поэтому проверяем сам разбор манифеста.
        var r = ModulePackageVerifier.VerifyFile(Build(files: files), Keys);
        r.Status.Should().Be(ModuleVerifyStatus.UnsafePath);
        ModulePackageFormat.IsSafeRelativePath("../up.json").Should().BeFalse();
    }

    [Fact]
    public void Too_large_zip_is_rejected()
    {
        var path = Path.Combine(_dir, "big.zip");
        using (var fs = File.Create(path))
            fs.SetLength(ModulePackageFormat.MaxPackageBytes + 1);
        ModulePackageVerifier.VerifyFile(path, Keys).Status.Should().Be(ModuleVerifyStatus.TooLarge);
    }

    [Fact]
    public void Zip_bomb_is_rejected()
    {
        var files = DefaultFiles();
        files["media/zeros.json"] = new byte[3 * 1024 * 1024]; // 3 МБ нулей жмутся в сотни раз
        ModulePackageVerifier.VerifyFile(Build(files: files), Keys).Status.Should().Be(ModuleVerifyStatus.ZipBomb);
    }

    [Fact]
    public void Missing_listed_file_is_rejected() =>
        ModulePackageVerifier.VerifyFile(Build(tamper: c => c.Remove("card.json")), Keys).Status.Should().Be(ModuleVerifyStatus.MissingFile);

    [Fact]
    public void Manifest_without_five_languages_is_rejected() =>
        ModulePackageVerifier.VerifyFile(Build(editManifest: m => m["description"] = new Dictionary<string, string> { ["ru"] = "только русский" }), Keys)
            .Status.Should().Be(ModuleVerifyStatus.BadManifest);

    [Fact]
    public void Manifest_without_min_app_version_is_rejected() =>
        ModulePackageVerifier.VerifyFile(Build(editManifest: m => m.Remove("min_app_version")), Keys).Status.Should().Be(ModuleVerifyStatus.BadManifest);

    [Fact]
    public void Embedded_key_is_the_project_key()
    {
        ModuleSigningKeys.Trusted.Should().NotBeEmpty();
        ModuleSigningKeys.KeyId(ModuleSigningKeys.Trusted[0]).Should().Be("nurcrm-mod-d03ae056a7fb8356");
        ModulePackageVerifier.VerifyFile(Build(), ModuleSigningKeys.Trusted).Status.Should().Be(ModuleVerifyStatus.BadSignature, "тестовый ключ программе не известен");
    }

    // ───────────────────────────── этап 1: установка ─────────────────────────────

    [Fact]
    public void Install_is_atomic_and_keeps_two_versions()
    {
        var store = NewStore();
        foreach (var v in new[] { "1.0.0", "1.0.1", "1.0.2" })
        {
            var zip = Build(v);
            store.InstallFromZip(zip, Sha(zip)).Status.Should().Be(ModuleInstallStatus.Installed);
        }
        var p = store.Find("meat_counter.content")!;
        p.Current.Should().Be("1.0.2");
        p.Previous.Should().Be("1.0.1");
        Directory.GetDirectories(Path.Combine(store.Root, "meat_counter")).Select(Path.GetFileName).Should().BeEquivalentTo("1.0.1", "1.0.2");
        Directory.Exists(store.StagingRoot).Should().BeTrue();
        Directory.GetDirectories(store.StagingRoot).Should().BeEmpty("распаковка убрана");
        File.Exists(Path.Combine(store.Root, "modules.json")).Should().BeTrue();
        // Повторно тот же — не ставим.
        var again = Build("1.0.2");
        store.InstallFromZip(again, Sha(again)).Status.Should().Be(ModuleInstallStatus.AlreadyInstalled);
    }

    [Fact]
    public void Bad_package_leaves_nothing_installed()
    {
        var store = NewStore();
        var zip = Build(forgeSig: true);
        store.InstallFromZip(zip, Sha(zip)).Status.Should().Be(ModuleInstallStatus.Rejected);
        store.All.Should().BeEmpty();
        Directory.Exists(Path.Combine(store.Root, "meat_counter")).Should().BeFalse();
    }

    [Fact]
    public void Downgrade_needs_rollback_flag()
    {
        var store = NewStore();
        var z2 = Build("2.0.0");
        store.InstallFromZip(z2, Sha(z2));
        var z1 = Build("1.0.0");
        store.InstallFromZip(z1, Sha(z1)).Status.Should().Be(ModuleInstallStatus.Downgrade);
        store.InstallFromZip(z1, Sha(z1), allowRollback: true).Status.Should().Be(ModuleInstallStatus.Installed);
        store.Find("meat_counter.content")!.Current.Should().Be("1.0.0");
    }

    [Fact]
    public void Package_for_newer_app_is_not_installed()
    {
        var store = NewStore();
        var zip = Build(editManifest: m => m["min_app_version"] = "1.19.0");
        store.InstallFromZip(zip, Sha(zip)).Status.Should().Be(ModuleInstallStatus.NotForThisApp);
        var zip2 = Build(editManifest: m => m["engine_level"] = 2);
        store.InstallFromZip(zip2, Sha(zip2)).Status.Should().Be(ModuleInstallStatus.NotForThisApp);
        store.All.Should().BeEmpty();
    }

    [Fact]
    public void Revoke_rolls_back_or_turns_off()
    {
        var store = NewStore();
        var z1 = Build("1.0.0");
        store.InstallFromZip(z1, Sha(z1));
        var z2 = Build("1.0.1");
        store.InstallFromZip(z2, Sha(z2));
        store.Revoke("meat_counter.content", "1.0.1");
        var p = store.Find("meat_counter.content")!;
        p.Current.Should().Be("1.0.0");
        p.State.Should().Be(ModuleInstallState.Ok);
        store.Revoke("meat_counter.content", "1.0.0");
        store.Find("meat_counter.content")!.State.Should().Be(ModuleInstallState.Revoked);
        store.ActiveDir(store.Find("meat_counter.content")!).Should().BeNull();
    }

    [Fact]
    public void Broken_installed_card_goes_to_quarantine_and_builtin_is_used()
    {
        var store = NewStore();
        var z1 = Build("1.0.0");
        store.InstallFromZip(z1, Sha(z1));
        var svc = new ModulePackages(store) { Keys = () => Keys, AppVersion = () => App };
        svc.CardOf("meat_counter")!.Title.Pick("ru").Should().Be("Мясной отдел");
        svc.StateOf("meat_counter").Kind.Should().Be(ModulePackageUiKind.Installed);

        // Кто-то испортил файл на диске после установки (тот же размер — проверка по sha256 при чтении).
        var card = Path.Combine(store.Root, "meat_counter", "1.0.0", "card.json");
        var bytes = File.ReadAllBytes(card);
        bytes[10] = (byte)(bytes[10] == (byte)'x' ? 'y' : 'x');
        File.WriteAllBytes(card, bytes);

        var svc2 = new ModulePackages(NewStore()) { Keys = () => Keys, AppVersion = () => App };
        svc2.CardOf("meat_counter").Should().BeNull("сломанный пакет не показывается — карточка встроенная");
        svc2.StateOf("meat_counter").Kind.Should().Be(ModulePackageUiKind.Quarantine);
        svc2.StateOf("meat_counter").Label.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Card_reads_texts_icon_and_steps()
    {
        var files = DefaultFiles();
        files["media/step-1.webp"] = [1, 2, 3, 4];
        var card = JsonSerializer.Deserialize<Dictionary<string, object>>(files["card.json"])!;
        card["steps"] = new[] { new Dictionary<string, object> { ["image"] = "step-1", ["caption"] = Five("Кадр") } };
        files["card.json"] = JsonSerializer.SerializeToUtf8Bytes(card);
        var store = NewStore();
        var zip = Build(files: files);
        store.InstallFromZip(zip, Sha(zip)).Status.Should().Be(ModuleInstallStatus.Installed);
        var c = new ModulePackages(store) { Keys = () => Keys, AppVersion = () => App }.CardOf("meat_counter")!;
        c.HowTo.Should().HaveCount(2);
        c.ShortLine!.Pick("ky").Should().Be("Наборы для плова ky");
        c.Color.Should().Be("#8A2432");
        c.IconPathData.Should().Be("M4,4 L20,4 L20,20 Z");
        c.Steps.Should().ContainSingle(s => s.FileStem == "step-1");
        c.ReadMedia("media/step-1.webp").Should().Equal(1, 2, 3, 4);
        c.ReadMedia("../modules.json").Should().BeNull();
    }

    // ───────────────────────────── каталог ─────────────────────────────

    private static ModuleCatalogEntry Entry(string version, bool paid = false, bool revoked = false, bool rollback = false, string min = "1.18.15", int engine = 1) => new()
    {
        Module = "meat_counter", PackageId = "meat_counter.content", Version = version, Sha256 = new string('a', 64), Size = 100,
        Url = "api/main/marketplace/modules/packages/x/download/", Paid = paid, Revoked = revoked, Rollback = rollback, MinAppVersion = min, EngineLevel = engine,
    };

    private static InstalledModulePackage Have(string current, string? previous = null) =>
        new() { PackageId = "meat_counter.content", Module = "meat_counter", Kind = "content", Current = current, Previous = previous };

    [Fact]
    public void Planner_downloads_newest_fitting_version()
    {
        var plan = ModuleCatalogPlanner.Plan([Entry("1.0.0"), Entry("1.1.0"), Entry("2.0.0", min: "1.19.0")], [], App, "win", _ => true);
        plan.Should().ContainSingle(p => p.Action == ModulePlanAction.Download).Which.Entry!.Version.Should().Be("1.1.0");
    }

    [Fact]
    public void Planner_reports_newer_app_needed()
    {
        var plan = ModuleCatalogPlanner.Plan([Entry("2.0.0", engine: 2)], [Have("1.0.0")], App, "win", _ => true);
        plan.Should().ContainSingle().Which.Action.Should().Be(ModulePlanAction.NeedsNewerApp);
    }

    [Fact]
    public void Planner_does_not_download_paid_without_right()
    {
        ModuleCatalogPlanner.Plan([Entry("1.0.0", paid: true)], [], App, "win", _ => false).Should().ContainSingle().Which.Action.Should().Be(ModulePlanAction.NoRight);
        ModuleCatalogPlanner.Plan([Entry("1.0.0", paid: true)], [], App, "win", _ => true).Should().ContainSingle().Which.Action.Should().Be(ModulePlanAction.Download);
    }

    [Fact]
    public void Planner_revokes_and_ignores_old_without_rollback()
    {
        var plan = ModuleCatalogPlanner.Plan([Entry("1.0.1", revoked: true), Entry("1.0.0")], [Have("1.0.1", "1.0.0")], App, "win", _ => true);
        plan.Should().Contain(p => p.Action == ModulePlanAction.Revoke && p.RevokeVersion == "1.0.1");
        plan.Should().NotContain(p => p.Action == ModulePlanAction.Download, "1.0.0 старее, без пометки rollback не качаем");
        ModuleCatalogPlanner.Plan([Entry("1.0.0", rollback: true), Entry("1.0.1")], [Have("1.0.1")], App, "win", _ => true)
            .Should().ContainSingle(p => p.Action == ModulePlanAction.Download).Which.Entry!.Version.Should().Be("1.0.0");
        ModuleCatalogPlanner.Plan([Entry("1.0.1")], [Have("1.0.1")], App, "win", _ => true).Should().BeEmpty("уже стоит");
    }

    [Fact]
    public void Catalog_parses_sample_shape_and_requires_hash_and_size()
    {
        var json = """
        {"schema_version":1,"packages":[
          {"module":"meat_counter","package_id":"meat_counter.content","version":"1.0.0","kind":"content","engine_level":1,"platforms":["win"],
           "min_app_version":"1.18.15","size":9524,"sha256":"447320315e20ddde704003e713a64e27fcf71bc4ced97abca4706d67cebd8f6f","url":"https://app.nurcrm.kg/api/x/","paid":false},
          {"module":"meat_counter","package_id":"meat_counter.content","version":"1.0.1","size":10,"url":"api/x/"},
          {"module":"../evil","package_id":"x","version":"1.0.0","size":10,"sha256":"447320315e20ddde704003e713a64e27fcf71bc4ced97abca4706d67cebd8f6f","url":"api/x/"}
        ]}
        """;
        using var doc = JsonDocument.Parse(json);
        var list = ModuleCatalogEntry.ParseList(doc.RootElement);
        list.Should().ContainSingle();
        list[0].Paid.Should().BeFalse();
        list[0].Platforms.Should().Equal("win");
    }

    // ───────────────────────────── докачка ─────────────────────────────

    /// <summary>Сервер-заглушка: отдаёт файл, умеет Range; первый ответ обрывает на середине.</summary>
    private sealed class RangeServer(byte[] data, bool supportRange = true, int breakFirstAt = -1)
    {
        public int Requests;
        public readonly List<long?> RangeFrom = new();

        public Task<HttpResponseMessage?> Send(HttpRequestMessage req, CancellationToken ct)
        {
            Requests++;
            var from = req.Headers.Range?.Ranges.First().From;
            RangeFrom.Add(from);
            HttpResponseMessage resp;
            if (from is { } f && supportRange)
            {
                resp = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(data[(int)f..]) };
                resp.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(f, data.Length - 1, data.Length);
            }
            else
            {
                var body = Requests == 1 && breakFirstAt > 0 ? (Stream)new BreakingStream(data, breakFirstAt) : new MemoryStream(data);
                resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) };
            }
            return Task.FromResult<HttpResponseMessage?>(resp);
        }
    }

    private sealed class BreakingStream(byte[] data, int breakAt) : MemoryStream(data)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Position >= breakAt)
                throw new IOException("обрыв связи");
            return base.Read(buffer, offset, (int)Math.Min(count, breakAt - Position));
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position >= breakAt)
                throw new IOException("обрыв связи");
            return base.ReadAsync(buffer[..(int)Math.Min(buffer.Length, breakAt - Position)], cancellationToken);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Task.FromResult(Read(buffer, offset, count));
    }

    private static ModuleCatalogEntry EntryFor(byte[] data) => new()
    {
        Module = "meat_counter", PackageId = "meat_counter.content", Version = "1.0.0", Size = data.Length,
        Sha256 = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant(), Url = "https://example.test/p.zip",
    };

    [Fact]
    public async Task Download_resumes_with_range_after_break()
    {
        var data = RandomNumberGenerator.GetBytes(300_000);
        var server = new RangeServer(data, breakFirstAt: 100_000);
        var d = new ModulePackageDownloader(server.Send, (_, _) => Task.CompletedTask);
        var r = await d.DownloadAsync(EntryFor(data), new Uri("https://example.test/p.zip"), Path.Combine(_dir, "dl"), null, default);
        r.Status.Should().Be(ModuleDownloadStatus.Ok);
        File.ReadAllBytes(r.Path!).Should().Equal(data);
        server.RangeFrom.Should().HaveCount(2);
        server.RangeFrom[1].Should().BeGreaterThan(0, "вторая попытка — докачка с места обрыва");
    }

    [Fact]
    public async Task Download_restarts_when_server_ignores_range()
    {
        var data = RandomNumberGenerator.GetBytes(200_000);
        var server = new RangeServer(data, supportRange: false, breakFirstAt: 50_000);
        var d = new ModulePackageDownloader(server.Send, (_, _) => Task.CompletedTask);
        var r = await d.DownloadAsync(EntryFor(data), new Uri("https://example.test/p.zip"), Path.Combine(_dir, "dl"), null, default);
        r.Status.Should().Be(ModuleDownloadStatus.Ok);
        File.ReadAllBytes(r.Path!).Should().Equal(data);
    }

    [Fact]
    public async Task Download_with_wrong_hash_is_deleted()
    {
        var data = RandomNumberGenerator.GetBytes(10_000);
        var entry = EntryFor(data) with { Sha256 = new string('0', 64) };
        var d = new ModulePackageDownloader(new RangeServer(data).Send, (_, _) => Task.CompletedTask);
        var r = await d.DownloadAsync(entry, new Uri("https://example.test/p.zip"), Path.Combine(_dir, "dl"), null, default);
        r.Status.Should().Be(ModuleDownloadStatus.HashMismatch);
        Directory.GetFiles(Path.Combine(_dir, "dl")).Should().BeEmpty();
    }

    [Fact]
    public async Task Download_waits_while_payment_window_is_open()
    {
        var data = RandomNumberGenerator.GetBytes(1000);
        var paused = 3;
        var server = new RangeServer(data);
        var d = new ModulePackageDownloader(server.Send, (_, _) => { paused--; return Task.CompletedTask; }) { PauseProbe = () => paused > 0 };
        var r = await d.DownloadAsync(EntryFor(data), new Uri("https://example.test/p.zip"), Path.Combine(_dir, "dl"), null, default);
        r.Status.Should().Be(ModuleDownloadStatus.Ok);
        paused.Should().Be(0, "пока окно оплаты открыто, запрос не уходил");
    }

    // ───────────────────────────── весь путь: запасной каталог → скачивание → установка ─────────────────────────────

    [Fact]
    public async Task Fallback_catalog_installs_free_package_and_skips_paid()
    {
        var zip = Build("1.0.0");
        var zipBytes = File.ReadAllBytes(zip);
        // 2026-12-24 (аудит №8, п. 4): запасной каталог — с номером seq и сроком expires_at, подпись с префиксом назначения «nurcrm-catalog-v1»
        var catalog = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema_version = 1,
            seq = 1,
            expires_at = DateTime.UtcNow.AddDays(10).ToString("o"),
            packages = new object[]
            {
                new { module = "meat_counter", package_id = "meat_counter.content", version = "1.0.0", kind = "content", engine_level = 1, min_app_version = "1.18.15",
                      size = zipBytes.Length, sha256 = Sha(zip), url = "https://example.test/meat.zip", paid = false },
                new { module = "carcasses", package_id = "carcasses.content", version = "1.0.0", kind = "content", engine_level = 1, min_app_version = "1.18.15",
                      size = 10, sha256 = new string('b', 64), url = "https://example.test/paid.zip", paid = true },
            },
        });
        var catalogSig = Encoding.ASCII.GetBytes(Convert.ToBase64String(_key.SignData(ModuleSigningKeys.WithDomain(ModuleSigningKeys.CatalogDomain, catalog),
            HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)));
        var asked = new List<string>();
        Task<HttpResponseMessage?> Send(HttpRequestMessage req, CancellationToken ct)
        {
            var url = req.RequestUri!.ToString();
            asked.Add(url);
            byte[]? body = url switch
            {
                "https://example.test/modules-catalog.json" => catalog,
                "https://example.test/modules-catalog.json.sig" => catalogSig,
                "https://example.test/meat.zip" => zipBytes,
                _ => null,
            };
            return Task.FromResult<HttpResponseMessage?>(body is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        }

        var svc = new ModulePackages(NewStore())
        {
            Keys = () => Keys, AppVersion = () => App, ApiProvider = () => null, ModuleIsOn = _ => false,
            FallbackCatalogUrlOverride = "https://example.test/modules-catalog.json", PublicSenderOverride = Send, DelayOverride = (_, _) => Task.CompletedTask,
        };
        await svc.CheckNowAsync();
        svc.Store.Find("meat_counter.content")!.Current.Should().Be("1.0.0");
        svc.CardOf("meat_counter")!.Title.Pick("ru").Should().Be("Мясной отдел");
        svc.StateOf("meat_counter").Kind.Should().Be(ModulePackageUiKind.Installed);
        asked.Should().NotContain("https://example.test/paid.zip", "платное из открытого каталога не качается");
        svc.StateOf("carcasses").Kind.Should().Be(ModulePackageUiKind.None);
    }

    [Fact]
    public async Task Fallback_catalog_with_bad_signature_is_ignored()
    {
        var catalog = "{\"packages\":[]}"u8.ToArray();
        var badSig = Encoding.ASCII.GetBytes(Convert.ToBase64String(_otherKey.SignData(catalog, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)));
        Task<HttpResponseMessage?> Send(HttpRequestMessage req, CancellationToken ct) => Task.FromResult<HttpResponseMessage?>(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new ByteArrayContent(req.RequestUri!.ToString().EndsWith(".sig") ? badSig : catalog) });
        var svc = new ModulePackages(NewStore())
        {
            Keys = () => Keys, AppVersion = () => App, ApiProvider = () => null,
            FallbackCatalogUrlOverride = "https://example.test/modules-catalog.json", PublicSenderOverride = Send,
        };
        (await svc.LoadCatalogAsync(default)).Should().BeNull();
    }

    [Fact]
    public void State_labels_exist_on_all_languages()
    {
        foreach (var kind in Enum.GetValues<ModulePackageUiKind>().Where(k => k != ModulePackageUiKind.None))
            new ModulePackageUiState(kind, 40, "1.0.0").Label.Should().NotBeNullOrWhiteSpace();
        new ModulePackageUiState(ModulePackageUiKind.Downloading, 40).Label.Should().Contain("40");
    }
}
