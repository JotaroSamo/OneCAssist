using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace OneCAssist.Completion;

/// <summary>
/// Live templates expanded by Tab/Enter: Если…, Для Каждого…, Попытка… .
/// Body format: '\n' separates lines, leading '\t' = one indent level relative to the line where the
/// template starts, '$0' = final caret position (exactly one per template).
/// </summary>
internal static class Snippets
{
    /// <param name="Postfix">postfix template: the expression before the dot, replaced together with the typed name</param>
    public sealed record Snippet(string Name, string Description, string Body, string? Postfix = null);

    /// <summary>Postfix templates: "Массив.дк" + Tab → "Для Каждого Элемент Из Массив Цикл". {e} = the expression.</summary>
    public static readonly (string Name, string Description, string Body)[] PostfixAll =
    {
        ("дк", "Для Каждого Элемент Из … Цикл", "Для Каждого Элемент Из {e} Цикл\n\t$0\nКонецЦикла;"),
        ("если", "Если … Тогда", "Если {e} Тогда\n\t$0\nКонецЕсли;"),
        ("еслине", "Если НЕ … Тогда", "Если НЕ {e} Тогда\n\t$0\nКонецЕсли;"),
        ("неопр", "Если … = Неопределено Тогда", "Если {e} = Неопределено Тогда\n\t$0\nКонецЕсли;"),
        ("зз", "Если ЗначениеЗаполнено(…) Тогда", "Если ЗначениеЗаполнено({e}) Тогда\n\t$0\nКонецЕсли;"),
        ("пока", "Пока … Цикл", "Пока {e} Цикл\n\t$0\nКонецЦикла;"),
        ("возврат", "Возврат …;", "Возврат {e};$0"),
        ("сообщить", "Сообщить(…);", "Сообщить({e});$0"),
    };

    public static readonly Snippet[] All =
    {
        new("Если…", "Если … Тогда … КонецЕсли;", "Если $0 Тогда\n\t\nКонецЕсли;"),
        new("ЕслиИначе…", "Если … Тогда … Иначе … КонецЕсли;", "Если $0 Тогда\n\t\nИначе\n\t\nКонецЕсли;"),
        new("ДляКаждого…", "Для Каждого … Из … Цикл … КонецЦикла;", "Для Каждого Элемент Из $0 Цикл\n\t\nКонецЦикла;"),
        new("Для…", "Для Сч = 1 По … Цикл … КонецЦикла;", "Для Сч = 1 По $0 Цикл\n\t\nКонецЦикла;"),
        new("Пока…", "Пока … Цикл … КонецЦикла;", "Пока $0 Цикл\n\t\nКонецЦикла;"),
        new("Попытка…", "Попытка … Исключение … КонецПопытки;",
            "Попытка\n\t$0\nИсключение\n\tТекстОшибки = ОписаниеОшибки();\n\tВызватьИсключение ТекстОшибки;\nКонецПопытки;"),
        new("Процедура…", "Процедура … КонецПроцедуры", "Процедура $0()\n\t\nКонецПроцедуры"),
        new("Функция…", "Функция … КонецФункции", "Функция $0()\n\t\n\tВозврат Неопределено;\nКонецФункции"),
        new("Область…", "#Область … #КонецОбласти", "#Область $0\n\n#КонецОбласти"),
        new("ЗапросВыборка…", "Новый Запрос + обход выборки",
            "Запрос = Новый Запрос;\nЗапрос.Текст =\n\t\"ВЫБРАТЬ\n\t|\t$0\n\t|ИЗ\n\t|\t\";\nВыборка = Запрос.Выполнить().Выбрать();\nПока Выборка.Следующий() Цикл\n\t\nКонецЦикла;"),
    };

    public static string UserFile => AppPaths.Data("snippets.txt");

