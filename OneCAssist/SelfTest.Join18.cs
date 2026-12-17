using System;
using System.IO;
using System.Linq;
using OneCAssist.Completion;
using OneCAssist.Metadata;

namespace OneCAssist;

internal static partial class SelfTest
{
    private static void Join18Checks()
    {
        var dir = Directory.CreateTempSubdirectory("OneCAssist-join-");
        try
        {
            SampleDump.WriteTo(dir.FullName);
            var cfg = ConfigMetadata.Load(dir.FullName)!;
            var md = new MetadataIndex(cfg);
            const string query = "ВЫБРАТЬ Т.Код ИЗ Справочник.Номенклатура КАК Т ЛЕВОЕ СОЕДИНЕНИЕ Справочник.ЕдиницыИзмерения КАК Е ПО ";
            const string join = "ЕдиницаИзмерения = Е.Ссылка";
            bool Has(string text, string value = join) => QueryCompletion.Pool(text, null, md).Any(c => c.Text == value);
            Check(Has(query + "Т.") && Has(query + "Т.", "ЕдиницаИзмерения") &&
                Has(query + "Е.", "Ссылка = Т.ЕдиницаИзмерения"), "соединение: прямое и обратное условие, сохранены поля");
            var engine = new CompletionEngine();
            try
            {
                engine.SetMetadata(md);
                engine.SetModel(new ModuleModel(""));
                Expect(engine, "", "З.Текст = \"" + query + "Т.Ед", join);
            }
            finally { engine.SetMetadata(null); }
            Check(Has("ВЫБРАТЬ Т.Код ИЗ Справочник.ЕдиницыИзмерения КАК Т; " + query + "т.Ед") &&
                !Has(query + "Т.Код = Е.Код ГДЕ Т.") && !Has(query.Replace("КАК Е", "КАК Т") + "Т."),
                "соединение: текущий пакет и отсутствие неоднозначных псевдонимов");
            var source = cfg.Find(MdKind.Catalog, "Номенклатура")!;
            var field = source.Attributes.First(a => a.Name == "ЕдиницаИзмерения");
            field.Types.Add("Строка");
            Check(!Has(query + "Т."), "соединение: составной тип поля пропускается");
            field.Types.RemoveAt(field.Types.Count - 1);
            source.Attributes.Add(new MdAttribute { Name = "ДругаяЕдиница", Types = field.Types });
            Check(!Has(query + "Т."), "соединение: несколько возможных условий без догадок");
        }
        finally { dir.Delete(true); }
    }
}
