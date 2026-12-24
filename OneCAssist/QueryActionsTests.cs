using System;
using System.Linq;
using OneCAssist.Completion;

namespace OneCAssist;

internal static class QueryActionsTests
{
    internal static void Run(Action<bool, string> check, MetadataIndex md)
    {
        const string src = " ИЗ Справочник.Номенклатура КАК Н";
        string star = "ВЫБРАТЬ *" + src;
        var limited = QueryActions.Get(star, 8, null);
        check(limited.Any(a => a.Fields?.Contains("Наименование") == true && a.Title.Contains("без XML")) &&
            !limited.Any(a => a.Title.StartsWith("Развернуть")), "консоль: без XML выбор только стандартных полей");
        var engine = new CompletionEngine();
        check(engine.QueryConsole("ВЫБРАТЬ Н." + src, 10).Any(s => s.Candidate.Text == "Код") &&
            engine.QueryConsole("ВЫБРАТЬ Д. ИЗ Документ.Заказ КАК Д", 10).Any(s => s.Candidate.Text == "Дата") &&
            !engine.QueryConsole("ВЫБРАТЬ Д. ИЗ Документ.Заказ.Товары КАК Д", 10).Any(s => s.Candidate.Text == "Дата"),
            "консоль: стандартные поля справочника и документа без XML, кроме табличных частей");
        var list = QueryActions.Get(star, 8, md);
        var picker = list.FirstOrDefault(x => x.Fields != null);
        const string console = "ВЫБРАТЬ *\n\nИЗ\nСправочник.Номенклатура";
        var plain = QueryActions.Get(console, console.Length, md).FirstOrDefault(a => a.Fields != null);
        check(plain?.Select!(["Код", "Наименование"]) == "ВЫБРАТЬ Код КАК Код,\n\tНаименование КАК Наименование\n\nИЗ\nСправочник.Номенклатура",
            "консоль: выбор полей из единственного источника без псевдонима");
        check(QueryActions.Get(star + ";", star.Length + 1, md).Any(x => x.Fields != null),
            "действия консоли: выбор полей в конце пакета");
        check(QueryActions.Format("выбрать н.код из справочник.номенклатура как н где н.код<>&Код", md) ==
            "ВЫБРАТЬ\r\n\tн.Код\r\nИЗ\r\n\tСправочник.Номенклатура КАК н\r\nГДЕ\r\n\tн.Код <> &Код",
            "действия консоли: регистр метаданных и оператор сравнения");
        check(picker?.Fields?.Contains("Артикул") == true && picker.Select!(["Код", "Артикул"]) ==
            "ВЫБРАТЬ Н.Код КАК Код,\r\n\tН.Артикул КАК Артикул" + src, "действия консоли: выбор полей");
        check(list.Any(x => x.Title.StartsWith("Развернуть") && x.Text.Contains("Н.Код КАК Код")) &&
            !QueryActions.Get("ВЫБРАТЬ КОЛИЧЕСТВО(*)" + src, 20, md).Any(x => x.Fields != null),
            "действия консоли: разворачивать только звёздочку списка полей");
        string q = "ВЫБРАТЬ Н.Код, СУММА(Н.Количество)" + src;
        var edits = QueryActions.Get(q, 9, md);
        check(edits.Any(x => x.Text.EndsWith("СГРУППИРОВАТЬ ПО\r\n\tН.Код")) &&
            edits.Any(x => x.Text.Contains("Н.Код КАК Код,")) && edits.Any(x => x.Text.Contains("ЕСТЬNULL(Н.Код, 0)")) &&
            edits.Any(x => x.Text.EndsWith("Н.Код = &Код")) && edits.Any(x => x.Text.Contains("ПОМЕСТИТЬ ВТРезультат")),
            "действия консоли: группировка, псевдонимы, замена NULL, отбор и временная таблица");
        const string sample = "выбрать \"где, и\" как Текст, Н.Код из (выбрать Н.Код из Т как Н) как Н // где\nгде Н.Код = &Код";
        string fmt = QueryActions.Format(sample);
        check(fmt.Contains("ВЫБРАТЬ\n\t\"где, и\" КАК Текст,\n\tН.Код\nИЗ\n\t(\n\t\tВЫБРАТЬ") &&
            fmt.EndsWith("// где\nГДЕ\n\tН.Код = &Код") && fmt == QueryActions.Format(fmt),
            "действия консоли: форматирование вложенного запроса с литералом и комментарием");
        check(QueryActions.Get(sample, 0, null).Any(x => x.Copy && x.Text.Contains("\"\"где, и\"\"") &&
            x.Text.Contains("\n|где")), "действия консоли: экранирование строки BSL");
        check(QueryActions.Format("выбрать (\"") == "выбрать (\"" &&
            QueryActions.Get(star + ";" + q, star.Length + 5, md).All(x => x.Fields == null),
            "действия консоли: недописанный запрос и граница пакета");
    }
}