    public const string UserFileSample =
        "# Свои шаблоны OneCAssist. Строка «== Имя | Описание» начинает шаблон, следующие строки — его текст.\n" +
        "# $0 — где окажется курсор. Отступы — табуляцией (или по 4 пробела).\n" +
        "# Строки с # до первого шаблона — комментарии; внутри шаблона # — обычный текст (#Область).\n" +
        "# Файл перечитывается сам после сохранения. Шаблон с именем встроенного заменяет встроенный.\n" +
        "\n" +
        "== МенеджерЗаписи… | Запись в регистр сведений через менеджер записи\n" +
        "Запись = РегистрыСведений.$0.СоздатьМенеджерЗаписи();\n" +
        "Запись.Записать();\n" +
        "\n" +
        "== СообщениеПользователю… | Сообщение пользователю с привязкой к полю\n" +
        "Сообщение = Новый СообщениеПользователю;\n" +
        "Сообщение.Текст = \"$0\";\n" +
        "Сообщение.Сообщить();\n";

    /// <summary>
    /// Parses the user file: "== Имя | Описание" starts a template, the following lines are its body.
    /// A missing $0 puts the caret at the end; extra $0 are dropped; 4 leading spaces count as a tab.
    /// </summary>
    public static List<Snippet> ParseUser(string text)
    {
        var res = new List<Snippet>();
        string? name = null, desc = null;
        var body = new List<string>();
        void Flush()
        {
            if (name == null) return;
            while (body.Count > 0 && body[^1].Trim().Length == 0) body.RemoveAt(body.Count - 1);
            if (body.Count > 0)
            {
                string b = string.Join("\n", body);
                int first = b.IndexOf("$0", StringComparison.Ordinal);
                if (first < 0) b += "$0";
                else b = b[..(first + 2)] + b[(first + 2)..].Replace("$0", "");
                res.Add(new Snippet(name, desc ?? name, b));
            }
            name = null; body.Clear();
        }
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (raw.StartsWith("==", StringComparison.Ordinal))
            {
                Flush();
                string head = raw[2..].Trim();
                int bar = head.IndexOf('|');
                name = (bar >= 0 ? head[..bar] : head).Trim();
                desc = bar >= 0 ? head[(bar + 1)..].Trim() : null;
                if (name.Length == 0) name = null;
                continue;
            }
            if (name == null) continue; // text before the first template: comments
            var line = new StringBuilder();
            int i = 0;
            while (i < raw.Length)
            {
                if (raw[i] == '\t') { line.Append('\t'); i++; }
                else if (i + 4 <= raw.Length && raw.Substring(i, 4) == "    ") { line.Append('\t'); i += 4; }
                else break;
            }
            line.Append(raw[i..].TrimEnd());
            body.Add(line.ToString());
        }
        Flush();
        return res;
    }

    /// <summary>Reads the user file; empty list if it is missing, null if it could not be read (busy: try again later).</summary>
    public static List<Snippet>? LoadUser(string path)
    {
        try { return File.Exists(path) ? ParseUser(File.ReadAllText(path)) : new List<Snippet>(); }
        catch (Exception ex) { Log.Write("шаблоны пользователя: " + ex.Message); return null; }
    }

    /// <summary>Text with the caret marker removed and indentation tabs shown, for the doc panel.</summary>
    public static string Preview(Snippet s) => s.Body.Replace("$0", "▌").Replace("\t", "    ");

    /// <summary>The template as one text for a paste: later lines get the indent of the first. stop: the caret in it.</summary>
    public static (string text, int stop) Text(string body, string lineBefore)
    {
        string indent = new(lineBefore.TakeWhile(ch => ch is ' ' or '\t').ToArray());
        string text = body.TrimStart('\t').Replace("\n", "\n" + indent);
        int stop = text.IndexOf("$0", System.StringComparison.Ordinal);
        return stop < 0 ? (text, text.Length) : (text.Remove(stop, 2), stop);
    }

    /// <summary>Lines of the body: (relative indent level, content, caret column in content or -1).</summary>
    public static List<(int indent, string text, int caret)> Lines(string body) =>
        body.Split('\n').Select(l =>
        {
            int n = 0;
            while (n < l.Length && l[n] == '\t') n++;
            string t = l[n..];
            int c = t.IndexOf("$0", System.StringComparison.Ordinal);
            return (n, c >= 0 ? t.Remove(c, 2) : t, c);
        }).ToList();
}
