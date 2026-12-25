using System;
using System.Drawing;
using System.IO;
using System.Linq;
using OneCAssist.Completion;
using OneCAssist.Metadata;
using OneCAssist.UI;

namespace OneCAssist;

// Cases found by running --check over the open 1C library (БСП): valid code that used to be reported.
internal static partial class SelfTest
{
    private static void CorpusChecks()
    {
        string[] Messages(string body, string directive = "") =>
            Diagnostics.Check(new ModuleModel($"{directive}Процедура Тест(Ссылка)\n{body}\nКонецПроцедуры\n")).Select(p => p.Message).ToArray();

        const string gap = "\tТекст = \"ВЫБРАТЬ\"\n\t\t+ Символы.ПС + \"\n\n\t\t|ИЗ\n\t\t// пояснение\n\n\t\t|\t\" + Ссылка;\n\tСообщить(Текст);";
        Check(Messages(gap).Length == 0, "корпус: пустая строка внутри многострочного текста");
        var open = new ModuleModel("Процедура Тест()\n\tТекст = \"начало\n\n\tДругая = 1;\nКонецПроцедуры\n");
        Check(open.FindMethod("Тест")!.Vars.ContainsKey("Другая"), "корпус: незакрытая кавычка не поглощает код после пустой строки");
        Check(IntentStats.Split(gap.Split('\n'), 0, 20).Count == 2, "корпус: предсказание видит текст с пустой строкой как один оператор");

        Check(!Messages("\tПолучитьФайлы(Ссылка, , , Ложь);\n\tПоместитьФайлы(Ссылка);", "&НаКлиенте\n").Any(m => m.Contains("не найден")),
            "корпус: ПолучитьФайлы и ПоместитьФайлы — функции платформы");
        Check(!Messages("\tСообщить(Команды.Количество());\n\tКоманда = 1;\n\tСообщить(Команда);", "&НаКлиенте\n").Any(m => m.Contains("нигде не присваивается")),
            "корпус: свойства формы — не опечатки");
        Check(Messages("\tУстановитьБлокировкуСеансов(Ссылка);", "&НаКлиенте\n").Any(m => m.Contains("недоступно на клиенте")) &&
              Messages("\tДиалог = Новый ДиалогВыбораЦвета;\n\tСообщить(Диалог);", "&НаСервере\n").Any(m => m.Contains("недоступен на сервере")),
            "доступность: новые функции и типы");

        foreach (var side in new[] { Directives.ServerOnlyFunctions, Directives.ClientOnlyFunctions })
            Check(side.All(BslLibrary.Globals.ContainsKey), "доступность: все функции списков есть в справочнике — " + side.FirstOrDefault(f => !BslLibrary.Globals.ContainsKey(f)));
        Check(!Directives.ServerOnlyFunctions.Overlaps(Directives.ClientOnlyFunctions) && !Directives.ServerOnlyTypes.Overlaps(Directives.ClientOnlyTypes),
            "доступность: списки клиента и сервера не пересекаются");
        Check(BslLibrary.Types["СистемнаяИнформация"].Members.ContainsKey("ВерсияПриложения") && BslLibrary.Types["ИнтернетПочта"].Members.ContainsKey("Подключиться"),
            "справочник: типы из Синтакс-помощника");
        Check(ModuleModel.TidyDoc("Строка       - имя   реквизита - не пусто") == "Строка — имя реквизита - не пусто" && ModuleModel.TidyDoc("а-б") == "а-б",
            "описание: столбцы из пробелов убраны");

        // A wrongly packed single-file exe passes every engine test and then cannot read the 1C editor.
        string automation = "";
        try { _ = System.Windows.Automation.AutomationElement.RootElement.Current.ProcessId; }
        catch (TypeInitializationException ex) { automation = ex.GetBaseException().ToString(); }
        Check(automation == "", "сборка: UI Automation загружается " + automation);

        QueryCorpusChecks();
        TextDrawingChecks();
    }

