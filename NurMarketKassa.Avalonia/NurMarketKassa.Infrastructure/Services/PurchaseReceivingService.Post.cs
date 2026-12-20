using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using NurMarketKassa.Models;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

// 2026-12-19: часть приёмки вынесена из PurchaseReceivingService.cs без изменений логики (оптимизация, аудит 19.12).
public sealed partial class PurchaseReceivingService
{
    /// <summary>Провести приёмку. <paramref name="paidNow"/> — только с поставщиком: true — оплачено
    /// сразу (деньги уходят из кассы расходов, как у сайта), false — в долг поставщику.</summary>
    /// <param name="paymentFields">2026-10-22 (закупки как в вебе): «Оплачено сразу» не из кассы расходов — поля кассы для прихода
    /// (cashbox_role, cashbox, shift: «Я заплатил из ящика смены», как галочка сайта). null — как раньше (expense_variable).</param>
    /// <param name="state">2026-10-25 (ТЗ «оприходование в фоне», Q1): состояние повторов задачи очереди фоновых приходов (BackgroundReceivingQueue):
    /// свой ключ прихода, прошлые PATCH остатка, созданные товары; таймаут/авария не выпускаются исключением. null — поведение прежнее.</param>
    public async Task<PostResult> PostAsync(
        IReadOnlyList<ReceivingLineVm> lines,
        Supplier? supplier,
        bool paidNow,
        string? employee,
        CancellationToken ct = default,
        IReadOnlyDictionary<string, string>? paymentFields = null,
        ReceivingPostState? state = null)
    {
        var errors = new List<string>();
        var created = 0;

        // 2026-10-25 (ТЗ «оприходование в фоне», Q1): state != null — состояние повторов хранит очередь фоновых приходов на диске (свой ключ
        // прихода у каждой задачи, прошлые PATCH остатка, созданные товары), таймаут/авария не выпускаются исключением, а помечают шаг
        // «исход неизвестен». state == null — всё как раньше.
        var st = state;
        bool Soft(Exception ex) => ex is not OperationCanceledException || (st is not null && !st.IsStopping(ct));
        string Msg(Exception ex) => st is not null && IsNoAnswer(ex) ? NoAnswerText : ReceivingServerMessages.Describe(ex);

        // 2026-11-06: товар, заведённый в кассе без интернета, ещё мог не дойти до сервера (PendingProductQueue) — в строке его временный id, которого на сервере нет.
        // Создан — подставляем настоящий id; не создан (нет связи) — приход ждёт (исключение «нет ответа» → очередь приходов повторит); сервер отказал — строка пойдёт как новый товар.
        if (PendingProductQueue.Instance.HasAny)
            foreach (var line in lines.Where(l => !string.IsNullOrWhiteSpace(l.ProductId)))
            {
                var resolved = await PendingProductQueue.Instance.ResolveAsync(line.ProductId!, ct).ConfigureAwait(false);
                switch (resolved.Kind)
                {
                    case PendingProductResolveKind.Resolved:
                        line.ProductId = resolved.RealId;
                        break;
                    case PendingProductResolveKind.Waiting:
                        throw new System.Net.Http.HttpRequestException(Tr.T(
                            $"Новый товар «{line.ProductName}» ещё не создан на сервере — приход отправится, когда он будет создан.",
                            $"Жаңы «{line.ProductName}» товары серверде али түзүлө элек — ал түзүлгөндө кирүү жөнөтүлөт.",
                            $"The new product “{line.ProductName}” is not created on the server yet — the receiving will be sent once it is.",
                            $"Yeni «{line.ProductName}» ürünü sunucuda henüz oluşturulmadı — oluşturulunca mal kabul gönderilecek.",
                            $"Yangi «{line.ProductName}» mahsuloti serverda hali yaratilmagan — yaratilgach kirim yuboriladi."));
                    case PendingProductResolveKind.Rejected:
                        line.ProductId = null;
                        line.Source = ReceivingSource.Unknown;
                        break;
                }
            }

        // 1. Новые товары заводим на складе. Товар из общей базы — тем же запросом, что сайт
        //    (создаётся по его шаблону), неизвестный — обычной карточкой.
        // 2026-10-30 (скорость массовой загрузки прихода): задача из мастера загрузки (st.Parallelism > 1) создаёт товары и пишет остатки по несколько строк сразу
        // (раньше — строго по одной: 100 строк × 3–4 запроса × задержка сервера). Строки одного штрихкода/товара идут друг за другом; состояние повторов уже
        // потокобезопасно (под st.Gate). У обычной приёмки Parallelism = 1 — порядок и поведение прежние.
        var degree = st?.Parallelism ?? 1;
        void AddErr(string e) { lock (errors) errors.Add(e); }
        var createdNow = new HashSet<ReceivingLineVm>(ReferenceEqualityComparer.Instance); // созданные ЭТИМ вызовом (остаток заведомо 0)
        // 2026-12-16: документ прихода уже ушёл/проведён, а этой строки в нём нет — товар для неё не создаём (иначе на складе появится товар с остатком 0, а строка так и не придёт).
        bool LeftOut(ReceivingLineVm l) => st is not null && supplier is not null && st.IsLeftOut(st.KeyOf(l), !string.IsNullOrWhiteSpace(l.ProductId));
        await ForEachLineAsync(lines.Where(l => string.IsNullOrWhiteSpace(l.ProductId) && !LeftOut(l)).ToList(), degree,
            l => string.IsNullOrWhiteSpace(l.Barcode) ? Guid.NewGuid().ToString("N") : l.Barcode.Trim(), ct, async line =>
        {
            if (st is { Interrupted: true })
                return;
            line.RefusalCode = null; // 2026-12-05
            st?.SetStep($"создание товара «{line.ProductName}»"); // 2026-12-16: для журнала долгой попытки
            try
            {
                // 2026-10-25: прошлая попытка уже посылала создание этого товара, а ответа мы не видели — не создаём второй: ищем
                // на складе по штрихкоду; нет штрихкода — искать нечем, строка ждёт проверки кассиром.
                if (st is not null && st.WasCreateAttempted(line))
                {
                    if (string.IsNullOrWhiteSpace(line.Barcode))
                    {
                        AddErr(Tr.T($"{line.ProductName}: товар мог быть создан при прошлой попытке — проверьте склад и добавьте строку заново, если его там нет",
                            $"{line.ProductName}: товар мурунку аракетте түзүлгөн болушу мүмкүн — кампаны текшериңиз, жок болсо сапты кайра кошуңуз",
                            $"{line.ProductName}: the product may have been created on the previous attempt — check the warehouse and add the line again if it is not there",
                            $"{line.ProductName}: ürün önceki denemede oluşturulmuş olabilir — depoyu kontrol edin, yoksa satırı yeniden ekleyin",
                            $"{line.ProductName}: mahsulot oldingi urinishda yaratilgan bo'lishi mumkin — omborni tekshiring, yo'q bo'lsa qatorni qayta qo'shing"));
                        st.SetOutcome(line, "check");
                        return;
                    }
                    // 2026-11-11: «товар уже создан прошлой попыткой» — только если у найденного именно этот штрихкод.
                    if (OnlyIfHasCode(await Api.FindWarehouseProductByBarcodeAsync(line.Barcode, ct).ConfigureAwait(false), line.Barcode, requireField: true) is { } existing
                        && Str(existing, "id") is { Length: > 0 } existingId)
                    {
                        line.ProductId = existingId;
                        st.SetCreatedPrice(line, line.SalePrice);
                        Interlocked.Increment(ref created);
                        return;
                    }
                }
                st?.MarkCreateAttempt(line);
                JsonElement response;
                if (line.Source == ReceivingSource.GlobalBase)
                {
                    var allow = new Dictionary<string, object?>();
                    line.ApplyAllows(allow); // 2026-12-05
                    response = await Api.CreateProductFromGlobalBarcodeAsync(line.Barcode, line.ProductName, line.SalePrice, ct, allow)
                        .ConfigureAwait(false);
                }
                else
                {
                    response = await Api.CreateProductAsync(new ProductEditRequest
                    {
                        Name = line.ProductName.Trim(),
                        Barcode = line.Barcode,
                        // 2026-11-20 («при создании накладных штрихкоды тоже добавь»): доп. штрихкоды строки (название варианта и «штук в упаковке») создаются вместе с товаром.
                        AlternateBarcodes = line.ExtraBarcodes.Count > 0 ? string.Join("\n", line.ExtraBarcodes.Select(v => v.Barcode.Trim())) : null,
                        KnownAlternateBarcodeVariants = line.ExtraBarcodes.Count > 0 ? line.ExtraBarcodes.ToList() : null,
                        Unit = line.Unit,
                        // 2026-10-19: накладная — категория и весовой товар (у «Приёмки» пусто/false, как раньше).
                        CategoryName = line.CategoryName,
                        IsWeight = line.IsWeight,
                        Quantity = 0,
                        PurchasePrice = line.PurchasePrice,
                        Price = line.SalePrice,
                        WholesalePrice = line.WholesalePrice > 0 ? line.WholesalePrice : null, // 2026-11-27: оптовая цена строки — в карточку нового товара (не задана — как раньше)
                        // 2026-10-24 (Б0): наценка вместе с ценами, как карточка товара, — иначе на сервере остаётся 0, а следующая правка закупки
                        // из карточки/другой приёмки пересчитает цену продажи от неё.
                        MarkupPercent = ReceivingPricing.MarkupPercent(line.PurchasePrice, line.SalePrice),
                        // 2026-11-07 («поштучная продажа» в приёмке): новый товар создаётся сразу с упаковкой (как «Поштучная продажа из упаковки» в карточке товара: packages_input,
                        // цена штуки = цена упаковки ÷ штук, до копеек); остаток приходит в УПАКОВКАХ (qty прихода — число упаковок, закупка — цена упаковки).
                        EnablePieceSale = line.PackSaleSize >= 2,
                        PackageQuantity = line.PackSaleSize >= 2 ? line.PackSaleSize : null,
                        PackagePiecePrice = line.PackSaleSize >= 2 ? PackPieceSalePrice(line) : null,
                        PackageName = line.PackName, // 2026-11-10: «Пачка»/«Упаковка» (пусто — «упаковка», как раньше)
                        AllowInvalidBarcode = line.AllowInvalidBarcode, // 2026-12-05: подтверждено пользователем
                        AllowZeroPrice = line.AllowZeroPrice,
                        AllowBelowCost = line.AllowBelowCost,
                    }, ct).ConfigureAwait(false);
                }

                var id = Str(response, "id") ?? (response.TryGetProperty("product", out var pr) ? Str(pr, "id") : null);
                if (string.IsNullOrWhiteSpace(id))
                {
                    AddErr(Tr.T($"{line.ProductName}: сервер не вернул номер созданного товара",
                        $"{line.ProductName}: сервер түзүлгөн товардын номерин кайтарган жок",
                        $"{line.ProductName}: the server didn't return the ID of the created product",
                        $"{line.ProductName}: sunucu oluşturulan ürünün numarasını döndürmedi",
                        $"{line.ProductName}: server yaratilgan mahsulot raqamini qaytarmadi"));
                    st?.SetOutcome(line, "unknown");
                    return;
                }

                line.ProductId = id;
                // 2026-11-20: товар из общей базы создаётся по штрихкоду без тела — доп. штрихкоды строки дописываем отдельным PATCH (не получилось — только журнал, приход не страдает).
                // 2026-12-04: тем же PATCH — единица и категория строки (раньше выбранные «кг» и категория у такой строки молча терялись). Сразу после создания, до прихода:
                // дробное количество сервер принимает только у весовых и мерных товаров.
                if (line.Source == ReceivingSource.GlobalBase)
                {
                    var extra = new Dictionary<string, object?>();
                    if (line.ExtraBarcodes.Count > 0)
                        extra["alternate_barcodes"] = InvoiceBarcodeRules.ToServerList(line.ExtraBarcodes);
                    if (line.Unit != "шт")
                    {
                        extra["unit"] = line.Unit;
                        extra["is_weight"] = line.IsWeight;
                    }
                    if (!string.IsNullOrWhiteSpace(line.CategoryName))
                        extra["category_name"] = line.CategoryName.Trim();
                    if (extra.Count > 0)
                    {
                        line.ApplyAllows(extra); // 2026-12-05
                        try
                        {
                            await Api.PatchProductFieldsAsync(id, extra, ct).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (Soft(ex))
                        {
                            PosLogger.Log($"Приёмка: доп. поля товара из общей базы ({string.Join(", ", extra.Keys)}) не записаны ({ex.Message}).", "WARNING");
                            if (extra.ContainsKey("unit") || extra.ContainsKey("category_name"))
                                AddErr(Tr.T($"{line.ProductName}: товар создан, но единица и категория не записаны — поправьте их в карточке товара.",
                                    $"{line.ProductName}: товар түзүлдү, бирок бирдиги жана категориясы жазылган жок — товардын карточкасында оңдоңуз.",
                                    $"{line.ProductName}: the product was created, but the unit and category were not saved — fix them in the product card.",
                                    $"{line.ProductName}: ürün oluşturuldu ama birim ve kategori kaydedilmedi — ürün kartında düzeltin.",
                                    $"{line.ProductName}: mahsulot yaratildi, lekin birlik va kategoriya yozilmadi — mahsulot kartasida tuzating."));
                        }
                    }
                }
                if (line.Source != ReceivingSource.GlobalBase)
                    lock (createdNow)
                        createdNow.Add(line);
                CreatedPriceSet(st, line, line.SalePrice);
                Interlocked.Increment(ref created);
                // 2026-11-07: сервер мог поставить цену продажи сам (по наценке 20 % от закупки вместо введённой) — сверяем с ответом создания, расхождение чиним сразу.
                if (line.SalePrice > 0)
                    await EnsureSalePriceAsync(line, line.SalePrice, line.PurchasePrice, response, errors, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (Soft(ex))
            {
                var why = Msg(ex);
                AddErr(Tr.T($"{line.ProductName}: не удалось создать товар — {why}",
                    $"{line.ProductName}: товарды түзүү мүмкүн болгон жок — {why}",
                    $"{line.ProductName}: could not create the product — {why}",
                    $"{line.ProductName}: ürün oluşturulamadı — {why}",
                    $"{line.ProductName}: mahsulotni yaratib bo'lmadi — {why}"));
                NoteLineFailure(st, line, ex);
            }
        });

        var ready = lines.Where(l => !string.IsNullOrWhiteSpace(l.ProductId)).ToList();
        // 2026-12-16: состав отправленного документа не меняется — строки, которых в нём нет, из прихода убираем (их примет кассир: «нужна проверка»).
        if (supplier is not null && st is not null)
            ready.RemoveAll(l => st.IsLeftOut(st.KeyOf(l), true));
        // 2026-11-01 (контрольный аудит, С2-10): с поставщиком дробное количество принимается только у весовых и мерных товаров (ответ Умара; PATCH прихода отвечал
        // 422 fractional_not_allowed) — иначе сервер отвергнет ВЕСЬ приход. Штучные строки с дробью не отправляем, показываем по строкам, корректные идут как обычно.
        if (supplier is not null)
            foreach (var bad in ready.Where(l => l.Quantity > 0 && UnitCatalog.QuantityProblem(l.Quantity, l.Unit, l.IsWeight) is not null).ToList())
            {
                ready.Remove(bad);
                var shown = UnitCatalog.Display(bad.Unit);
                AddErr(Tr.T($"{bad.ProductName}: количество {bad.Quantity:0.###} дробное, а единица «{shown}» штучная — в приход от поставщика не отправлено (сервер принимает дробное только у весовых и мерных: кг, л, м). Сделайте количество целым, выберите весовую единицу или примите без поставщика.",
                    $"{bad.ProductName}: {bad.Quantity:0.###} саны бөлчөк, ал эми «{shown}» бирдиги данабай — жеткирүүчүнүн кирүүсүнө жөнөтүлгөн жок (сервер бөлчөктү салмактуу жана өлчөмдүү товарларга гана кабыл алат: кг, л, м). Санды бүтүн кылыңыз, салмактуу бирдикти тандаңыз же жеткирүүчүсүз кабыл алыңыз.",
                    $"{bad.ProductName}: the quantity {bad.Quantity:0.###} is fractional but the unit “{shown}” is a piece unit — not sent in the supplier receipt (the server accepts fractions only for weighed and measured goods: kg, l, m). Make it a whole number, choose a weight unit or receive without a supplier.",
                    $"{bad.ProductName}: miktar {bad.Quantity:0.###} ondalık ama «{shown}» birimi adetli — tedarikçi girişine gönderilmedi (sunucu ondalığı yalnızca tartılı ve ölçülü ürünlerde kabul eder: kg, l, m). Tam sayı yapın, ağırlık birimi seçin veya tedarikçisiz kabul edin.",
                    $"{bad.ProductName}: miqdor {bad.Quantity:0.###} kasr, «{shown}» birligi esa donali — yetkazib beruvchi kirimiga yuborilmadi (server kasrni faqat vaznli va o'lchovli mahsulotlarda qabul qiladi: kg, l, m). Butun qiling, vazn birligini tanlang yoki yetkazib beruvchisiz qabul qiling."));
            }
        if (ready.Count == 0)
            return new PostResult(Array.Empty<ReceivingLineVm>(), 0, created, errors);

        // 2026-10-25: приход документом — одно целое. Если создание какого-то товара не удалось по причине «исход неизвестен» (сеть, таймаут),
        // документ сейчас не отправляем — очередь повторит все создания, а затем отправит приход одним документом (второго не будет).
        if (st is not null && (st.Interrupted || (supplier is not null && lines.Any(l => string.IsNullOrWhiteSpace(l.ProductId) && !LeftOut(l) && IsLineOutcome(st, l, "unknown")))))
            return new PostResult(Array.Empty<ReceivingLineVm>(), 0, created, errors);

        // 2026-11-10 (владелец: «В приёмке как в вебе — как упаковка, продажа поштучно!»): товар склада, принимаемый «упаковкой с поштучной продажей», сначала получает в карточке
        // упаковку (тот же PATCH с packages_input, что окно товара) и остаток, пересчитанный из штук в упаковки; только потом приход (он прибавляет уже упаковки).
        // Не получилось — строка в приход НЕ идёт (иначе упаковки прибавились бы к остатку в штуках), остальные строки проводятся.
        foreach (var line in ready.Where(l => l.PackSaleConvertsExisting && !createdNow.Contains(l)).ToList())
        {
            if (st is { Interrupted: true })
                break;
            st?.SetStep($"перевод в упаковки «{line.ProductName}»"); // 2026-12-16
            try
            {
                // 2026-11-11: атомарный convert-to-packages (Умар); старый сервер (404/405) — прежний PATCH с предупреждением.
                if (!await ConvertToPacksAsync(line, AddErr, ct).ConfigureAwait(false))
                    ready.Remove(line);
            }
            catch (Exception ex) when (Soft(ex))
            {
                ready.Remove(line);
                var why = Msg(ex);
                AddErr(Tr.T($"{line.ProductName}: упаковку в карточку товара записать не удалось — {why}. Строка не проведена.",
                    $"{line.ProductName}: таңгакты товардын картасына жазуу мүмкүн болгон жок — {why}. Сап өткөрүлгөн жок.",
                    $"{line.ProductName}: could not write the pack to the product card — {why}. The line was not posted.",
                    $"{line.ProductName}: koli ürün kartına yazılamadı — {why}. Satır işlenmedi.",
                    $"{line.ProductName}: qadoqni mahsulot kartasiga yozib bo'lmadi — {why}. Qator o'tkazilmadi."));
                NoteLineFailure(st, line, ex);
            }
        }
        // 2026-12-13 (аудит Т-2): строки одной туши проводятся «всё или ничего». Если хоть одна категория туши выпала (товар не создался, дробь у штучного, упаковка не записалась),
        // остальные категории этой туши в приход не идут — иначе запись туши в журнале собралась бы из части строк, а второй приход потерял бы первый.
        var droppedCarcasses = lines.Where(l => l.CarcassSplit is not null && l.Quantity > 0 && !ready.Contains(l) && !LeftOut(l)).Select(l => l.CarcassSplit!.CarcassId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (droppedCarcasses.Count > 0)
        {
            var held = ready.Where(l => l.CarcassSplit is { } tag && droppedCarcasses.Contains(tag.CarcassId)).ToList();
            foreach (var l in held)
                ready.Remove(l);
            if (held.Count > 0)
                AddErr(Tr.T("Туша не проведена: часть её категорий не прошла (см. ошибки выше), поэтому остальные категории этой туши тоже не отправлены — исправьте строки и проведите тушу целиком.",
                    "Туша өткөрүлгөн жок: анын айрым категориялары өткөн жок (жогорудагы каталарды караңыз), ошондуктан бул туштун калган категориялары да жөнөтүлгөн жок — саптарды оңдоп, тушаны толугу менен өткөрүңүз.",
                    "The carcass was not posted: some of its categories failed (see the errors above), so the other categories of this carcass were not sent either — fix the rows and post the carcass as a whole.",
                    "Karkas işlenmedi: bazı kategorileri geçmedi (yukarıdaki hatalara bakın), bu yüzden karkasın diğer kategorileri de gönderilmedi — satırları düzeltin ve karkası bütün olarak işleyin.",
                    "Tusha o'tkazilmadi: uning ba'zi kategoriyalari o'tmadi (yuqoridagi xatolarga qarang), shuning uchun shu tushaning qolgan kategoriyalari ham yuborilmadi — qatorlarni tuzating va tushani butunlay o'tkazing."));
        }
        if (ready.Count == 0)
            return new PostResult(Array.Empty<ReceivingLineVm>(), 0, created, errors);

        var posted = new List<ReceivingLineVm>();
        string? receiptId = null;
        // 2026-10-20, этап П3: что вернул сервер о приходе — для записи долга (сам приход не меняется).
        double? receiptTotal = null;
        DateTime? receiptAt = null;
        string? receiptKey = null;
        string? receiptNumber = null; // 2026-11-06 (Б-3): номер прихода из ответа сервера (number_display)
        // 2026-10-27 (Б-06 сервера, PRICE_SYNC): сказал ли сервер в ответе прихода, менялась ли цена продажи (null — поля нет, старый сервер).
        bool? receiptPriceChanged = null;

        if (supplier is not null)
        {
            // 2. С поставщиком — документ прихода. Остаток прибавляет сервер.
            var body = new Dictionary<string, object?>
            {
                ["items"] = ready.Select(l => WithVariantName(WithSaleUnit(WithEnteredSalePrice(new Dictionary<string, object?>
                {
                    ["product"] = l.ProductId,
                    // 2026-10-29: сервер принимает не больше 3 знаков после запятой. 2026-10-31 («Не округляй»): ввод с лишними знаками не проводится
                    // (Validate), поэтому здесь убираем только шум double (0,1+0,2 = 0,30000000000000004), а не округляем введённое количество.
                    ["qty"] = Math.Round(ServerQtyPrice(l).Qty, 6, MidpointRounding.AwayFromZero),
                    ["purchase_price"] = Math.Round(ServerQtyPrice(l).Price, ReceivingPricing.PurchaseDecimals, MidpointRounding.AwayFromZero), // 2026-11-01: сервер хранит 4 знака
                }, l), l), l)).ToList(), // 2026-11-21: sale_unit_id — только вместе с количеством и ценой в упаковках; variant_name — вкусы/варианты объединённого товара накладной
                ["payment_type"] = paidNow ? "cash" : "debt",
            };
            // Как у сайта: оплата «сразу» уходит из кассы переменных расходов.
            if (paidNow)
                body["cashbox_role"] = "expense_variable";
            // 2026-10-22 (закупки как в вебе): оплачено из ящика смены — касса и смена прихода (поля в ключ повтора тоже входят).
            if (paidNow && paymentFields is { Count: > 0 })
                foreach (var (key, value) in paymentFields)
                    body[key] = value;

            // 2026-10-15, ревью: тот же приход при повторе — тот же ключ (см. _pendingReceiptKey). Поле в теле — как в
            // остальных денежных POST NurCRM (возврат, оплата долга); сервер, не знающий поля, его просто пропускает.
            var signature = supplier.Id + "|" + paidNow + "|"
                + (paidNow && paymentFields is { Count: > 0 } ? string.Join(",", paymentFields.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Key + "=" + x.Value)) + "|" : "")
                + string.Join(";", ready
                .Select(l => l.ProductId + ":" + l.Quantity.ToString("0.###", CultureInfo.InvariantCulture)
                             + ":" + l.PurchasePrice.ToString("0.####", CultureInfo.InvariantCulture)
                             + (UsesSaleUnit(l) ? ":u" + l.SaleUnitId!.Trim() : ""))
                .OrderBy(x => x, StringComparer.Ordinal));
            // 2026-10-25: с состоянием задачи ключ свой у каждого прихода и создаётся перед самой отправкой (BeginSend), а не один на приложение.
            if (st is null)
            {
                body["idempotency_key"] = _pendingReceiptKey.Get(signature);
                receiptKey = body["idempotency_key"] as string;
                if (CompanyCashbox.Needed(body) && await CompanyCashbox.CurrentIdAsync(ct).ConfigureAwait(false) is { } cashbox)
                    body["cashbox"] = cashbox; // 2026-12-07
                await AddDocumentFieldsAsync(body, receiptKey!, null, ct).ConfigureAwait(false);
                AppendVariantNotes(body, ready); // 2026-11-20
                AppendCarcassNotes(body, ready); // 2026-11-26: «Выход мяса при приходе»
            }

            // 2026-10-22 (закупки как в вебе): приход пишет в товар цену закупки, а сервер у товара с наценкой (markup_percent) может
            // пересчитать от неё и цену продажи. Цены продажи товаров со склада — свежие с сервера ДО прихода (сравнивать после).
            // Повтор после обрыва: цена «до» — из первой попытки (прошлый приход мог уже дойти и сменить цену).
            // Пересчитать цену продажи сервер может только у товара с наценкой: у товара каталога с наценкой 0 цену не читаем (большая
            // накладная — без лишних запросов); товара нет в каталоге этого ПК — читаем.
            static bool MayRecalculate(ReceivingLineVm l)
            {
                // 2026-10-27 (цена склад-касса): прежняя проверка (нет в каталоге или наценка > 0) осталась, но плитки из SQLite наценку не несут
                // (MarkupPercent у них всегда 0) — сервер, пересчитавший цену от новой закупки (205 вместо 195), оставался без возврата.
                // Поэтому цену «до прихода» читаем ещё и у товара, у которого в этой приёмке реально изменилась закупка (сервер пересчитывает
                // цену только от закупки); без смены закупки лишних запросов на большой накладной нет.
                if (Math.Abs(l.PurchasePrice - l.OriginalPurchasePrice) > 0.00005)
                    return true;
                try
                {
                    return CatalogCacheService.Products.FirstOrDefault(p => string.Equals(p.Id, l.ProductId, StringComparison.OrdinalIgnoreCase)) is not { } tile || tile.MarkupPercent > 0;
                }
                catch (InvalidOperationException)
                {
                    return true; // каталог обновлялся в этот момент — проверим цену
                }
            }
            // 2026-10-25: приход уже проведён или отправлялся (исход неизвестен) — цену «до» заново не читаем: она могла измениться самим приходом.
            var fresh = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            // 2026-10-27 (Б-06): сервер уже показал, что приход цену продажи не меняет (price_changed в ответах) — цену «до» читать незачем.
            // 2026-11-07 (жалоба «закупка 40, продажа 60 → 48»): признак «сервер присылает price_changed» залипает на весь запуск и раньше полностью отключал чтение цены «до»;
            // но price_changed мог прийти от PATCH товара, а приход (другой адрес) всё ещё пересчитывал цену по наценке товара — тогда после прихода «сохраняли» уже пересчитанные 48.
            // Поэтому у строк, где закупка изменилась (только они и пересчитываются), цену «до» читаем всегда; у остальных — как раньше.
            var serverKeeps = ServerPriceContract.ServerKeepsSalePrice;
            if (st is null || st.ReceiptOutcome is ReceivingReceiptOutcome.NotSent or ReceivingReceiptOutcome.Rejected)
            {
                st?.SetStep("чтение цен продажи до прихода"); // 2026-12-16
                try
                {
                    fresh = await ReadSalePricesAsync(ready.Where(l => !l.IsNew && !PriceBeforeTryGet(st, l, out _) && (serverKeeps ? PurchaseDiffers(l) : MayRecalculate(l))).Select(l => l.ProductId!), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (st is not null && !st.IsStopping(ct))
                {
                    st.Interrupted = true;
                    errors.Add(NoAnswerText);
                    return new PostResult(Array.Empty<ReceivingLineVm>(), 0, created, errors);
                }
            }
            foreach (var l in ready.Where(l => !l.IsNew && fresh.ContainsKey(l.ProductId!)))
                PriceBeforeSet(st, l, fresh[l.ProductId!]);

            if (st is null)
            {
                try
                {
                    var response = await Api.CreateSupplierReceiptAsync(supplier.Id, body, ct).ConfigureAwait(false);
                    _pendingReceiptKey.OnSuccess();
                    receiptId = Str(response, "id");
                    receiptNumber = Str(response, "number_display");
                    if (Num(response, "total_amount") is > 0 and var serverTotal)
                        receiptTotal = serverTotal;
                    receiptAt = SupplierApiService.Date(Str(response, "created_at") ?? "");
                    ServerPriceContract.Observe(response);
                    LogReceiptPriceEcho(response, ready);
                    receiptPriceChanged = ServerPriceContract.PriceChangedOf(response);
                    posted.AddRange(ready);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _pendingReceiptKey.OnError(ex);
                    if (receiptKey is { Length: > 0 } rejectedKey && !PendingIdempotencyKey.IsOutcomeUnknown(ex))
                        DocumentNumbering.Store.Release(DocSeries.Receipt, rejectedKey); // 2026-10-30: отказ сервера — номер не использован
                    errors.Add(Tr.T("Приход от поставщика не проведён: ", "Жеткирүүчүдөн келген товар кабыл алынган жок: ",
                        "The supplier delivery was not posted: ", "Tedarikçiden mal kabulü yapılamadı: ",
                        "Yetkazib beruvchidan kirim o'tkazilmadi: ") + (ReceivingServerMessages.Describe(ex)));
                    return new PostResult(Array.Empty<ReceivingLineVm>(), 0, created, errors);
                }
            }
            else
            {
                // 2026-10-25: приход из очереди — сверка с сервером, потом отправка с ключом задачи (см. SendReceiptWithStateAsync).
                var sent = await SendReceiptWithStateAsync(st, supplier, body, ready, errors, ct).ConfigureAwait(false);
                if (!sent.Ok)
                    return new PostResult(Array.Empty<ReceivingLineVm>(), 0, created, errors);
                receiptId = sent.Id;
                receiptTotal = sent.Total;
                receiptAt = sent.At;
                receiptPriceChanged = sent.PriceChanged;
                receiptKey = st.ReceiptKey;
                receiptNumber = st.ServerNumber;
                posted.AddRange(ready);
            }

            // 2026-10-30 (нумерация закупок и наценка в накладной): приход проведён — закрепляем номер за документом и запоминаем по строкам закупку,
            // наценку, цену продажи и прошлую цену продажи (сервер их в строке прихода не хранит).
            if (!string.IsNullOrEmpty(receiptId))
            {
                if (receiptKey is { Length: > 0 })
                    DocumentNumbering.Store.Bind(DocSeries.Receipt, receiptKey, receiptId, receiptNumber); // 2026-11-06 (Б-3): закрепляется серверный номер, а не номер кассы
                ReceiptMarkupLog.Record(receiptId, ready);
                CarcassJournal.OnReceiptPosted(receiptId, receiptNumber ?? "", receiptAt, supplier.Id, supplier.Name, ready); // 2026-12-12: «Учёт мяса» — строки с меткой туши попадают в журнал туш
            }

            // Цена продажи в документ прихода не входит — у сайта она тоже пишется в товар
            // отдельным запросом, и только если её поменяли. Так же — поправленные в приёмке
            // название и единица товара со склада.
            // 2026-10-19, ревью: у нового товара цена задана при создании — сравниваем с ней, а не с OriginalSalePrice (0), иначе
            // каждый новый товар получал лишний PATCH цены.
            bool PriceChanged(ReceivingLineVm l) => l.IsNew
                ? CreatedPriceTryGet(st, l, out var createdAt) && Math.Abs(l.SalePrice - createdAt) > 0.004
                : Math.Abs(l.SalePrice - l.OriginalSalePrice) > 0.004;
            // 2026-10-22 (закупки как в вебе): какой должна остаться цена продажи — поправленная в приёмке (явный выбор), у нового товара —
            // заданная при создании, иначе — та, что была на сервере до прихода.
            var priceTargets = new List<(ReceivingLineVm Line, double Target)>();
            // 2026-10-27 (Ск-7): цели «цена до прихода» (не выбор кассира) — возврат такой цены сверяется с тем, что сервер сделал сам (см. RestoreSalePricesAsync).
            var priceBeforeTargets = new HashSet<ReceivingLineVm>();
            foreach (var l in ready)
            {
                if (PriceChanged(l))
                    priceTargets.Add((l, l.SalePrice));
                else if (l.IsNew && CreatedPriceTryGet(st, l, out var createdPrice))
                    priceTargets.Add((l, createdPrice));
                else if (!l.IsNew && PriceBeforeTryGet(st, l, out var before))
                {
                    priceTargets.Add((l, before));
                    priceBeforeTargets.Add(l);
                }
            }
            // 2026-10-24 (Б0, ТЗ «Склад» 4.2): цена продажи и наценка уходят вместе ({price, markup_percent}, как карточка товара), чтобы закупка,
            // продажа и наценка на сервере были согласованы. Строка попадает сюда, если цену продажи поправили, закупка изменилась (цена
            // продажи остаётся прежней, наценка пересчитывается под новую закупку) или это товар из общей базы CRM (его закупка пришла только
            // документом прихода, наценки на сервере нет). Новый товар «своей» карточкой наценку получил при создании.
            bool PurchaseChanged(ReceivingLineVm l) => !l.IsNew && Math.Abs(l.PurchasePrice - l.OriginalPurchasePrice) > 0.00005;
            // 2026-11-05 (функция 11): доп. расходы прихода — себестоимость пишется в карточку отдельным PATCH (документ и долг поставщику остаются по накладной).
            bool NeedsPricePatch(ReceivingLineVm l) => PriceChanged(l) || PurchaseChanged(l) || l.Source == ReceivingSource.GlobalBase || l.LandedExtraPerUnit > 0
                                                       || (l.IsBonus && !l.IsNew);
            // 2026-12-03: приход с бонусной строкой записал бы в карточку закупку 0 — возвращаем себестоимость: цену платной строки того же товара из этого прихода,
            // а если все строки товара бонусные — прежнюю закупку карточки.
            double BonusCardCost(ReceivingLineVm bonus) =>
                ready.LastOrDefault(o => !o.IsBonus && string.Equals(o.ProductId, bonus.ProductId, StringComparison.OrdinalIgnoreCase)) is { } paid ? paid.CostPrice : bonus.OriginalPurchasePrice;
            double SaleToWrite(ReceivingLineVm l) =>
                priceTargets.FirstOrDefault(t => ReferenceEquals(t.Line, l)) is { Line: not null, Target: > 0 } t ? t.Target : l.SalePrice;
            var verifiedSale = new HashSet<ReceivingLineVm>(ReferenceEqualityComparer.Instance); // 2026-11-07: строки, у которых ответ PATCH уже показал нужную цену — повторно не читаем
            foreach (var line in ready.Where(l => NeedsPricePatch(l) || l.NameOrUnitChanged))
            {
                if (st is { Interrupted: true })
                    break;
                if (st is not null && st.IsPriceStepDone(line))
                    continue; // 2026-11-06: офлайн-приход — этот PATCH прошёл при прошлой попытке, делаем только недоделанное
                st?.SetStep($"запись цены/себестоимости «{line.ProductName}»"); // 2026-12-16
                try
                {
                    var fields = new Dictionary<string, object?>();
                    if (NeedsPricePatch(line))
                    {
                        var sale = SaleToWrite(line);
                        // 2026-10-27 (ревью Ск-7): у товара, у которого менялась только закупка, цены «до» и явного выбора нет (сервер с price_changed цену «до» не читали) —
                        // раньше сюда уходила l.SalePrice, то есть цена из каталога ЭТОГО ПК, и затирала более новую цену с сайта/из программы владельца. Теперь пишем ту цену,
                        // что на сервере СЕЙЧАС (GET товара): цена продажи не меняется, обновляется только наценка под новую закупку. Не прочиталась — цену не пишем вовсе.
                        if (!line.IsNew && line.Source != ReceivingSource.GlobalBase && !priceTargets.Any(t => ReferenceEquals(t.Line, line) && t.Target > 0))
                        {
                            var nowPrices = await ReadSalePricesAsync([line.ProductId!], ct).ConfigureAwait(false);
                            sale = nowPrices.TryGetValue(line.ProductId!, out var serverNow) && serverNow > 0 ? serverNow : 0;
                            if (sale <= 0)
                                PosLogger.Log($"PRICE_SYNC: цена продажи товара {line.ProductId} на сервере не прочитана — после прихода цену и наценку не пишем (цена из каталога ПК могла устареть).", "PRICE_SYNC");
                        }
                        var cardCost = line.IsBonus ? BonusCardCost(line) : line.CostPrice;
                        if (line.IsBonus && cardCost > 0)
                            fields["purchase_price"] = Math.Round(cardCost, ReceivingPricing.PurchaseDecimals, MidpointRounding.AwayFromZero);
                        if (sale > 0)
                        {
                            fields["price"] = sale;
                            // 2026-11-05 (функция 11): с доп. расходами в карточку пишется себестоимость (накладная + доля расходов) и наценка от неё;
                            // только вместе с ценой продажи, чтобы сервер не пересчитал цену от новой закупки сам.
                            if (line.LandedExtraPerUnit > 0 && !line.IsBonus)
                                fields["purchase_price"] = Math.Round(line.CostPrice, ReceivingPricing.PurchaseDecimals, MidpointRounding.AwayFromZero);
                            if (ReceivingPricing.MarkupPercent(cardCost, sale) is { } markup)
                                fields["markup_percent"] = markup;
                        }
                        else if (line.LandedExtraPerUnit > 0)
                            errors.Add(Tr.T($"{line.ProductName}: приход проведён, но себестоимость с доставкой не записана (цена продажи на сервере не прочитана) — поправьте закупку в карточке товара.",
                                $"{line.ProductName}: кирүү өткөрүлдү, бирок жеткирүү менен өздүк баа жазылган жок (сервердеги сатуу баасы окулган жок) — товар карточкасындагы сатып алуу баасын оңдоңуз.",
                                $"{line.ProductName}: the delivery is posted, but the landed cost was not saved (the selling price could not be read from the server) — fix the purchase price in the product card.",
                                $"{line.ProductName}: giriş işlendi ancak nakliye dahil maliyet yazılmadı (sunucudaki satış fiyatı okunamadı) — ürün kartında alış fiyatını düzeltin.",
                                $"{line.ProductName}: kirim o'tkazildi, lekin yetkazib berish bilan tannarx yozilmadi (serverdagi sotuv narxi o'qilmadi) — mahsulot kartasida xarid narxini to'g'rilang."));
                    }
                    AddNameAndUnit(line, fields);
                    if (fields.Count == 0)
                    {
                        st?.MarkPriceStepDone(line);
                        continue; // 2026-10-27 (Ск-7): цену не пишем, названия/единицы менять нечего — пустой PATCH не шлём
                    }
                    line.ApplyAllows(fields); // 2026-12-05
                    var patchResponse = await Api.PatchProductFieldsAsync(line.ProductId!, fields, ct).ConfigureAwait(false);
                    ServerPriceContract.Observe(patchResponse);
                    // 2026-11-07: ответ PATCH показывает цену продажи — совпала с записанной (проверено), нет — второй запрос и запись в итог приёмки.
                    if (fields.TryGetValue("price", out var sentPrice) && sentPrice is double sentSale
                        && await EnsureSalePriceAsync(line, sentSale, line.IsBonus ? BonusCardCost(line) : line.CostPrice, patchResponse, errors, ct).ConfigureAwait(false) == true)
                        verifiedSale.Add(line);
                    st?.MarkPriceStepDone(line);
                }
                catch (Exception ex) when (Soft(ex))
                {
                    // 2026-11-06: офлайн-приход — сеть/таймаут/5xx: шаг повторит очередь (приход уже создан, повторяется только PATCH); отказ сервера по существу (4xx) — не повторяем.
                    if (st is not null)
                    {
                        if (IsQueueRetryable(ex))
                        {
                            st.NoteFailure(ex);
                            st.Interrupted = true;
                        }
                        else
                            st.MarkPriceStepDone(line);
                    }
                    var why = Msg(ex);
                    errors.Add(Tr.T($"{line.ProductName}: товар принят, но цена продажи не обновилась — {why}",
                        $"{line.ProductName}: товар кабыл алынды, бирок сатуу баасы жаңырган жок — {why}",
                        $"{line.ProductName}: the product was received, but the selling price wasn't updated — {why}",
                        $"{line.ProductName}: ürün kabul edildi ancak satış fiyatı güncellenmedi — {why}",
                        $"{line.ProductName}: mahsulot qabul qilindi, lekin sotuv narxi yangilanmadi — {why}"));
                    if (st is not null && ex is OperationCanceledException)
                        st.Interrupted = true;
                }
            }

            st?.SetStep("проверка цен продажи после прихода"); // 2026-12-16
            // 2026-10-22 (закупки как в вебе): цена продажи после прихода не должна смениться без явного выбора — возвращаем.
            // 2026-10-25: приход в фоне — оборвалась связь на полпути: приход уже проведён, возврат цены не проверен (предупреждение, не повтор).
            if (st is { Interrupted: true })
                errors.Add(Tr.T("Приход проведён, но цены продажи после него не проверены (нет ответа сервера) — проверьте цены в карточках товаров.",
                    "Кабыл алуу өткөрүлдү, бирок андан кийинки сатуу баалары текшерилген жок (сервер жооп берген жок) — баасын товар карточкаларынан текшериңиз.",
                    "The delivery is posted, but selling prices after it were not checked (no answer from the server) — check the prices in the product cards.",
                    "Mal kabulü işlendi ancak sonraki satış fiyatları kontrol edilemedi (sunucu yanıt vermedi) — fiyatları ürün kartlarından kontrol edin.",
                    "Kirim o'tkazildi, lekin undan keyingi sotuv narxlari tekshirilmadi (server javob bermadi) — narxlarni mahsulot kartalarida tekshiring."));
            else if (receiptPriceChanged == false || (receiptPriceChanged is null && ServerPriceContract.ServerKeepsSalePrice))
            {
                // 2026-10-27 (Б-06 сервера, PRICE_SYNC): сервер сам сказал, что приход цену продажи не менял, — «возврат цены» опасен: он вернул бы
                // «прежнюю» цену, которую кто-то мог законно поменять за время приёмки (на сайте, в программе владельца). Поле price_changed нет —
                // прежнее поведение (else ниже).
                // 2026-11-07: но слепо верить флагу нельзя (см. выше) — у строк с изменившейся закупкой (единственный случай пересчёта) цену на сервере сверяем с целью и при расхождении возвращаем.
                PosLogger.Log("PRICE_SYNC: сервер сообщил price_changed=false — возврат цен продажи после прихода пропущен (сверка только у строк с новой закупкой).", "PRICE_SYNC");
                try
                {
                    var recheck = priceTargets.Where(t => PurchaseDiffers(t.Line) && !verifiedSale.Contains(t.Line)).ToList();
                    if (recheck.Count > 0)
                        await RestoreSalePricesAsync(recheck, errors, ct, priceBeforeTargets, announce: true).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (st is not null && !st.IsStopping(ct))
                {
                    st.Interrupted = true;
                    errors.Add(NoAnswerText);
                }
            }
            else
            {
                try
                {
                    await RestoreSalePricesAsync(priceTargets.Where(t => !verifiedSale.Contains(t.Line)).ToList(), errors, ct, priceBeforeTargets, announce: true).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (st is not null && !st.IsStopping(ct))
                {
                    st.Interrupted = true;
                    errors.Add(NoAnswerText);
                }
            }
            // 2026-11-06: офлайн-приход — документ создан, а шаги после него прервала сеть: очередь вернётся и сделает только их (PostStepsPending сохраняется на диск).
            if (st is not null)
            {
                st.SetPostStepsPending(st.Interrupted);
                if (st.Interrupted)
                    PosLogger.Log($"Приход из очереди: приход {receiptId} создан, но шаги после него (цены/себестоимость) не завершены — повторим только их.", "STOCK");
            }
        }
        else
        {
            // 3. Без поставщика — как у сайта: остаток и цены пишутся в сам товар. Остаток
            //    берётся свежий с сервера, а не из каталога кассы: за время приёмки товар могли
            //    продать на другой кассе.
            await ForEachLineAsync(ready, degree, l => l.ProductId!, ct, async line =>
            {
                if (st is { Interrupted: true })
                    return;
                st?.SetStep($"запись остатка «{line.ProductName}»"); // 2026-12-16
                try
                {
                    // 2026-10-30: товар только что создан этим же вызовом с остатком 0 и прошлых записей остатка у него нет — читать остаток незачем (был GET на каждую новую строку).
                    bool justCreated;
                    lock (createdNow)
                        justCreated = degree > 1 && line.IsNew && createdNow.Contains(line); // только в задачах мастера загрузки: обычная приёмка читает остаток, как раньше
                    justCreated &= !PatchTryGet(st, line, out _);
                    var current = justCreated ? null : await Api.ProductsDetailAsync(line.ProductId!, ct).ConfigureAwait(false);
                    var stock = justCreated ? 0 : current is { } c ? Num(c, "quantity") : line.StockBefore;

                    // 2026-10-15, ревью: прошлое «Провести» уже записало этот остаток (ответ потерялся) — не прибавляем
                    // количество второй раз, только цены/название (см. _pendingStockPatches).
                    // 2026-10-16, ревью: три исхода по свежему остатку (см. PendingStockPatch). Прибавка — всегда к остатку
                    // до первой попытки: и поправленное после таймаута количество строки не задвоится.
                    var preStock = stock;
                    if (PatchTryGet(st, line, out var pending))
                    {
                        if (current is not null && Math.Abs(stock - pending.Target) < 0.0005)
                            preStock = pending.PreStock;
                        else if (current is null || Math.Abs(stock - pending.PreStock) >= 0.0005)
                        {
                            var stockText = current is null ? "?" : stock.ToString("0.###", CultureInfo.CurrentCulture);
                            PosLogger.Log($"Приёмка: товар {line.ProductId} — прошлый PATCH остатка без ответа, остаток сейчас {stockText} (до прибавки {pending.PreStock:0.###}, записывали {pending.Target:0.###}) — количество не прибавляем, нужна проверка.", "WARNING");
                            AddErr(Tr.T(
                                $"{line.ProductName}: прошлая попытка провести строку осталась без ответа сервера, а остаток с тех пор изменился (сейчас {stockText}, до прибавки было {pending.PreStock:0.###}, записывали {pending.Target:0.###}) — не понять, прибавилось ли количество. Повторно НЕ прибавлено, чтобы не задвоить. Проверьте остаток товара (например, ревизией): если количество прибавилось — удалите строку (✕), если нет — удалите строку и добавьте товар заново.",
                                $"{line.ProductName}: сапты өткөрүүнүн мурунку аракети сервердин жообусуз калды, ал эми калдык андан бери өзгөрдү (азыр {stockText}, кошууга чейин {pending.PreStock:0.###} болчу, {pending.Target:0.###} жазылган) — саны кошулганы белгисиз. Эки эсе болбосун деп кайра КОШУЛГАН ЖОК. Товардын калдыгын текшериңиз (мисалы, ревизия менен): саны кошулган болсо — сапты өчүрүңүз (✕), кошулбаса — сапты өчүрүп, товарды кайра кошуңуз.",
                                $"{line.ProductName}: the previous attempt to post this line got no reply from the server, and the stock has changed since then (now {stockText}, before adding it was {pending.PreStock:0.###}, {pending.Target:0.###} was written) — it is unclear whether the quantity was added. It was NOT added again to avoid doubling. Check the product stock (e.g. with a stocktake): if the quantity was added, remove the line (✕); if not, remove the line and add the product again.",
                                $"{line.ProductName}: bu satırı işlemeye yönelik önceki deneme sunucudan yanıt alamadı ve stok o zamandan beri değişti (şu an {stockText}, eklemeden önce {pending.PreStock:0.###} idi, {pending.Target:0.###} yazılmıştı) — miktarın eklenip eklenmediği belli değil. İki katına çıkmasın diye tekrar EKLENMEDİ. Ürün stoğunu kontrol edin (ör. sayımla): miktar eklendiyse satırı silin (✕), eklenmediyse satırı silip ürünü yeniden ekleyin.",
                                $"{line.ProductName}: qatorni o'tkazishning oldingi urinishi serverdan javobsiz qoldi, qoldiq esa o'shandan beri o'zgardi (hozir {stockText}, qo'shishdan oldin {pending.PreStock:0.###} edi, {pending.Target:0.###} yozilgan) — miqdor qo'shilgan-qo'shilmagani noma'lum. Ikki baravar bo'lmasligi uchun qayta QO'SHILMADI. Mahsulot qoldig'ini tekshiring (masalan, inventarizatsiya bilan): miqdor qo'shilgan bo'lsa — qatorni o'chiring (✕), qo'shilmagan bo'lsa — qatorni o'chirib, mahsulotni qayta qo'shing."));
                            st?.SetOutcome(line, "check");
                            return;
                        }
                    }
                    var target = Math.Round(preStock + line.Quantity, 6); // 2026-10-31: только шум double (оба слагаемых уже до 3 знаков)

                    var fields = new Dictionary<string, object?>();
                    // 2026-11-05 (функция 11): без поставщика долга нет — в карточку сразу идёт себестоимость (CostPrice = закупка + доля расходов; без расходов = закупка).
                    if (!line.IsBonus) // 2026-12-03: бонус себестоимость карточки не меняет
                        fields["purchase_price"] = Math.Round(line.CostPrice, ReceivingPricing.PurchaseDecimals, MidpointRounding.AwayFromZero); // 2026-11-01: PATCH товара принимает 4 знака (проверка бэкенда)
                    // 2026-11-06 (жалоба «Орук маркет»): цена продажи уходит в товар только если она есть, и только у строк, где она новая / изменена в этом приходе / нужна вместе с новой
                    // закупкой (чтобы сервер не пересчитал её сам). «Оставить без цены» (0) и нетронутая цена существующего товара в PATCH не попадают.
                    if (ShouldWriteSalePrice(line))
                    {
                        fields["price"] = line.SalePrice;
                        // 2026-10-24 (Б0, ТЗ «Склад» 4.2): наценка вместе с закупкой и продажей, как карточка товара.
                        if (ReceivingPricing.MarkupPercent(line.CardCost, line.SalePrice) is { } markupPercent)
                            fields["markup_percent"] = markupPercent;
                    }
                    if (Math.Abs(stock - target) < 0.0005)
                        PosLogger.Log($"Приёмка: остаток товара {line.ProductId} уже {stock:0.###} — прошлая попытка дошла, количество повторно не прибавляем.", "CATALOG");
                    else
                    {
                        fields["quantity"] = target;
                        PatchSet(st, line, preStock, target);
                    }
                    AddNameAndUnit(line, fields);
                    line.ApplyAllows(fields); // 2026-12-05
                    JsonElement noSupplierResponse = default;
                    try
                    {
                        noSupplierResponse = await Api.PatchProductFieldsAsync(line.ProductId!, fields, ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (fields.ContainsKey("quantity") && !PendingIdempotencyKey.IsOutcomeUnknown(ex))
                    {
                        // 2026-10-16, ревью: отказ сервера по существу (4xx, кроме 408/429) — этот остаток не записан, на
                        // сервере по-прежнему stock: без прошлой дошедшей прибавки помнить нечего, с ней — помним её.
                        if (Math.Abs(stock - preStock) < 0.0005)
                            PatchRemove(st, line);
                        else
                            PatchSet(st, line, preStock, stock);
                        throw;
                    }
                    PatchRemove(st, line);
                    // 2026-11-07: ответ PATCH показал не ту цену продажи, что записали (сервер пересчитал по наценке товара) — вернуть введённую и сказать об этом (остаток к этому моменту уже записан).
                    if (fields.TryGetValue("price", out var writtenPrice) && writtenPrice is double writtenSale)
                        await EnsureSalePriceAsync(line, writtenSale, line.CardCost, noSupplierResponse, errors, ct).ConfigureAwait(false);
                    lock (posted)
                        posted.Add(line);
                    st?.SetOutcome(line, "posted");
                }
                catch (Exception ex) when (Soft(ex))
                {
                    var why = Msg(ex);
                    NoteLineFailure(st, line, ex);
                    // 2026-10-03, живой случай: у товара есть дубль с тем же штрихкодом — сервер на любое
                    // изменение дубля отвечает 500. Говорим кассиру, что делать, а не «внутренняя ошибка».
                    if (DuplicateOf(line) is { } dup)
                    {
                        if (ex is not OperationCanceledException)
                            st?.SetOutcome(line, "rejected");
                        AddErr(Tr.T($"{line.ProductName}: не принят — на складе два товара со штрихкодом {line.Barcode} (второй: «{dup}»). Удалите лишний на складе и повторите.",
                            $"{line.ProductName}: кабыл алынган жок — кампада {line.Barcode} штрихкоддуу эки товар бар (экинчиси: «{dup}»). Ашыкчасын өчүрүп, кайталаңыз.",
                            $"{line.ProductName}: not received — the warehouse has two products with barcode {line.Barcode} (the other: “{dup}”). Delete the extra one and retry.",
                            $"{line.ProductName}: kabul edilmedi — depoda {line.Barcode} barkodlu iki ürün var (diğeri: «{dup}»). Fazlasını silip tekrar deneyin.",
                            $"{line.ProductName}: qabul qilinmadi — omborda {line.Barcode} shtrix-kodli ikkita mahsulot bor (ikkinchisi: «{dup}»). Ortiqchasini o'chirib, qayta urining."));
                        return;
                    }
                    AddErr(Tr.T($"{line.ProductName}: не принят — {why}",
                        $"{line.ProductName}: кабыл алынган жок — {why}",
                        $"{line.ProductName}: not received — {why}",
                        $"{line.ProductName}: kabul edilmedi — {why}",
                        $"{line.ProductName}: qabul qilinmadi — {why}"));
                }
            });
        }

        // 3а. 2026-10-06 (О-70): приёмка сеткой — прибавляем остатки размеров. Сервер сам выравнивает остаток товара по сумме
        //     размеров, поэтому это делается после прихода и правки товара выше (иначе их остаток перезаписал бы размеры).
        foreach (var line in posted.Where(l => l.VariantQuantities is { Count: > 0 }))
        {
            // 2026-10-25: размеры прибавляются один раз: начато в прошлой попытке (оборвалась) или связь пропала — только предупреждение.
            if (st is not null)
            {
                if (st.VariantsTouched(line, out var variantsDone))
                {
                    if (!variantsDone)
                        errors.Add(VariantsCheckText(line.ProductName));
                    continue;
                }
                if (st.Interrupted)
                {
                    errors.Add(VariantsCheckText(line.ProductName));
                    continue;
                }
                st.MarkVariants(line, false);
            }
            st?.SetStep($"остатки размеров «{line.ProductName}»"); // 2026-12-16
            try
            {
                var fresh = await Api.GetProductVariantsAsync(line.ProductId!, ct).ConfigureAwait(false);
                foreach (var (variantId, qty) in line.VariantQuantities!)
                {
                    var v = fresh.FirstOrDefault(x => string.Equals(x.Id, variantId, StringComparison.OrdinalIgnoreCase));
                    if (v is null || qty <= 0)
                        continue;
                    v.Quantity = Math.Round(v.Quantity + qty, 6); // 2026-10-31: только шум double
                    await Api.SaveProductVariantAsync(line.ProductId!, v, ct).ConfigureAwait(false);
                }
                ProductVariantCache.Put(line.ProductId!, await Api.GetProductVariantsAsync(line.ProductId!, ct).ConfigureAwait(false));
                PosLogger.Log($"Приёмка: размеры товара {line.ProductId} пополнены ({line.VariantSummary}).", "CATALOG");
                st?.MarkVariants(line, true);
            }
            catch (Exception ex) when (Soft(ex))
            {
                var why = Msg(ex);
                errors.Add(Tr.T($"{line.ProductName}: товар принят, но остатки размеров не обновились — {why}. Проверьте в «Размеры и цвета».",
                    $"{line.ProductName}: товар кабыл алынды, бирок өлчөмдөрдүн калдыгы жаңырган жок — {why}.",
                    $"{line.ProductName}: received, but the size stock was not updated — {why}.",
                    $"{line.ProductName}: kabul edildi ancak beden stokları güncellenmedi — {why}.",
                    $"{line.ProductName}: qabul qilindi, lekin o'lchamlar qoldig'i yangilanmadi — {why}."));
                if (st is not null && ex is OperationCanceledException)
                    st.Interrupted = true;
            }
        }

        // 2026-11-27 (владелец: «при приёмке добавь возможность добавлять оптовую цену тоже»): оптовая цена строки пишется в карточку отдельным PATCH {wholesale_price}.
        // Только у строк, где она задана (>0): пустая оптовая цена товар не трогает. Новый товар «своей» карточкой получил её при создании (createdNow) — второй раз не пишем;
        // товар из общей базы CRM и существующий товар склада — PATCH. Не записалась — приход проведён, строка в итоге с пометкой (как цена продажи).
        foreach (var line in posted.Where(l => l.WholesalePrice > 0 && !string.IsNullOrWhiteSpace(l.ProductId) && !createdNow.Contains(l)))
        {
            if (st is { Interrupted: true })
                break;
            st?.SetStep($"оптовая цена «{line.ProductName}»"); // 2026-12-16
            try
            {
                var wholesale = new Dictionary<string, object?> { ["wholesale_price"] = line.WholesalePrice };
                line.ApplyAllows(wholesale); // 2026-12-05
                await Api.PatchProductFieldsAsync(line.ProductId!, wholesale, ct).ConfigureAwait(false);
                PosLogger.Log($"Приёмка: оптовая цена товара {line.ProductId} записана ({line.WholesalePrice:0.###}).", "CATALOG");
            }
            catch (Exception ex) when (Soft(ex))
            {
                var why = Msg(ex);
                errors.Add(Tr.T($"{line.ProductName}: товар принят, но оптовая цена не записана — {why}",
                    $"{line.ProductName}: товар кабыл алынды, бирок көтөрмө баасы жазылган жок — {why}",
                    $"{line.ProductName}: the product was received, but the wholesale price wasn't saved — {why}",
                    $"{line.ProductName}: ürün kabul edildi ancak toptan fiyat yazılmadı — {why}",
                    $"{line.ProductName}: mahsulot qabul qilindi, lekin ulgurji narx yozilmadi — {why}"));
                if (st is not null && ex is OperationCanceledException)
                    st.Interrupted = true;
            }
        }

        // 4. История закупок товара — локально. С поставщиком она есть и на сервере (документ
        //    «Закупки»), но цену продажи на момент приёмки помнит только касса.
        // 2026-11-06: В5 Л-4 (шаг 3) — вся история прихода одной транзакцией (раньше — соединение и fsync на каждую строку: 50 строк ≈ 41–48 мс, на HDD до 2 с).
        try
        {
            // 2026-11-06: повтор дозавершения не задваивает историю — каждая строка пишется один раз (отметка в состоянии задачи).
            var historyLines = st is null ? posted : posted.Where(st.TryMarkHistory).ToList();
            AppendHistoryBatch(historyLines, supplier?.Name, employee, receiptId, st?.ReceivedAt);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Приёмка: история закупок не записана: {ex.Message}", "WARNING");
        }

        return new PostResult(posted, posted.Sum(l => l.LineTotal), created, errors, receiptId, receiptTotal, receiptAt, receiptKey, receiptNumber);
    }
}
