using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-04 (1.18.2, задача 1 «Фото товара: удалить и сделать главным»): окно «Все фото товара» — кнопки у каждого фото, удаление только после подтверждения,
/// пункт в «⋯» товара на складе; раскладка на 1920×1080, 1366×768, 1024×768 и сенсоре. Сервер фото — подставной (в памяти).</summary>
[Collection("UiScenarios")]
public sealed class ProductPhotosUiTests
{
    public ProductPhotosUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    /// <summary>Подставной ICatalogApiService: три метода галереи в памяти.</summary>
    public class PhotoApi : DispatchProxy
    {
        public List<(string Id, bool Primary, string Alt)> Items = [("i1", true, ""), ("i2", false, ""), ("cam", false, "nurmarket-ref")];
        public List<string> Calls = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod!.Name)
            {
                case nameof(ICatalogApiService.ListProductImagesAsync):
                    var json = JsonSerializer.Serialize(Items.Select(i => new { id = i.Id, is_primary = i.Primary, alt = i.Alt, image_url = "https://cdn.test/" + i.Id + ".webp" }));
                    return Task.FromResult(JsonDocument.Parse(json).RootElement.Clone());
                case nameof(ICatalogApiService.SetProductImagePrimaryAsync):
                    var id = (string)args![1]!;
                    var value = (bool)args[2]!;
                    Calls.Add($"primary {id} {value}");
                    Items = Items.Select(i => i.Id == id ? (i.Id, value, i.Alt) : value ? (i.Id, false, i.Alt) : i).ToList();
                    return Task.CompletedTask;
                case nameof(ICatalogApiService.DeleteProductImageAsync):
                    Calls.Add($"delete {args![1]}");
                    Items.RemoveAll(i => i.Id == (string)args[1]!);
                    return Task.CompletedTask;
                default:
                    throw new NotSupportedException(targetMethod.Name);
            }
        }
    }

    private static (ProductPhotosWindow Window, PhotoApi Api) Create()
    {
        var api = DispatchProxy.Create<ICatalogApiService, PhotoApi>();
        var window = new ProductPhotosWindow("Молоко пастеризованное «Весёлый молочник» 3,2 % в плёнке, 1 литр", "p1", api, "https://x.test")
        {
            ThumbLoader = (_, _) => Task.FromResult<string?>(null),
            UploadRequested = () => Task.FromResult(false),
        };
        return (window, (PhotoApi)(object)api);
    }

    private static List<Button> Buttons(Window w, string tag) => w.GetVisualDescendants().OfType<Button>().Where(b => Equals(b.Tag, tag)).ToList();

    [AvaloniaFact]
    public async Task MakeMain_And_Delete_WorkOnlyAfterConfirmation()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var (window, api) = Create();
        var confirm = false;
        window.ConfirmDeleteOverride = _ => Task.FromResult(confirm);
        try
        {
            window.Show();
            await window.Pending;
            UiShot.Settle(4);
            Buttons(window, "photo-main").Should().HaveCount(3);
            Buttons(window, "photo-main").Select(b => b.IsEnabled).Should().Equal(false, true, false); // главное и снимок камеры главным не назначаются
            window.Changed.Should().BeFalse("просмотр ничего не меняет");

            UiDrive.Click(window, Buttons(window, "photo-main")[1]);
            await window.Pending;
            UiShot.Settle(4);
            api.Calls.Should().Equal("primary i2 True");
            window.Photos[0].Id.Should().Be("i2");
            window.Changed.Should().BeTrue();

            UiDrive.Click(window, Buttons(window, "photo-delete")[0]);
            await window.Pending;
            api.Calls.Should().HaveCount(1, "без подтверждения не удаляется");

            confirm = true;
            UiDrive.Click(window, Buttons(window, "photo-delete")[0]);
            await window.Pending;
            UiShot.Settle(4);
            api.Calls.Should().Equal("primary i2 True", "delete i2", "primary i1 True");
            window.Photos.Select(p => p.Id).Should().Equal("i1", "cam");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task WarehouseRowMenu_HasAllPhotosItem()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            var product = new CatalogProductTileVm("p1", "Хлеб", "40.00 сом", false) { Unit = "шт" };
            var names = window.BuildRowMenu(product).Items.OfType<MenuItem>().Select(i => Avalonia.Automation.AutomationProperties.GetName(i) ?? "").ToList();
            names.Should().Contain(ProductPhotosWindow.MenuText);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    public static IEnumerable<object[]> Matrix() => NewWindowCheck.Matrix();

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Layout_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        await NewWindowCheck.Check(() => Create().Window, "product-photos", theme, lang, new UiSize(w, h), x => ((ProductPhotosWindow)x).Pending);
    }
}
