using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OneCAssist.Metadata;

/// <summary>Checks of the dump loader on <see cref="SampleDump"/>. Returns the number of failures.</summary>
internal static class MetadataSelfTest
{
    private static int _fails;

    public static int Run()
    {
        _fails = 0;
        string dir = Path.Combine(Path.GetTempPath(), "OneCAssist-md-" + Guid.NewGuid().ToString("N"));
        try
        {
            SampleDump.WriteTo(dir);
            Check("нет Configuration.xml → null", ConfigMetadata.Load(Path.Combine(dir, "Catalogs")) == null);

            // A broken file must be skipped without breaking the rest.
            File.WriteAllText(Path.Combine(dir, "Catalogs", "Битый.xml"), "<MetaDataObject><Catalog><Properties><Name>Би");

            var md = ConfigMetadata.Load(dir);
            Check("загрузка", md != null);
            if (md == null) return _fails;

            Check("имя конфигурации", md.Name == "ДемоКонфигурация", md.Name);
            Check("битый файл пропущен", md.Find(MdKind.Catalog, "Битый") == null);
            Check("число объектов", md.All.Count() == 8, md.All.Count().ToString());

            // Catalog
            var nom = md.Find(MdKind.Catalog, "номенклатура"); // case-insensitive lookup
            Check("справочник Номенклатура", nom != null);
            if (nom != null)
            {
                Check("синоним", nom.Synonym == "Номенклатура");
                Check("реквизиты справочника", Names(nom.Attributes) == "Артикул,ЕдиницаИзмерения,ВидНоменклатуры", Names(nom.Attributes));
                Check("тип Строка", TypeOf(nom.Attributes, "Артикул") == "Строка", TypeOf(nom.Attributes, "Артикул"));
                Check("тип СправочникСсылка", TypeOf(nom.Attributes, "ЕдиницаИзмерения") == "СправочникСсылка.ЕдиницыИзмерения", TypeOf(nom.Attributes, "ЕдиницаИзмерения"));
                Check("тип ПеречислениеСсылка", TypeOf(nom.Attributes, "ВидНоменклатуры") == "ПеречислениеСсылка.ВидыНоменклатуры", TypeOf(nom.Attributes, "ВидНоменклатуры"));
                Check("синоним реквизита", nom.Attributes.FirstOrDefault(a => a.Name == "ЕдиницаИзмерения")?.Synonym == "Единица измерения");
                var ts = nom.TabularSections.FirstOrDefault();
                Check("ТЧ ДополнительныеРеквизиты", nom.TabularSections.Count == 1 && ts?.Name == "ДополнительныеРеквизиты");
                Check("реквизиты ТЧ", ts != null && Names(ts.Attributes) == "Свойство,Значение" && ts.Attributes.All(a => Joined(a) == "Строка"));
                Check("модуль менеджера", nom.ManagerModulePath != null && File.Exists(nom.ManagerModulePath));
                Check("экспорт модуля менеджера", nom.ExportMethods.Count == 1 && nom.ExportMethods[0].Name == "АртикулНоменклатуры"
                                                  && nom.ExportMethods[0].IsFunction && nom.ExportMethods[0].ParamsText == "Ссылка");

                var form = nom.Forms.FirstOrDefault(f => f.Name == "ФормаЭлемента");
                Check("форма ФормаЭлемента", nom.Forms.Count == 1 && form != null);
                if (form != null)
                {
                    Check("модуль формы", form.ModulePath != null && File.Exists(form.ModulePath));
                    Check("реквизит формы Объект", TypeOf(form.Attributes, "Объект") == "СправочникОбъект.Номенклатура", TypeOf(form.Attributes, "Объект"));
                    Check("реквизит формы ТаблицаЗначений", TypeOf(form.Attributes, "ИсторияЦен") == "ТаблицаЗначений");
                    Check("заголовок реквизита формы", form.Attributes.FirstOrDefault(a => a.Name == "ИсторияЦен")?.Synonym == "История цен");
                    Check("колонки реквизита формы", form.AttributeColumns.TryGetValue("историяцен", out var cols)
                                                     && Names(cols) == "Период,Цена" && Joined(cols[0]) == "Дата" && Joined(cols[1]) == "Число");
                    Check("элементы формы", Item(form, "Наименование") == "InputField|Объект.Description"
                                            && Item(form, "Артикул") == "InputField|Объект.Артикул"
                                            && Item(form, "ДополнительныеРеквизиты") == "Table|Объект.ДополнительныеРеквизиты",
                          string.Join(";", form.Items.Select(i => i.Name + ":" + i.Kind)));
                    Check("вложенные элементы таблицы", Item(form, "ДополнительныеРеквизитыЗначение") == "InputField|Объект.ДополнительныеРеквизиты.Значение");
                    Check("служебные подэлементы не считаются", form.Items.Count == 5, form.Items.Count.ToString());
                }
            }
            Check("справочник ЕдиницыИзмерения", md.Find(MdKind.Catalog, "ЕдиницыИзмерения") is { Attributes.Count: 0, Forms.Count: 0 });

            // Document
            var doc = md.Find(MdKind.Document, "ЗаказКлиента");
            Check("документ ЗаказКлиента", doc != null);
            if (doc != null)
            {
                Check("реквизиты документа", Names(doc.Attributes) == "Контрагент,Сумма" && TypeOf(doc.Attributes, "Сумма") == "Число");
                var tov = doc.TabularSections.FirstOrDefault(t => t.Name == "Товары");
                Check("ТЧ Товары", tov != null && Names(tov.Attributes) == "Номенклатура,Количество,Цена,Сумма"
                                   && TypeOf(tov.Attributes, "Номенклатура") == "СправочникСсылка.Номенклатура"
                                   && TypeOf(tov.Attributes, "Цена") == "Число");
                Check("модуль объекта документа", doc.ObjectModulePath != null && doc.ManagerModulePath == null && doc.ExportMethods.Count == 0);
            }

            var en = md.Find(MdKind.Enum, "ВидыНоменклатуры");
            Check("значения перечисления", en != null && string.Join(",", en.EnumValues) == "Товар,Услуга");

            var cst = md.Find(MdKind.Constant, "ОсновнаяВалюта");
            Check("тип константы", cst != null && TypeOf(cst.Attributes, "Значение") == "Строка");

            var prices = md.Find(MdKind.InformationRegister, "ЦеныНоменклатуры");
            Check("регистр сведений", prices != null && prices.Periodicity == "Day"
                                      && Names(prices.Dimensions) == "Номенклатура" && Names(prices.Resources) == "Цена"
                                      && TypeOf(prices.Dimensions, "Номенклатура") == "СправочникСсылка.Номенклатура");
            Check("определяемый тип раскрыт", prices != null
                  && TypeOf(prices.Attributes, "Источник") == "СправочникСсылка.Номенклатура,ДокументСсылка.ЗаказКлиента",
                  prices == null ? "" : TypeOf(prices.Attributes, "Источник"));

            var stock = md.Find(MdKind.AccumulationRegister, "ОстаткиТоваров");
            Check("регистр накопления", stock != null && stock.RegisterType == "Balance"
                                        && Names(stock.Dimensions) == "Номенклатура" && Names(stock.Resources) == "Количество");

            // Common module
            var cm = md.Find(MdKind.CommonModule, "ОбщегоНазначенияСервер");
            Check("общий модуль", cm != null && cm.ModulePath != null);
            if (cm != null)
            {
                Check("флаги общего модуля", cm.Server && cm.ServerCall && !cm.Client && !cm.Global);
                Check("только экспортные методы", cm.ExportMethods.Count == 1, string.Join(",", cm.ExportMethods.Select(m => m.Name)));
                var m = cm.ExportMethods.FirstOrDefault();
                Check("экспортная функция", m != null && m.Name == "ЗначениеРеквизитаОбъекта" && m.IsFunction);
                Check("параметры на нескольких строках", m?.ParamsText == "Ссылка, ИмяРеквизита", m?.ParamsText);
                Check("строка заголовка", m?.Line == 12, m?.Line.ToString());
                Check("комментарий метода", m != null && m.DocComment.StartsWith("Возвращает значение реквизита", StringComparison.Ordinal)
                                            && m.DocComment.Contains("Параметры:") && m.DocComment.Contains("Возвращаемое значение:")
                                            && !m.DocComment.Contains("//"), m?.DocComment);
                Check("неэкспортная процедура исключена", cm.ExportMethods.All(x => x.Name != "ПроверитьИмяРеквизита"));
            }

            // Module owner detection
            if (nom != null && nom.Forms.Count > 0 && nom.Forms[0].ModulePath is { } formModule)
            {
                string edited = File.ReadAllText(formModule) + "\r\n&НаКлиенте\r\nПроцедура НоваяПроцедура()\r\nКонецПроцедуры\r\n";
                var own = md.FindModuleOwner(edited);
                Check("владелец модуля формы", own is { } o1 && o1.obj == nom && o1.form?.Name == "ФормаЭлемента" && o1.moduleKind == "Form",
                      own == null ? "null" : $"{own.Value.obj}/{own.Value.form?.Name}/{own.Value.moduleKind}");
            }
            if (doc?.ObjectModulePath != null)
            {
                var own = md.FindModuleOwner(File.ReadAllText(doc.ObjectModulePath));
                Check("владелец модуля объекта", own is { } o2 && o2.obj == doc && o2.form == null && o2.moduleKind == "Object");
            }
            if (cm?.ModulePath != null)
            {
                var own = md.FindModuleOwner(File.ReadAllText(cm.ModulePath).Replace("\r\n", "\n"));
                Check("владелец общего модуля", own is { } o3 && o3.obj == cm && o3.moduleKind == "Common");
            }
            Check("чужой модуль не сопоставлен", md.FindModuleOwner("Процедура А()\nКонецПроцедуры\nПроцедура Б()\nКонецПроцедуры") == null);
            Check("пустой модуль", md.FindModuleOwner("") == null);

            // Scanner robustness on unfinished code
            var broken = BslScanner.Scan("Функция Недописанная(Парам1,\n\tПарам2", exportOnly: false);
            Check("недописанный заголовок", broken.Count == 1 && broken[0].Name == "Недописанная");
            var strParen = BslScanner.Scan("Процедура П(А = \")\", Б) Экспорт\nКонецПроцедуры", exportOnly: true);
            Check("скобка в строке по умолчанию", strParen.Count == 1 && strParen[0].ParamsText == "А = \")\", Б");
            Check("нормализация прочих типов", ConfigMetadata.NormalizeType("v8:ValueListType") == "СписокЗначений"
                                               && ConfigMetadata.NormalizeType("cfg:DocumentObject.Х") == "ДокументОбъект.Х"
                                               && ConfigMetadata.NormalizeType("v8:Something") == "Something"
                                               && ConfigMetadata.NormalizeType("cfg:Characteristic.Свойства") == "Характеристика.Свойства");
            Check("одно общее имя — не владелец", md.FindModuleOwner("Процедура ПриСозданииНаСервере(Отказ)\nКонецПроцедуры\nПроцедура Другая()\nКонецПроцедуры") == null);
        }
        catch (Exception ex)
        {
            Fail("исключение: " + ex);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* temp folder cleanup is best-effort */ }
        }
        Console.WriteLine(_fails == 0 ? "Метаданные: все проверки пройдены" : $"Метаданные: провалов {_fails}");
        return _fails;
    }

    private static string Names(IEnumerable<MdAttribute> list) => string.Join(",", list.Select(a => a.Name));
    private static string Joined(MdAttribute a) => string.Join(",", a.Types);
    private static string TypeOf(IEnumerable<MdAttribute> list, string name) =>
        list.FirstOrDefault(a => a.Name == name) is { } a ? Joined(a) : "<нет>";
    private static string Item(MdForm f, string name) =>
        f.Items.FirstOrDefault(i => i.Name == name) is { } i ? i.Kind + "|" + i.DataPath : "<нет>";

    private static void Check(string what, bool ok, string? detail = null)
    {
        if (ok) Console.WriteLine("ok   " + what);
        else Fail(what + (detail != null ? $"  [{detail}]" : ""));
    }

    private static void Fail(string what)
    {
        _fails++;
        Console.WriteLine("FAIL " + what);
    }
}
