using System.Reflection;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Subscription;

/// <summary>2026-11-30 (задача H): «истёк срок подписки → возвращать на экран входа, а не выкидывать с ошибкой». Общий механизм кассы и программы владельца:
/// <see cref="SubscriptionLoginGate"/> — пометка причины, текст на 5 языках и сверка с сервером перед выходом посреди работы (оплатили — не выкидываем по старой дате).</summary>
[Collection("ServerAddonsStatic")] // трогает общие LastCompany / дату подписки — вместе с тестами тарифов, которые читают те же статические поля
public sealed class SubscriptionLoginGateTests : IDisposable
{
    private readonly string? _savedEnd = UserPreferences.Instance.SubscriptionEndDateRaw;
    private readonly CompanyDto? _savedCompany = CompanyInfoService.LastCompany;
    private static readonly PropertyInfo LastCompanyProp = typeof(CompanyInfoService).GetProperty(nameof(CompanyInfoService.LastCompany))!;

    public SubscriptionLoginGateTests()
    {
        LastCompanyProp.SetValue(null, null);
        SubscriptionLoginGate.Clear();
        GateAuthProxy.Reset();
    }

    public void Dispose()
    {
        LastCompanyProp.SetValue(null, _savedCompany);
        UserPreferences.Instance.SubscriptionEndDateRaw = _savedEnd;
        CompanyInfoService.ResetEnsureForTests(); // забыть подставной api и подмену применения компании
        CompanyInfoService.ApplyLoadedOverride = null;
        SubscriptionLoginGate.Clear();
    }

    public class GateAuthProxy : DispatchProxy
    {
        public static int CompanyCalls;
        public static string? ServerEndDate;
        public static bool ServerFails;

        public static void Reset()
        {
            CompanyCalls = 0;
            ServerEndDate = null;
            ServerFails = false;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null)
                return null;
            if (targetMethod.Name == "get_AccessToken")
                return "test-token";
            if (targetMethod.Name == nameof(IAuthApiService.GetCompanyAsync))
            {
                Interlocked.Increment(ref CompanyCalls);
                if (ServerFails)
                    return Task.FromException<CompanyDto?>(new HttpRequestException("нет связи"));
                return Task.FromResult<CompanyDto?>(new CompanyDto { Id = "gate-company", EndDate = ServerEndDate });
            }

            var rt = targetMethod.ReturnType;
            if (rt == typeof(Task))
                return Task.CompletedTask;
            if (rt.IsGenericType && rt.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var inner = rt.GetGenericArguments()[0];
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(inner).Invoke(null, new[] { inner.IsValueType ? Activator.CreateInstance(inner) : null });
            }

            return rt.IsValueType && rt != typeof(void) ? Activator.CreateInstance(rt) : null;
        }
    }

    /// <summary>Подмена применения загруженной компании: без таймеров и сетевых задач полной загрузки; статус считается по end_date ответа.</summary>
    private static void UseServerAnswer(string? endDate)
    {
        GateAuthProxy.ServerEndDate = endDate;
        CompanyInfoService.ApplyLoadedOverride = (company, _) =>
        {
            if (!DateTimeOffset.TryParse(company?.EndDate, out var end))
                return null;
            var left = end - DateTimeOffset.Now;
            return new SubscriptionStatus(left <= TimeSpan.Zero, false, (int)Math.Ceiling(left.TotalDays), end);
        };
    }

    [Fact]
    public void Block_RaisesOnce_AndTakePendingGivesTheTextAndClears()
    {
        SubscriptionLoginGate.IsRaised.Should().BeFalse();
        SubscriptionLoginGate.TakePending().Should().BeNull("вход не отклонялся");

        var end = DateTimeOffset.Now.AddDays(-2);
        SubscriptionLoginGate.Block(new SubscriptionStatus(true, false, -2, end));

        SubscriptionLoginGate.IsRaised.Should().BeTrue();
        SubscriptionLoginGate.TakePending().Should().Be(SubscriptionLoginGate.Text(end));
        SubscriptionLoginGate.IsRaised.Should().BeFalse("причину забирают один раз");
        SubscriptionLoginGate.TakePending().Should().BeNull();
    }

    [Fact]
    public async Task ExpiredAfterServerCheck_NotExpiredLocally_DoesNotAskServer()
    {
        UserPreferences.Instance.SubscriptionEndDateRaw = DateTimeOffset.Now.AddDays(20).ToString("O");
        UseServerAnswer(DateTimeOffset.Now.AddDays(20).ToString("O"));
        var auth = DispatchProxy.Create<IAuthApiService, GateAuthProxy>();

        var result = await SubscriptionLoginGate.ExpiredAfterServerCheckAsync(auth, CancellationToken.None);

        result.Should().BeNull();
        GateAuthProxy.CompanyCalls.Should().Be(0, "срок не истёк — лишних запросов нет");
    }

    [Fact]
    public async Task ExpiredAfterServerCheck_ServerSaysPaid_DoesNotKickOut()
    {
        UserPreferences.Instance.SubscriptionEndDateRaw = DateTimeOffset.Now.AddDays(-1).ToString("O");
        UseServerAnswer(DateTimeOffset.Now.AddDays(30).ToString("O")); // оплатили — сервер отдаёт новую дату
        var auth = DispatchProxy.Create<IAuthApiService, GateAuthProxy>();

        var result = await SubscriptionLoginGate.ExpiredAfterServerCheckAsync(auth, CancellationToken.None);

        result.Should().BeNull("по старой дате не выкидываем, если сервер уже знает про оплату");
        GateAuthProxy.CompanyCalls.Should().Be(1);
    }

    [Fact]
    public async Task ExpiredAfterServerCheck_ServerConfirmsExpired_ReturnsStatus()
    {
        var past = DateTimeOffset.Now.AddDays(-3);
        UserPreferences.Instance.SubscriptionEndDateRaw = past.ToString("O");
        UseServerAnswer(past.ToString("O"));
        var auth = DispatchProxy.Create<IAuthApiService, GateAuthProxy>();

        var result = await SubscriptionLoginGate.ExpiredAfterServerCheckAsync(auth, CancellationToken.None);

        result.Should().NotBeNull();
        result!.IsExpired.Should().BeTrue();
        GateAuthProxy.CompanyCalls.Should().Be(1);
    }

    [Fact]
    public async Task ExpiredAfterServerCheck_ServerUnreachable_DecidesBySavedDate()
    {
        UserPreferences.Instance.SubscriptionEndDateRaw = DateTimeOffset.Now.AddDays(-1).ToString("O");
        UseServerAnswer(null);
        GateAuthProxy.ServerFails = true;
        var auth = DispatchProxy.Create<IAuthApiService, GateAuthProxy>();

        var result = await SubscriptionLoginGate.ExpiredAfterServerCheckAsync(auth, CancellationToken.None);

        result.Should().NotBeNull("без связи проверить оплату нельзя — решаем по сохранённой дате, как и раньше");
        result!.IsExpired.Should().BeTrue();
    }
}
