using System.Runtime.CompilerServices;

// 2026-12-19: тесты Умара перенесены в проекты кассы (NurMarketKassa.Tests / NurMarketKassa.UiTests), им нужны internal-члены.
[assembly: InternalsVisibleTo("NurMarketKassa.Tests")]
[assembly: InternalsVisibleTo("NurMarketKassa.UiTests")]
