using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace OneCAssist.Completion;

internal static class QueryConsoleTemplates
{
    private static readonly Snippets.Snippet[] Templates =
    {
        new("выб", "Выборка", "ВЫБРАТЬ\n\t$0\nИЗ\n\t$1"),
        new("выб10", "Первые 10 строк", "ВЫБРАТЬ ПЕРВЫЕ 10\n\t$0\nИЗ\n\t$1"),
        new("лев", "Левое соединение", "ЛЕВОЕ СОЕДИНЕНИЕ $0\n\tПО $1"),
        new("внут", "Внутреннее соединение", "ВНУТРЕННЕЕ СОЕДИНЕНИЕ $0\n\tПО $1"),
        new("сгр", "Группировка", "СГРУППИРОВАТЬ ПО\n\t$0"),
        new("упор", "Сортировка", "УПОРЯДОЧИТЬ ПО\n\t$0"),
        new("ен", "Замена NULL", "ЕСТЬNULL($0, 0)"),
        new("выбор", "Условное выражение", "ВЫБОР\n\tКОГДА $0 ТОГДА $1\n\tИНАЧЕ $2\nКОНЕЦ"),
        new("вт", "Временная таблица", "ВЫБРАТЬ\n\t$0\nПОМЕСТИТЬ $1\nИЗ\n\t$2;"),
        new("меж", "Диапазон дат", "МЕЖДУ &НачалоПериода И &КонецПериода$0"),
    };

    public static IEnumerable<Candidate> Match(string prefix)
    {
        foreach (var template in Templates)
        {
            var candidate = new Candidate(template.Name + "…", CandidateKind.Snippet)
            {
                Detail = template.Description,
                Snippet = template,
                Bonus = 120,
                Doc = () => new DocInfo
                {
                    Title = template.Description, Subtitle = "Шаблон запроса · Tab",
                    Code = Regex.Replace(template.Body, @"\$\d+", "▌").Replace("\t", "    "),
                },
            };
            if (template.Name.Length == prefix.Length && CompletionEngine.Match(candidate, prefix).score > 800)
                yield return candidate;
        }
    }
}