    private static void QueryCorpusChecks()
    {
        var dir = Directory.CreateTempSubdirectory("OneCAssist-corpus-");
        try
        {
            SampleDump.WriteTo(dir.FullName);
            var md = new MetadataIndex(ConfigMetadata.Load(dir.FullName)!);
            string[] Fields(string query)
            {
                var res = new System.Collections.Generic.List<Problem>();
                var lines = query.Split('\n');
                QueryChecks.Check(new ModuleModel("Процедура Тест()\n\tТекст = \"" + string.Join("\n\t|", lines) + "\";\nКонецПроцедуры\n"), md, res);
                return res.Select(p => p.Message).ToArray();
            }
            Check(Fields("ВЫБРАТЬ Т.Артикл\nИЗ Справочник.Номенклатура КАК Т").Length == 1, "корпус: ошибка в поле по-прежнему видна");
            Check(Fields("ВЫБРАТЬ Т.Своё\nИЗ (ВЫБРАТЬ Н.Код КАК Своё\nИЗ Справочник.Номенклатура КАК Н\nОБЪЕДИНИТЬ ВСЕ\nВЫБРАТЬ Т.Код\nИЗ Справочник.Номенклатура КАК Т) КАК Т").Length == 0,
                "корпус: псевдоним вложенного запроса с ОБЪЕДИНИТЬ не путается с внешним");
            Check(Fields("ВЫБРАТЬ Т.Своё\nИЗ (ВЫБРАТЬ Т.Код КАК Своё\nИЗ Справочник.Номенклатура КАК Т) КАК Т").Length == 0,
                "корпус: один псевдоним на двух уровнях запроса");
            Check(Fields("ВЫБРАТЬ Т.Ссылка, Т.ЕдиницаИзмерения КАК Е, СУММА(Т.Код) КАК Т, Е.НетТакого\nИЗ Справочник.Номенклатура КАК Т\nЛЕВОЕ СОЕДИНЕНИЕ Справочник.ЕдиницыИзмерения КАК Е\nПО Т.ЕдиницаИзмерения = Е.Ссылка ГДЕ Т.Артикл = 1").Length == 2,
                "корпус: псевдоним поля не мешает проверить источник с тем же именем");

            var form = new MdForm { Name = "Форма", Attributes = { new MdAttribute { Name = "Дата" }, new MdAttribute { Name = "Метаданные" } } };
            var module = new ModuleModel("&НаСервереБезКонтекста\nПроцедура Тест()\n\tСообщить(Дата);\n\tСообщить(Метаданные.Имя);\nКонецПроцедуры\n")
                { Md = md, Owner = new ModuleOwner(null, form, "Form") };
            var context = Diagnostics.Check(module, md, strict: true).Where(p => p.Message.Contains("контекст формы недоступен")).ToArray();
            Check(context.Length == 1 && context[0].Line == 2, "корпус: реквизит с именем функции — ошибка, с именем глобального свойства — нет");
        }
        finally { dir.Delete(true); }
    }

    // Letters must keep the background colour around them and be the same inside a batch and without it.
    private static void TextDrawingChecks()
    {
        using var font = new Font("Segoe UI", 10f);
        Bitmap Draw(bool batch)
        {
            using var canvas = new Canvas(new Size(120, 60));
            canvas.Graphics.Clear(Color.White);
            using (batch ? SmoothText.Batch(canvas.Graphics) : null)
            {
                SmoothText.DrawText(canvas.Graphics, "Привет", font, new Point(4, 4), Color.Black, System.Windows.Forms.TextFormatFlags.NoPrefix);
                SmoothText.DrawText(canvas.Graphics, "Второй", font, new Point(4, 30), Color.Red, System.Windows.Forms.TextFormatFlags.NoPrefix);
            }
            return canvas.ToBitmap();
        }
        int cut = Enumerable.Range(1, 300).Count(i =>
        {
            string s = string.Concat(Enumerable.Repeat("Переменная «Имя» ", i % 5 + 1)) + i;
            return SmoothText.MeasureText(s, font).Width < SmoothText.WidthOf(s, font);
        });
        Check(cut == 0, "текст: измеренной ширины хватает без многоточия");
        using var single = Draw(false);
        using var batched = Draw(true);
        int ink = 0, different = 0, coloured = 0;
        for (int y = 0; y < single.Height; y++)
            for (int x = 0; x < single.Width; x++)
            {
                var c = single.GetPixel(x, y);
                if (c.ToArgb() != batched.GetPixel(x, y).ToArgb()) different++;
                if (y >= 28) continue;
                if (c.R < 128) ink++;
                if (c.R != c.G || c.G != c.B) coloured++;
            }
        Check(ink > 40 && coloured == 0 && single.GetPixel(0, 0).ToArgb() == Color.White.ToArgb(), "текст: серое сглаживание на чистом фоне");
        Check(different == 0, "текст: пакетный вывод совпадает с обычным");
    }
}
