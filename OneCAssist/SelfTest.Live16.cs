using System.Collections.Generic;
using OneCAssist.Completion;
using OneCAssist.Metadata;

namespace OneCAssist;

internal static partial class SelfTest
{
    private static void Live16Checks()
    {
        var rows = new List<LiveCatalog.Row>
        {
            new("База", true, true), new("Общие", false, true), new("Константы", false, false),
            new("Справочники", true, true), new("Товары", false, true),
            new("Документы", true, true), new("Нумераторы", false, false),
            new("Последовательности", false, false), new("Заказ", false, true),
            new("Поставка", true, true), new("Реквизиты", true, true), new("Цена", false, false),
            new("Журналы документов", false, false),
        };
        var e = new CompletionEngine { Live = LiveCatalog.Parse(rows) };
        e.SetModel(new ModuleModel(""));
        Check(e.Live.Count == 3, "дерево 1С: только объекты раскрытых ветвей");
        Expect(e, "", "Документы.Зак", "Заказ");
        Expect(e, "", "Справочники.Тов", "Товары");
        NotExpect(e, "", "Документы.Рек", "Реквизиты");
        NotExpect(e, "", "Документы.Нум", "Нумераторы");
        NotExpect(e, "", "Справочники.Зак", "Заказ");
        Check(e.Live.SameAs(LiveCatalog.Parse(rows)), "дерево 1С: повторный снимок использует кэш");
        rows.Insert(12, new("Табличные части", false, false));
        rows.AddRange(new[] { new LiveCatalog.Row("Перечисления", true, true), new("Состояния", false, true), new("Отчеты", false, false) });
        var expanded = LiveCatalog.Parse(rows);
        Check(!expanded.SameAs(e.Live), "дерево 1С: изменение раздела сбрасывает кэш");
        e.Live = expanded;
        Expect(e, "", "Документы.Поставка.СоздатьДокумент().Це", "Цена");
        NotExpect(e, "", "Документы.Заказ.СоздатьДокумент().Це", "Цена");
        Expect(e, "", "Перечисления.Сос", "Состояния");
        var detailed = new List<LiveCatalog.Row>(rows);
        detailed[12] = new("Табличные части", true, true);
        detailed.Insert(13, new("СтрокиПоставки", false, true));
        detailed.Insert(14, new("Формы", false, true));
        e.Live = LiveCatalog.Parse(detailed);
        Expect(e, "", "Документы.Поставка.СоздатьДокумент().Стр", "СтрокиПоставки");
        NotExpect(e, "", "Документы.Заказ.СоздатьДокумент().Стр", "СтрокиПоставки");
        rows.RemoveRange(14, 3);
        rows[5] = new("Документы", false, true);
        Check(LiveCatalog.Parse(rows).Count == 1, "дерево 1С: скрытые объекты не переносятся");
        Check(!LiveCatalog.Identifier("1") && !LiveCatalog.Identifier("Поле()") &&
            LiveCatalog.Identifier("Поле_1"), "список 1С: проверка идентификаторов");
        const string typed = "Объект.ДатаОт";
        var results = e.Query(typed, CodeContext.Parse(typed), true, nativeNames: new[] { "ДатаОтправки" });
        Check(results.Count == 1 && results[0].Candidate.NativeOnly, "список 1С: отличаем заимствованные имена");
        NotExpect(e, "", "Объект.ДатаОт", "ДатаОтправки");
        string tail = new string(' ', EditorReader.TailLength - 7) + "Объект.";
        Check(Assistant.SameDot(tail, tail[3..], 3) && !Assistant.SameDot("Объект.Элементы.", "Элементы.", 0),
            "список 1С: привязка подсказки к точке с учётом длины контекста");
        const string data = """
            Процедура Тест()
                Товар = Справочники.Товары.СоздатьЭлемент();
                Товар.Артикул = "А";
                Заказ = Документы.Заказ.СоздатьДокумент();
                Заказ.АдресДоставки = "Б";
            """;
        string before = data + "\n\t";
        e.SetModel(new ModuleModel(before + "// КАРЕТКА\nКонецПроцедуры"));
        Expect(e, before, "Справочники.Товары.СоздатьЭлемент().Ар", "Артикул");
        Expect(e, before, "Документы.Заказ.СоздатьДокумент().Ад", "АдресДоставки");
        NotExpect(e, before, "Документы.Заказ.СоздатьДокумент().Ар", "Артикул");
    }
}
