using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Automation;
using OneCAssist.Completion;

namespace OneCAssist.Metadata;

// 1C exposes the configuration tree as flat siblings. Never expand, select or scroll them.
internal sealed class LiveCatalog
{
    internal readonly record struct Row(string Name, bool Expanded, bool Branch);
    private readonly Dictionary<string, List<string>> _groups = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<string>> _fields = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<string>> _tables = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<string>> _enumValues = new(StringComparer.OrdinalIgnoreCase);
    internal IEnumerable<string> EnumValues(string name) => _enumValues.GetValueOrDefault(name) ?? Enumerable.Empty<string>();
    internal IEnumerable<(string path, string name, string kind)> Children =>
        _fields.SelectMany(p => p.Value.Select(n => (p.Key, n, "Реквизит")))
            .Concat(_tables.SelectMany(p => p.Value.Select(n => (p.Key, n, "Табличная часть"))));
    internal bool SameAs(LiveCatalog? previous) => previous != null &&
        Equal(_groups, previous._groups) && Equal(_fields, previous._fields) && Equal(_tables, previous._tables) &&
        Equal(_enumValues, previous._enumValues);

    private static bool Equal(Dictionary<string, List<string>> left, Dictionary<string, List<string>> right) =>
        left.Count == right.Count && left.All(p => right.TryGetValue(p.Key, out var names) && p.Value.SequenceEqual(names));

    internal IEnumerable<string> Attributes(string path)
    {
        if (_fields.Count == 0 && _tables.Count == 0) return Array.Empty<string>();
        var parts = path.ToLowerInvariant().Split('.');
        bool known = parts is ["документы", _, "создатьдокумент()" or "найтипономеру()" or "получитьссылку()"] or
            ["справочники", _, "создатьэлемент()" or "найтипокоду()" or "найтипонаименованию()" or "получитьссылку()"];
        if (!known) return Array.Empty<string>();
        string owner = parts[0] + "." + parts[1];
        return (_fields.GetValueOrDefault(owner) ?? Enumerable.Empty<string>())
            .Concat(_tables.GetValueOrDefault(owner) ?? Enumerable.Empty<string>());
    }
    internal int Count => _groups.Values.Sum(names => names.Count);
    internal IEnumerable<(string group, string name)> Objects =>
        _groups.SelectMany(pair => pair.Value.Select(name => (pair.Key, name)));
    private readonly Dictionary<string, Candidate[]> _members = new(StringComparer.OrdinalIgnoreCase);
    internal Candidate[] Members(string group)
    {
        if (!_groups.TryGetValue(group, out var names)) return Array.Empty<Candidate>();
        if (_members.TryGetValue(group, out var cached)) return cached;
        return _members[group] = names.Select(name => new Candidate(name, CandidateKind.Metadata)
        {
            Detail = "дерево 1С", Bonus = 55,
            Doc = () => new DocInfo { Title = group + "." + name, Subtitle = "Объект из открытого дерева конфигурации" },
        }).ToArray();
    }

    private static readonly (string Section, string End, string Manager)[] Sections =
    {
        ("Справочники", "Документы", "Справочники"),
        ("Документы", "Журналы документов", "Документы"),
        ("Журналы документов", "Перечисления", "ЖурналыДокументов"),
        ("Перечисления", "Отчеты", "Перечисления"),
        ("Отчеты", "Обработки", "Отчеты"),
        ("Обработки", "Планы видов характеристик", "Обработки"),
        ("Планы видов характеристик", "Планы счетов", "ПланыВидовХарактеристик"),
        ("Планы счетов", "Планы видов расчета", "ПланыСчетов"),
        ("Регистры бухгалтерии", "Регистры расчета", "РегистрыБухгалтерии"),
        ("Бизнес-процессы", "Задачи", "БизнесПроцессы"),
        ("Задачи", "Внешние источники данных", "Задачи"),
        ("Регистры сведений", "Регистры накопления", "РегистрыСведений"),
        ("Регистры накопления", "Регистры бухгалтерии", "РегистрыНакопления"),
    };

    internal static bool Identifier(string text) => text.Length is > 0 and <= 128 &&
        !char.IsDigit(text[0]) && text.All(CodeContext.IsIdentChar);

