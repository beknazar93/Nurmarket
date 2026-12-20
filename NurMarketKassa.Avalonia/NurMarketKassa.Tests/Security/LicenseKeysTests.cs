using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Security;

/// <summary>2026-12-19 (решение владельца «делай как рекомендуешь»): серийные ключи платных функций в коде только отпечатками SHA-256,
/// мастер-ключ — только в отладочной сборке/у тестировщика и один раз за запуск. Настоящих ключей в тестах нет — проверка через
/// подменный набор отпечатков и функцию LicenseKeys.Fingerprint.</summary>
[Collection("Wave5Database")]
public sealed class LicenseKeysTests
{
    private const string FakeNew = "NMK-FAKE-AAAA-BBBB-CCCC-DDDD-PERM";
    private const string FakeOld = "NMK-FAKE-OLD1-PERM";

    private static Dictionary<string, string> Hashes(string slug, string key) =>
        new(StringComparer.OrdinalIgnoreCase) { [slug] = LicenseKeys.Fingerprint(key) };

    [Fact]
    public void PermanentSerial_NewKeyAccepted_NormalizedByCaseAndEdges_OldKeyRejected()
    {
        var hashes = Hashes("loyalty", FakeNew);
        LicenseKeys.IsPermanentSerial("loyalty", FakeNew, hashes).Should().BeTrue();
        LicenseKeys.IsPermanentSerial("loyalty", "  " + FakeNew.ToLowerInvariant() + "\n", hashes).Should().BeTrue("регистр и пробелы по краям не важны");
        LicenseKeys.IsPermanentSerial("loyalty", FakeOld, hashes).Should().BeFalse("новый ввод старого ключа не принимается");
        LicenseKeys.IsPermanentSerial("timesheet", FakeNew, hashes).Should().BeFalse("ключ чужой функции не подходит");
        LicenseKeys.IsPermanentSerial("loyalty", "", hashes).Should().BeFalse();
        LicenseKeys.IsPermanentSerial("loyalty", null, hashes).Should().BeFalse();
    }

    [Fact]
    public void PermanentSerial_RealTable_HasNoPlainKeys_AndRejectsGuesses()
    {
        foreach (var slug in new[] { "loyalty", "timesheet", "analytics", "language", "pricetag", "labeleditor", "bulktag", "theme", "scales", "telegram", "shiftstats", "export", "repair", "trade_in", "ai" })
            LicenseKeys.IsPermanentSerial(slug, "NMK-LOYAL-0000-PERM").Should().BeFalse($"{slug}: подбор по короткому шаблону не должен проходить");
        LicenseKeys.IsPermanentSerial("nonexistent", FakeNew).Should().BeFalse();
    }

    [Fact]
    public void Fingerprint_IsSha256OfTrimmedUpperKey()
    {
        var f = LicenseKeys.Fingerprint(" abc ");
        f.Should().HaveLength(64).And.MatchRegex("^[0-9a-f]{64}$");
        f.Should().Be(LicenseKeys.Fingerprint("ABC"));
        f.Should().NotBe(LicenseKeys.Fingerprint("ABD"));
    }

    [Fact]
    public void MasterSerial_NotAcceptedWhenBuildDoesNotAllowIt_OrWrongKey()
    {
        var hash = LicenseKeys.Fingerprint("TEST-MASTER-KEY");
        LicenseKeys.IsMasterSerial("test-master-key", true, hash).Should().BeTrue();
        LicenseKeys.IsMasterSerial("test-master-key", false, hash).Should().BeFalse("в рабочей сборке у обычного клиента мастер-ключ выключен");
        LicenseKeys.IsMasterSerial("other", true, hash).Should().BeFalse();
        LicenseKeys.IsMasterSerial("", true, hash).Should().BeFalse();
    }

