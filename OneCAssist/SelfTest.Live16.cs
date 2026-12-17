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