    internal static LiveCatalog Parse(List<Row> rows)
    {
        var catalog = new LiveCatalog();
        if (rows.Count < 4 || !rows[0].Expanded || !rows.Any(r => r.Name == "Общие") ||
            !rows.Any(r => r.Name == "Константы")) return catalog;
        foreach (var (section, end, manager) in Sections)
        {
            int start = rows.FindIndex(r => r.Name == section);
            int stop = rows.FindIndex(r => r.Name == end);
            if (start < 1 || stop <= start || !rows[start].Expanded) continue;
            var names = new List<string>();
            for (int i = start + 1; i < stop; i++)
            {
                var row = rows[i];
                // Without UIA Level a nested node could be mistaken for a sibling.
                if (section == "Документы" && row.Name is "Нумераторы" or "Последовательности")
                {
                    if (row.Expanded) break;
                    continue;
                }
                // UIA can expose a sibling enum as a leaf after a fully bounded expanded enum.
                if ((!row.Branch && section != "Перечисления") || !Identifier(row.Name)) break;
                names.Add(row.Name);
                if (!row.Expanded) continue;
                if (section == "Перечисления" && i + 1 < stop && rows[i + 1].Name == "Значения")
                {
                    int j = i + 2;
                    var values = new List<string>();
                    if (rows[i + 1].Expanded)
                        while (j < stop && !rows[j].Branch && rows[j].Name != "Формы" && Identifier(rows[j].Name))
                            values.Add(rows[j++].Name);
                    if (j >= stop || rows[j].Name != "Формы") break;
                    if (values.Count > 0) catalog._enumValues[row.Name] = values;
                    // Resume at the next sibling only after the complete, closed set of child sections.
                    if (j + 2 >= stop || rows[j].Expanded || rows[j + 1].Name != "Команды" || rows[j + 1].Expanded ||
                        rows[j + 2].Name != "Макеты" || rows[j + 2].Expanded) break;
                    i = j + 2;
                    continue;
                }
                // Only consume an unambiguous, fully bounded attributes section.
                if (section is "Справочники" or "Документы" && i + 2 < stop && rows[i + 1].Name == "Реквизиты")
                {
                    int j = i + 2;
                    var fields = new List<string>();
                    if (rows[i + 1].Expanded)
                        while (j < stop && !rows[j].Branch && Identifier(rows[j].Name))
                            fields.Add(rows[j++].Name);
                    if (j >= stop || rows[j].Name != "Табличные части") break;
                    string path = manager + "." + row.Name;
                    if (fields.Count > 0) catalog._fields[path] = fields;
                    if (!rows[j++].Expanded) break;
                    var tables = new List<string>();
                    while (j < stop && rows[j].Name != "Формы" && rows[j].Branch && Identifier(rows[j].Name))
                    {
                        tables.Add(rows[j].Name);
                        if (rows[j++].Expanded) break;
                    }
                    if (tables.Count > 0 && j < stop && (rows[j].Name == "Формы" || rows[j - 1].Expanded))
                        catalog._tables[path] = tables;
                }
                break;
            }
            if (names.Count > 0) catalog._groups[manager] = names;
        }
        return catalog;
    }

    internal static LiveCatalog Read(AutomationElement root)
    {
        var lists = root.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.List));
        LiveCatalog? result = null;
        foreach (AutomationElement list in lists)
        {
            var cache = new CacheRequest();
            cache.Add(AutomationElement.NameProperty);
            cache.Add(ExpandCollapsePattern.ExpandCollapseStateProperty);
            using var request = cache.Activate();
            var children = list.FindAll(TreeScope.Children,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
            if (children.Count < 4 || children.Count > 10000) continue;
            var rows = new List<Row>(children.Count);
            foreach (AutomationElement child in children)
            {
                object state = child.GetCachedPropertyValue(ExpandCollapsePattern.ExpandCollapseStateProperty, true);
                rows.Add(new(child.Cached.Name ?? "", state is ExpandCollapseState.Expanded,
                    state is ExpandCollapseState.Expanded or ExpandCollapseState.Collapsed));
            }
            var catalog = Parse(rows);
            if (catalog.Count == 0) continue;
            if (result != null) return new(); // ambiguous configuration windows
            result = catalog;
        }
        return result ?? new();
    }
}