    [Fact]
    public void AlreadyActivatedFeature_StaysUnlocked_AfterUpdate_AndMasterWindowIsOneShotPerRun()
    {
        var prefs = UserPreferences.Instance;
        var saved = (prefs.ScalesUnlocked, prefs.LoyaltyEnabled, prefs.MasterAccessExpiresAtUtc,
            prefs.MasterUnlockedFeatureFlags.ToList(), prefs.MasterUnlockedThemeIds.ToList());
        LicenseKeys.ResetMasterSessionForTests();
        try
        {
            // Клиент активировал «Весы» ещё старым ключом: хранится только флаг, сам ключ не перепроверяется.
            prefs.ScalesUnlocked = true;
            prefs.MasterAccessExpiresAtUtc = null;
            prefs.MasterUnlockedFeatureFlags.Clear();
            prefs.MasterUnlockedThemeIds.Clear();
            LicenseKeys.ExpireIfDue();
            prefs.ScalesUnlocked.Should().BeTrue("обновление не сбрасывает уже сделанную активацию");

            // Мастер-доступ: окно 15 минут отсчитывается один раз, повторный ввод его не продлевает.
            LicenseKeys.ActivateMasterAccessFor("loyalty");
            var first = prefs.MasterAccessExpiresAtUtc;
            first.Should().NotBeNull();
            LicenseKeys.ActivateMasterAccessFor("timesheet");
            prefs.MasterAccessExpiresAtUtc.Should().Be(first, "повторный ввод не продлевает срок");
            LicenseKeys.MasterSessionSpent.Should().BeFalse("пока окно открыто");

            // Окно истекло: закрывается только то, что открыл мастер-ключ; постоянная активация остаётся; ключ в этом запуске потрачен.
            prefs.LoyaltyEnabled = true;
            prefs.MasterAccessExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
            LicenseKeys.ExpireIfDue();
            prefs.LoyaltyEnabled.Should().BeFalse();
            prefs.ScalesUnlocked.Should().BeTrue("постоянная активация мастер-окном не затрагивается");
            LicenseKeys.MasterSessionSpent.Should().BeTrue("повторный ввод мастер-ключа в этом запуске не принимается");
        }
        finally
        {
            (prefs.ScalesUnlocked, prefs.LoyaltyEnabled, prefs.MasterAccessExpiresAtUtc) = (saved.Item1, saved.Item2, saved.Item3);
            prefs.MasterUnlockedFeatureFlags.Clear(); prefs.MasterUnlockedFeatureFlags.AddRange(saved.Item4);
            prefs.MasterUnlockedThemeIds.Clear(); prefs.MasterUnlockedThemeIds.AddRange(saved.Item5);
            LicenseKeys.ResetMasterSessionForTests();
        }
    }

    /// <summary>2026-12-19: мастер-ключ автономного режима — только отпечаток; верный ключ принимается лишь там, где мастер-ключ разрешён.</summary>
    [Fact]
    public void AutonomousMasterKey_AcceptedOnlyWhenAllowed_AndByFingerprint()
    {
        var hash = LicenseKeys.Fingerprint("TEST-AUTO-KEY");
        NurMarketKassa.Services.AutonomousAuthService.IsMasterTestKey(" test-auto-key ", true, hash).Should().BeTrue();
        NurMarketKassa.Services.AutonomousAuthService.IsMasterTestKey("test-auto-key", false, hash).Should().BeFalse("в рабочей сборке у клиента ключ выключен");
        NurMarketKassa.Services.AutonomousAuthService.IsMasterTestKey("other", true, hash).Should().BeFalse();
        NurMarketKassa.Services.AutonomousAuthService.IsMasterTestKey(null, true, hash).Should().BeFalse();
    }

    /// <summary>Прежний открытый ключ автономного режима (значение сюда не вписано — только его отпечаток) перевыпущен и не принимается.</summary>
    [Fact]
    public void AutonomousMasterKey_RetiredPlainKey_IsNoLongerTheStoredFingerprint()
    {
        const string retiredFingerprint = "10d300bd87720a46db9dfa0353b4d6fbe3e9ef61a29b2621610706a69fc68347";
        var field = typeof(NurMarketKassa.Services.AutonomousAuthService).GetField("MasterTestActivationKeySha256",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        field.Should().NotBeNull();
        var current = (string)field!.GetRawConstantValue()!;
        current.Should().MatchRegex("^[0-9a-f]{64}$");
        current.Should().NotBe(retiredFingerprint, "старый открытый ключ больше не принимается");
        NurMarketKassa.Services.AutonomousAuthService.IsMasterTestKey("ANY", true, retiredFingerprint).Should().BeFalse();
    }
}
