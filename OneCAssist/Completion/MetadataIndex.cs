using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using OneCAssist.Metadata;

namespace OneCAssist.Completion;

/// <summary>Which configuration object/form the open module belongs to.</summary>
internal sealed record ModuleOwner(MdObject? Object, MdForm? Form, string Kind) // Kind: Object, Manager, Form, Common
{
    public string? SourcePath => Kind switch
    {
        "Object" => Object?.ObjectModulePath, "Manager" => Object?.ManagerModulePath,
        "Common" => Object?.ModulePath, "Form" => Form?.ModulePath, _ => null
    };
    public string Describe => Object == null ? "" :
        $"{MetadataIndex.KindTitle(Object.Kind)}.{Object.Name}" + (Form != null ? $" · форма {Form.Name}" : Kind switch
        {
            "Object" => " · модуль объекта", "Manager" => " · модуль менеджера", "Common" => " · общий модуль", _ => "",
        });
}

/// <summary>
/// Turns loaded configuration metadata into type definitions understood by the engine
/// (Справочники.Номенклатура.НайтиПоКоду(...).Артикул), plus tables and fields for query text.
/// Thread-safe for reads; types are built lazily and cached.
/// </summary>
internal sealed class MetadataIndex
{
    /// <summary>Type-name prefixes per metadata kind. null = no such type.</summary>
    private sealed record KindInfo(MdKind Kind, string Collection, string Manager, string? Ref, string? Obj, string? Selection,
        string? QueryTable, string Title, string? TabPrefix);

    private static readonly KindInfo[] Kinds =
    {
        new(MdKind.Catalog, "СправочникиМенеджер", "СправочникМенеджер", "СправочникСсылка", "СправочникОбъект", "СправочникВыборка", "Справочник", "Справочник", "Справочник"),
        new(MdKind.Document, "ДокументыМенеджер", "ДокументМенеджер", "ДокументСсылка", "ДокументОбъект", "ДокументВыборка", "Документ", "Документ", "Документ"),
        new(MdKind.Enum, "ПеречисленияМенеджер", "ПеречислениеМенеджер", "ПеречислениеСсылка", null, null, "Перечисление", "Перечисление", null),
        new(MdKind.Constant, "КонстантыМенеджер", "КонстантаМенеджер", null, null, null, "Константа", "Константа", null),
        new(MdKind.InformationRegister, "РегистрыСведенийМенеджер", "РегистрСведенийМенеджер", null, null, "РегистрСведенийВыборка", "РегистрСведений", "РегистрСведений", null),
        new(MdKind.AccumulationRegister, "РегистрыНакопленияМенеджер", "РегистрНакопленияМенеджер", null, null, "РегистрНакопленияВыборка", "РегистрНакопления", "РегистрНакопления", null),
        new(MdKind.AccountingRegister, "РегистрыБухгалтерииМенеджер", "РегистрБухгалтерииМенеджер", null, null, null, "РегистрБухгалтерии", "РегистрБухгалтерии", null),
        new(MdKind.ChartOfCharacteristicTypes, "ПланыВидовХарактеристикМенеджер", "ПланВидовХарактеристикМенеджер", "ПланВидовХарактеристикСсылка", "ПланВидовХарактеристикОбъект", "ПланВидовХарактеристикВыборка", "ПланВидовХарактеристик", "ПланВидовХарактеристик", "ПланВидовХарактеристик"),
        new(MdKind.ChartOfAccounts, "ПланыСчетовМенеджер", "ПланСчетовМенеджер", "ПланСчетовСсылка", "ПланСчетовОбъект", "ПланСчетовВыборка", "ПланСчетов", "ПланСчетов", "ПланСчетов"),
        new(MdKind.ExchangePlan, "ПланыОбменаМенеджер", "ПланОбменаМенеджер", "ПланОбменаСсылка", "ПланОбменаОбъект", "ПланОбменаВыборка", "ПланОбмена", "ПланОбмена", "ПланОбмена"),
        new(MdKind.BusinessProcess, "БизнесПроцессыМенеджер", "БизнесПроцессМенеджер", "БизнесПроцессСсылка", "БизнесПроцессОбъект", "БизнесПроцессВыборка", "БизнесПроцесс", "БизнесПроцесс", "БизнесПроцесс"),
        new(MdKind.Task, "ЗадачиМенеджер", "ЗадачаМенеджер", "ЗадачаСсылка", "ЗадачаОбъект", "ЗадачаВыборка", "Задача", "Задача", "Задача"),
        new(MdKind.DataProcessor, "ОбработкиМенеджер", "ОбработкаМенеджер", null, "ОбработкаОбъект", null, null, "Обработка", "Обработка"),
        new(MdKind.Report, "ОтчетыМенеджер", "ОтчетМенеджер", null, "ОтчетОбъект", null, null, "Отчет", "Отчет"),
        new(MdKind.DocumentJournal, "ЖурналыДокументовМенеджер", "ЖурналДокументовМенеджер", null, null, null, "ЖурналДокументов", "ЖурналДокументов", null),
    };

    public static readonly string[] QueryClasses = Kinds.Where(k => k.QueryTable != null).Select(k => k.QueryTable!).ToArray();

    public readonly ConfigMetadata Config;
    private readonly ConcurrentDictionary<string, TypeDef?> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (MdObject obj, MdForm form)> _forms = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ModuleOwner?> _owners = new(StringComparer.Ordinal);
    private const int MaxOwnerCache = 256;

    public MetadataIndex(ConfigMetadata config) { Config = config; }

    public static string KindTitle(MdKind k) => Kinds.FirstOrDefault(x => x.Kind == k)?.Title ?? (k == MdKind.CommonModule ? "ОбщийМодуль" : k.ToString());

    public int ObjectCount => Config.All.Count();

    // ------------------------------------------------------------------ module owner

    public ModuleOwner? OwnerOf(string moduleText)
    {
        if (string.IsNullOrEmpty(moduleText)) return null;
        // Memo by the set of method names: ordinary edits inside methods do not change it.
        var names = BslScanner.MethodNames(moduleText);
        if (names.Count == 0) return null;
        string key = string.Join("\n", names.Select(n => n.ToLowerInvariant()).OrderBy(n => n, StringComparer.Ordinal));
        if (_owners.TryGetValue(key, out var cached)) return cached;
        ModuleOwner? owner = null;
        try
        {
            if (Config.FindModuleOwner(names, moduleText.Length) is { } o && o.obj != null)
                owner = new ModuleOwner(o.obj, o.form, o.moduleKind);
        }
        catch (Exception ex) { Log.Debug("owner: " + ex.Message); }
        if (_owners.Count >= MaxOwnerCache) _owners.Clear();
        _owners[key] = owner;
        return owner;
    }

    // ------------------------------------------------------------------ head resolution

    /// <summary>Type of a bare identifier at the start of a chain, given the module owner; null if unknown.</summary>
    public TypeRef? ResolveHead(ModuleOwner? owner, string name)
    {
        if (owner?.Object is { } obj)
        {
            if (owner.Form is { } form)
            {
                string fk = FormKey(obj, form);
                _forms[fk] = (obj, form);
                if (name.Equals("Элементы", StringComparison.OrdinalIgnoreCase)) return new TypeRef("ЭлементыФормы:" + fk);
                var attr = form.Attributes.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (attr != null)
                {
                    string? t = attr.Types.FirstOrDefault();
                    if (t != null && (IsObjectType(t) || t.StartsWith("РегистрСведенийМенеджерЗаписи.", StringComparison.Ordinal)))
                        return new TypeRef("ДанныеФормы:" + t);
                    if (form.AttributeColumns.TryGetValue(attr.Name, out var cols))
                        return new TypeRef("ДанныеФормыКоллекция") { RowExtra = new HashSet<string>(cols.Select(c => c.Name), StringComparer.OrdinalIgnoreCase) };
                    // a value table on a form is form data, not ТаблицаЗначений
                    if (t == "ТаблицаЗначений") return new TypeRef("ДанныеФормыКоллекция");
                    return t != null ? new TypeRef(t) : null;
                }
            }
            else if (owner.Kind == "Object" && Info(obj.Kind)?.Obj is { } objPrefix)
            {
                string objType = objPrefix + "." + obj.Name;
                if (name.Equals("ЭтотОбъект", StringComparison.OrdinalIgnoreCase)) return new TypeRef(objType);
                if (TypeRegistry.TryGet(objType, out var def) && def.Members.TryGetValue(name, out var mem) && !mem.IsMethod && mem.Returns.Length > 0)
                    return new TypeRef(mem.Returns);
            }
        }
        if (Config.Find(MdKind.CommonModule, name) != null) return new TypeRef("ОбщийМодуль." + name);
        return null;
    }

    /// <summary>Identifiers available without a dot in this module: common modules, object/form attributes.</summary>
    public IEnumerable<(string name, string detail, string subtitle, string body, CandidateKind kind)> Globals(ModuleOwner? owner)
    {
        if (Config.Objects.TryGetValue(MdKind.CommonModule, out var cms))
            foreach (var cm in cms.Values)
                yield return (cm.Name, "общий модуль", "Общий модуль" + CommonFlags(cm), Describe(cm.Synonym, cm.Comment, $"Экспортных методов: {cm.ExportMethods.Count}"), CandidateKind.Metadata);

        if (owner?.Object is not { } obj) yield break;
        if (owner.Form is { } form)
        {
            foreach (var a in form.Attributes)
                yield return (a.Name, a.Types.Count > 0 ? ": " + Short(a.Types[0]) : "реквизит", $"Реквизит формы {form.Name}", Describe(a.Synonym, a.Comment, TypesText(a)), CandidateKind.Field);
        }
        else if (owner.Kind == "Object" && Info(obj.Kind)?.Obj != null) // record set modules of registers: no attributes as globals
        {
            foreach (var a in AllAttributes(obj))
                yield return (a.Name, a.Types.Count > 0 ? ": " + Short(a.Types[0]) : "реквизит", $"Реквизит {KindTitle(obj.Kind)}.{obj.Name}", Describe(a.Synonym, a.Comment, TypesText(a)), CandidateKind.Field);
            foreach (var ts in obj.TabularSections)
                yield return (ts.Name, "табличная часть", $"Табличная часть {KindTitle(obj.Kind)}.{obj.Name}",
                    Describe(ts.Synonym, "", "Колонки: " + string.Join(", ", ts.Attributes.Select(a => a.Name))), CandidateKind.Field);
        }
    }

    // ------------------------------------------------------------------ types

    public TypeDef? Type(string name) => _cache.GetOrAdd(name, n =>
    {
        try { return Build(n); }
        catch (Exception ex) { Log.Debug($"metadata type {n}: {ex.Message}"); return null; }
    });

    private TypeDef? Build(string name)
    {
        // collections: СправочникиМенеджер -> one member per catalog
        foreach (var k in Kinds)
            if (name.Equals(k.Collection, StringComparison.OrdinalIgnoreCase))
            {
                var def = new TypeDef { Name = k.Collection, Description = $"Менеджеры: {k.Title}" };
                if (Config.Objects.TryGetValue(k.Kind, out var objs))
                    foreach (var o in objs.Values)
                        Prop(def, o.Name, k.Manager + "." + o.Name, Describe(o.Synonym, o.Comment, ""));
                return def;
            }

        if (name.StartsWith("ОбщийМодуль.", StringComparison.OrdinalIgnoreCase))
        {
            var cm = Config.Find(MdKind.CommonModule, name[12..]);
            if (cm == null) return null;
            var def = new TypeDef { Name = name, Description = Describe(cm.Synonym, cm.Comment, "Общий модуль" + CommonFlags(cm)) };
            AddExports(def, cm.ExportMethods);
            return def;
        }

        int colon = name.IndexOf(':');
        if (colon > 0) return BuildSpecial(name[..colon], name[(colon + 1)..]);
        if (name.Equals("ДанныеФормыКоллекция", StringComparison.OrdinalIgnoreCase)) return FormCollection(name, "ДанныеФормыЭлементКоллекции");

        // Prefix.Object[.Sub]
        var parts = name.Split('.');
        if (parts.Length < 2) return null;
        string prefix = parts[0];
        foreach (var k in Kinds)
        {
            var obj = Config.Find(k.Kind, parts[1]);
            if (obj == null) continue;
            if (prefix == k.Manager && parts.Length == 2) return Manager(k, obj);
            if (prefix == k.Ref && parts.Length == 2) return RefType(k, obj, name, isObject: false);
            if (prefix == k.Obj && parts.Length == 2) return RefType(k, obj, name, isObject: true);
            // registers first: their selections carry dimensions/resources, not reference attributes
            if (parts.Length == 2) { var r = RegisterType(k, obj, prefix, name); if (r != null) return r; }
            if (prefix == k.Selection && parts.Length == 2) return Selection(k, obj, name);
            if (k.TabPrefix != null && parts.Length == 3 && prefix == k.TabPrefix + "ТабличнаяЧасть") return Tabular(k, obj, parts[2], name);
            if (k.TabPrefix != null && parts.Length == 3 && prefix == k.TabPrefix + "ТабличнаяЧастьСтрока") return TabularRow(k, obj, parts[2], name);
        }
        return null;
    }

    private TypeDef? BuildSpecial(string kind, string arg)
    {
        string name = kind + ":" + arg;
        switch (kind)
        {
            case "Движения":
            {
                if (Config.Find(MdKind.Document, arg) is not { } document) return null;
                var def = new TypeDef { Name = name, Description = "Движения документа " + arg };
                foreach (string reference in document.RegisterRecords)
                {
                    var parts = reference.Split('.');
                    if (parts.Length != 2) continue;
                    var register = parts[0] switch
                    {
                        "AccumulationRegister" => Config.Find(MdKind.AccumulationRegister, parts[1]),
                        "InformationRegister" => Config.Find(MdKind.InformationRegister, parts[1]),
                        _ => null
                    };
                    if (register == null) continue;
                    string prefix = register.Kind == MdKind.AccumulationRegister ? "РегистрНакопления" : "РегистрСведений";
                    Prop(def, register.Name, prefix + "НаборЗаписей." + register.Name, "Движения по регистру " + register.Name);
                }
                return def;
            }
            case "ДанныеФормы": // form data of the main attribute: attributes + tabular sections, no object methods
            {
                if (!TypeRegistry.TryGet(arg, out var objDef)) return null;
                var def = new TypeDef { Name = name, Description = "Данные формы (основной реквизит Объект): " + arg };
                foreach (var m in objDef.Members.Values.Where(m => !m.IsMethod && !NotInFormData.Contains(m.Name)))
                {
                    string ret = m.Returns.Contains("ТабличнаяЧасть.") ? "ДанныеФормыКоллекция:" + m.Returns : m.Returns;
                    def.Members[m.Name] = new BuiltinDoc { Name = m.Name, Returns = ret, Description = m.Description, Owner = "Объект" };
                }
                return def;
            }
            case "ДанныеФормыКоллекция": // arg = tabular section type
                return FormCollection(name, "ДанныеФормыЭлементКоллекции:" + arg);
            case "ДанныеФормыЭлементКоллекции": // arg = tabular section type -> its row members
            {
                var row = arg.Replace("ТабличнаяЧасть.", "ТабличнаяЧастьСтрока.");
                if (!TypeRegistry.TryGet(row, out var rowDef)) return null;
                var def = new TypeDef { Name = name, Description = "Строка коллекции данных формы" };
                foreach (var m in rowDef.Members.Values.Where(m => !m.IsMethod)) def.Members[m.Name] = m;
                Method(def, "ПолучитьИдентификатор", "", "Число", "Идентификатор строки в коллекции.");
                return def;
            }
            case "ЭлементыФормы": // arg = form key
            {
                if (!_forms.TryGetValue(arg, out var f)) return null;
                var def = new TypeDef { Name = name, Description = "Элементы формы " + f.form.Name, UnknownMemberType = "ЭлементФормы" };
                foreach (var it in f.form.Items)
                    def.Members[it.Name] = new BuiltinDoc
                    {
                        Name = it.Name, Returns = "ЭлементФормы:" + arg + "|" + it.Name, Owner = "Элементы",
                        Description = $"{ItemKind(it.Kind)}" + (it.DataPath.Length > 0 ? $" · данные: {it.DataPath}" : ""),
                    };
                return def;
            }
            case "ЭлементФормы": // arg = formKey|item: generic form item, but ТекущиеДанные typed by DataPath
            {
                int bar = arg.LastIndexOf('|');
                if (bar < 0 || !_forms.TryGetValue(arg[..bar], out var f) || !BslLibrary.Types.TryGetValue("ЭлементФормы", out var baseDef)) return null;
                var item = f.form.Items.FirstOrDefault(i => i.Name.Equals(arg[(bar + 1)..], StringComparison.OrdinalIgnoreCase));
                var def = new TypeDef { Name = "ЭлементФормы", Description = baseDef.Description };
                foreach (var m in baseDef.Members.Values) def.Members[m.Name] = m;
                if (item != null && TabularOfDataPath(f.obj, f.form, item.DataPath) is { } rowType && def.Members.TryGetValue("ТекущиеДанные", out var cur))
                    def.Members["ТекущиеДанные"] = new BuiltinDoc { Name = cur.Name, Returns = rowType, Description = cur.Description, Owner = cur.Owner };
                return def;
            }
        }
        return null;
    }

    // object properties that do not exist in form data
    private static readonly HashSet<string> NotInFormData = new(StringComparer.OrdinalIgnoreCase) { "ДополнительныеСвойства", "ОбменДанными", "Движения" };

    private string? TabularOfDataPath(MdObject obj, MdForm form, string dataPath)
    {
        var p = dataPath.Split('.');
        if (p.Length == 2 && p[0].Equals("Объект", StringComparison.OrdinalIgnoreCase) && Info(obj.Kind)?.TabPrefix is { } tp
            && obj.TabularSections.Any(t => t.Name.Equals(p[1], StringComparison.OrdinalIgnoreCase)))
            return $"ДанныеФормыЭлементКоллекции:{tp}ТабличнаяЧасть.{obj.Name}.{p[1]}";
        return null;
    }

    private TypeDef Manager(KindInfo k, MdObject o)
    {
        var def = new TypeDef { Name = k.Manager + "." + o.Name, Description = Describe(o.Synonym, o.Comment, $"Менеджер: {k.Title}.{o.Name}") };
        string? r = k.Ref != null ? k.Ref + "." + o.Name : null, ob = k.Obj != null ? k.Obj + "." + o.Name : null;
        string? sel = k.Selection != null ? k.Selection + "." + o.Name : null;
        const string form = "ФормаКлиентскогоПриложения";
        switch (k.Kind)
        {
            case MdKind.Catalog:
                Method(def, "НайтиПоКоду", "Код, [ПоискПоПолномуКоду], [Родитель], [Владелец]", r!, "Находит элемент по коду. Если не найден — пустая ссылка.");
                Method(def, "НайтиПоНаименованию", "Наименование, [ТочноеСоответствие], [Родитель], [Владелец]", r!, "Находит элемент по наименованию. Если не найден — пустая ссылка.");
                Method(def, "НайтиПоРеквизиту", "ИмяРеквизита, ЗначениеРеквизита, [Родитель], [Владелец]", r!, "Находит первый элемент с указанным значением реквизита.");
                Method(def, "СоздатьЭлемент", "", ob!, "Создаёт новый элемент справочника (объект, ещё не записан).");
                Method(def, "СоздатьГруппу", "", ob!, "Создаёт новую группу справочника.");
                Method(def, "Выбрать", "[Родитель], [Владелец], [Отбор], [Порядок]", sel!, "Выборка элементов справочника.");
                break;
            case MdKind.Document:
                Method(def, "НайтиПоНомеру", "Номер, [ДатаИнтервала]", r!, "Находит документ по номеру. Если не найден — пустая ссылка.");
                Method(def, "НайтиПоРеквизиту", "ИмяРеквизита, ЗначениеРеквизита", r!, "Находит первый документ с указанным значением реквизита.");
                Method(def, "СоздатьДокумент", "", ob!, "Создаёт новый документ (объект, ещё не записан).");
                Method(def, "Выбрать", "[ДатаНачала], [ДатаОкончания], [Отбор], [Порядок]", sel!, "Выборка документов.");
                break;
            case MdKind.ChartOfCharacteristicTypes:
            case MdKind.ChartOfAccounts:
            case MdKind.ExchangePlan:
                if (k.Kind != MdKind.ExchangePlan)
                    foreach (var v in o.EnumValues) Prop(def, v, r!, "Предопределённый элемент.");
                Method(def, "НайтиПоКоду", "Код", r!, "Находит элемент по коду.");
                Method(def, "НайтиПоНаименованию", "Наименование, [ТочноеСоответствие]", r!, "Находит элемент по наименованию.");
                Method(def, "Выбрать", k.Kind == MdKind.ExchangePlan ? "[Отбор], [Порядок]" : "[Родитель], [Отбор], [Порядок]", sel!, "Выборка элементов.");
                if (k.Kind == MdKind.ChartOfCharacteristicTypes) Method(def, "СоздатьЭлемент", "", ob!, "Создаёт новый вид характеристики.");
                if (k.Kind == MdKind.ChartOfAccounts) Method(def, "СоздатьСчет", "", ob!, "Создаёт новый счёт.");
                if (k.Kind == MdKind.ExchangePlan) { Method(def, "СоздатьУзел", "", ob!, "Создаёт новый узел плана обмена."); Method(def, "ЭтотУзел", "", r!, "Ссылка на узел этой информационной базы."); }
                break;
            case MdKind.BusinessProcess:
            case MdKind.Task:
                Method(def, "НайтиПоНомеру", "Номер, [ДатаИнтервала]", r!, "Находит объект по номеру.");
                Method(def, k.Kind == MdKind.Task ? "СоздатьЗадачу" : "СоздатьБизнесПроцесс", "", ob!, "Создаёт новый объект.");
                Method(def, "Выбрать", "[ДатаНачала], [ДатаОкончания], [Отбор], [Порядок]", sel!, "Выборка объектов.");
                break;
            case MdKind.Enum:
                foreach (var v in o.EnumValues) Prop(def, v, r!, $"Значение перечисления {o.Name}.");
                Method(def, "ПустаяСсылка", "", r!, "Пустое значение перечисления.");
                break;
            case MdKind.Constant:
                Method(def, "Получить", "", o.Attributes.FirstOrDefault()?.Types.FirstOrDefault() ?? "", "Читает значение константы.");
                Method(def, "Установить", "Значение", "", "Записывает значение константы.");
                break;
            case MdKind.InformationRegister:
            {
                bool periodic = IsPeriodic(o);
                Method(def, "СоздатьНаборЗаписей", "", "РегистрСведенийНаборЗаписей." + o.Name, "Создаёт набор записей регистра.");
                if (!o.RecorderSubordinate) // records of a subordinate register are written only by sets
                    Method(def, "СоздатьМенеджерЗаписи", "", "РегистрСведенийМенеджерЗаписи." + o.Name, "Создаёт менеджер одной записи регистра.");
                if (periodic)
                {
                    Method(def, "Выбрать", "[НачалоИнтервала], [КонецИнтервала], [Отбор], [Порядок]", "РегистрСведенийВыборка." + o.Name, "Выборка записей регистра.");
                    Method(def, "ПолучитьПоследнее", "[Период], [Отбор]", "Структура", "Значения ресурсов последней записи на дату (структура).");
                    Method(def, "ПолучитьПервое", "[Период], [Отбор]", "Структура", "Значения ресурсов первой записи после даты (структура).");
                    Method(def, "СрезПоследних", "[Период], [Отбор]", "ТаблицаЗначений", "Срез последних записей на дату.");
                    Method(def, "СрезПервых", "[Период], [Отбор]", "ТаблицаЗначений", "Срез первых записей после даты.");
                }
                else
                {
                    Method(def, "Выбрать", "[Отбор], [Порядок]", "РегистрСведенийВыборка." + o.Name, "Выборка записей регистра.");
                    Method(def, "Получить", "[Отбор]", "Структура", "Значения ресурсов записи по отбору (структура).");
                }
                break;
            }
            case MdKind.AccumulationRegister:
                Method(def, "СоздатьНаборЗаписей", "", "РегистрНакопленияНаборЗаписей." + o.Name, "Создаёт набор записей регистра.");
                Method(def, "Выбрать", "[НачалоИнтервала], [КонецИнтервала], [Отбор], [Порядок]", "РегистрНакопленияВыборка." + o.Name, "Выборка записей регистра.");
                if (!IsTurnovers(o)) Method(def, "Остатки", "[Период], [Отбор], [Измерения], [Ресурсы]", "ТаблицаЗначений", "Остатки на дату.");
                Method(def, "Обороты", "[НачалоПериода], [КонецПериода], [Отбор], [Измерения], [Ресурсы]", "ТаблицаЗначений", "Обороты за период.");
                break;
            case MdKind.DataProcessor:
            case MdKind.Report:
                Method(def, "Создать", "", ob!, "Создаёт объект " + (k.Kind == MdKind.Report ? "отчёта." : "обработки."));
                break;
        }
        if (r != null && k.Kind != MdKind.Enum)
        {
            Method(def, "ПустаяСсылка", "", r, "Пустая ссылка этого типа.");
            Method(def, "ПолучитьСсылку", "[УникальныйИдентификатор]", r, "Ссылка по уникальному идентификатору (без обращения к базе).");
        }
        if (k.Kind is not (MdKind.Constant or MdKind.Enum))
            Method(def, "ПолучитьФорму", "ИмяФормы, [Параметры], [Владелец], [Уникальность], [Окно], [НавигационнаяСсылка]", form, "Получает форму объекта метаданных.");
        AddExports(def, o.ExportMethods);
        return def;
    }

    private TypeDef RefType(KindInfo k, MdObject o, string name, bool isObject)
    {
        var def = new TypeDef { Name = name, Description = Describe(o.Synonym, o.Comment, (isObject ? "Объект: " : "Ссылка: ") + $"{k.Title}.{o.Name}") };
        string r = k.Ref != null ? k.Ref + "." + o.Name : name, ob = k.Obj + "." + o.Name;
        if (k.Ref != null && k.Kind != MdKind.Enum) Prop(def, "Ссылка", r, "Ссылка на объект.");
        switch (k.Kind)
        {
            case MdKind.Catalog:
            case MdKind.ChartOfCharacteristicTypes:
            case MdKind.ChartOfAccounts:
            case MdKind.ExchangePlan:
                Prop(def, "Код", "", "Код."); Prop(def, "Наименование", "Строка", "Наименование.");
                Prop(def, "ПометкаУдаления", "Булево", "Помечен на удаление.");
                if (k.Kind != MdKind.ExchangePlan) Prop(def, "Предопределенный", "Булево", "Предопределённый элемент.");
                if (k.Kind == MdKind.ChartOfCharacteristicTypes) Prop(def, "ТипЗначения", "ОписаниеТипов", "Тип значения характеристики.");
                if (k.Kind == MdKind.ExchangePlan) { Prop(def, "НомерОтправленного", "Число", "Номер отправленного сообщения."); Prop(def, "НомерПринятого", "Число", "Номер принятого сообщения."); }
                break;
            case MdKind.Document:
                Prop(def, "Номер", "", "Номер документа."); Prop(def, "Дата", "Дата", "Дата документа.");
                Prop(def, "Проведен", "Булево", "Документ проведён."); Prop(def, "ПометкаУдаления", "Булево", "Помечен на удаление.");
                break;
            case MdKind.BusinessProcess:
            case MdKind.Task:
                Prop(def, "Номер", "", "Номер."); Prop(def, "Дата", "Дата", "Дата.");
                Prop(def, "ПометкаУдаления", "Булево", "Помечен на удаление.");
                if (k.Kind == MdKind.Task) { Prop(def, "Наименование", "Строка", "Наименование."); Prop(def, "Выполнена", "Булево", "Задача выполнена."); }
                else { Prop(def, "Стартован", "Булево", "Бизнес-процесс стартован."); Prop(def, "Завершен", "Булево", "Бизнес-процесс завершён."); }
                break;
        }
        foreach (var a in AllAttributes(o)) Prop(def, a.Name, a.Types.FirstOrDefault() ?? "", Describe(a.Synonym, a.Comment, TypesText(a)));
        if (k.TabPrefix != null)
            foreach (var ts in o.TabularSections)
                Prop(def, ts.Name, $"{k.TabPrefix}ТабличнаяЧасть.{o.Name}.{ts.Name}", Describe(ts.Synonym, "", "Табличная часть: " + string.Join(", ", ts.Attributes.Select(a => a.Name))));

        if (!isObject)
        {
            if (k.Obj != null) Method(def, "ПолучитьОбъект", "", ob, "Читает объект из базы для изменения.");
            Method(def, "Пустая", "", "Булево", "Истина, если ссылка пустая.");
            if (k.Kind != MdKind.Enum)
                Method(def, "УникальныйИдентификатор", "", "УникальныйИдентификатор", "Уникальный идентификатор ссылки.");
        }
        else
        {
            if (k.Ref != null)
            {
                if (k.Kind == MdKind.Document)
                {
                    Method(def, "Записать", "[РежимЗаписи], [РежимПроведения]", "", "Записывает документ; РежимЗаписиДокумента.Проведение — провести.");
                    Method(def, "УстановитьНовыйНомер", "[Префикс]", "", "Присваивает документу новый номер.");
                    Method(def, "УстановитьВремя", "[РежимУстановкиВремени]", "", "Устанавливает время документа.");
                    Prop(def, "Движения", "Движения:" + o.Name, "Наборы записей регистров, по которым документ делает движения.");
                }
                else Method(def, "Записать", "", "", "Записывает объект в базу.");
                Method(def, "Удалить", "", "", "Непосредственно удаляет объект из базы.");
                Method(def, "УстановитьПометкуУдаления", "ПометкаУдаления", "", "Устанавливает или снимает пометку удаления.");
                Method(def, "Прочитать", "", "", "Перечитывает объект из базы.");
                Method(def, "Скопировать", "", ob, "Создаёт копию объекта (не записанную).");
                Method(def, "ЭтоНовый", "", "Булево", "Истина, если объект ещё не записан.");
                Method(def, "Заблокировать", "", "", "Блокирует объект от изменения другими сеансами.");
                Method(def, "Модифицированность", "", "Булево", "Изменён ли объект после чтения/записи.");
                Prop(def, "ОбменДанными", "", "Параметры обмена данными (ОбменДанными.Загрузка — запись без проверок).");
            }
            Method(def, "ПроверитьЗаполнение", "", "Булево", "Проверяет заполнение реквизитов (проверка заполнения).");
            if (k.Ref != null) // data processors and reports have neither
            {
                Method(def, "Заполнить", "ДанныеЗаполнения", "", "Вызывает обработку заполнения объекта.");
                Prop(def, "ДополнительныеСвойства", "Структура", "Произвольные данные, передаваемые между обработчиками событий.");
            }
        }
        Method(def, "Метаданные", "", "ОбъектМетаданных", "Объект метаданных.");
        return def;
    }

    private TypeDef Selection(KindInfo k, MdObject o, string name)
    {
        var def = new TypeDef { Name = name, Description = $"Выборка: {k.Title}.{o.Name}" };
        if (k.Ref != null && RefType(k, o, k.Ref + "." + o.Name, false) is { } rd)
            foreach (var m in rd.Members.Values.Where(m => !m.IsMethod)) def.Members[m.Name] = m;
        else foreach (var a in AllAttributes(o)) Prop(def, a.Name, a.Types.FirstOrDefault() ?? "", Describe(a.Synonym, a.Comment, TypesText(a)));
        Method(def, "Следующий", "", "Булево", "Переходит к следующей записи; Ложь, если записей больше нет.");
        if (k.Obj != null) Method(def, "ПолучитьОбъект", "", k.Obj + "." + o.Name, "Объект текущей записи выборки.");
        return def;
    }

    private TypeDef? Tabular(KindInfo k, MdObject o, string ts, string name)
    {
        var t = o.TabularSections.FirstOrDefault(x => x.Name.Equals(ts, StringComparison.OrdinalIgnoreCase));
        if (t == null) return null;
        string row = $"{k.TabPrefix}ТабличнаяЧастьСтрока.{o.Name}.{t.Name}";
        var def = new TypeDef { Name = name, ElementType = row, Description = Describe(t.Synonym, "", $"Табличная часть {o.Name}.{t.Name}") };
        Method(def, "Добавить", "", row, "Добавляет строку в конец.");
        Method(def, "Вставить", "Индекс", row, "Вставляет строку в позицию.");
        Method(def, "Количество", "", "Число", "Количество строк.");
        Method(def, "Очистить", "", "", "Удаляет все строки.");
        Method(def, "Удалить", "Строка", "", "Удаляет строку (по строке или индексу).");
        Method(def, "Найти", "Значение, [Колонки]", row, "Первая строка с указанным значением; Неопределено, если нет.");
        Method(def, "НайтиСтроки", "ПараметрыОтбора", "Массив", "Массив строк по отбору (структура «колонка — значение»).");
        Method(def, "Итог", "ИмяКолонки", "Число", "Сумма значений колонки.");
        Method(def, "Выгрузить", "[Строки], [Колонки]", "ТаблицаЗначений", "Выгружает строки в таблицу значений.");
        Method(def, "Загрузить", "Таблица", "", "Загружает строки из таблицы значений.");
        Method(def, "ВыгрузитьКолонку", "Колонка", "Массив", "Значения колонки массивом.");
        Method(def, "ЗагрузитьКолонку", "Массив, Колонка", "", "Загружает значения колонки из массива.");
        Method(def, "Получить", "Индекс", row, "Строка по индексу.");
        Method(def, "Индекс", "Строка", "Число", "Индекс строки.");
        Method(def, "Сортировать", "Колонки", "", "Сортирует строки: \"Колонка1 Убыв, Колонка2\".");
        Method(def, "Свернуть", "КолонкиГруппировок, [КолонкиСуммирования]", "", "Сворачивает строки по колонкам группировки.");
        Method(def, "Сдвинуть", "Строка, Смещение", "", "Сдвигает строку на смещение.");
        return def;
    }

    private TypeDef? TabularRow(KindInfo k, MdObject o, string ts, string name)
    {
        var t = o.TabularSections.FirstOrDefault(x => x.Name.Equals(ts, StringComparison.OrdinalIgnoreCase));
        if (t == null) return null;
        var def = new TypeDef { Name = name, Description = $"Строка табличной части {o.Name}.{t.Name}" };
        Prop(def, "НомерСтроки", "Число", "Номер строки (с 1).");
        foreach (var a in t.Attributes) Prop(def, a.Name, a.Types.FirstOrDefault() ?? "", Describe(a.Synonym, a.Comment, TypesText(a)));
        return def;
    }

    private TypeDef? RegisterType(KindInfo k, MdObject o, string prefix, string name)
    {
        bool info = k.Kind == MdKind.InformationRegister, accum = k.Kind == MdKind.AccumulationRegister;
        if (!info && !accum) return null;
        string reg = info ? "РегистрСведений" : "РегистрНакопления";
        string rec = reg + "Запись." + o.Name;

        void Fields(TypeDef d)
        {
            if (info && IsPeriodic(o) || accum) Prop(d, "Период", "Дата", "Период записи.");
            if (accum || o.RecorderSubordinate)
            {
                Prop(d, "Регистратор", "", "Документ-регистратор."); Prop(d, "НомерСтроки", "Число", "Номер строки.");
                Prop(d, "Активность", "Булево", "Запись активна.");
            }
            if (accum && !IsTurnovers(o)) Prop(d, "ВидДвижения", "ВидДвиженияНакопления", "Приход или расход.");
            foreach (var a in o.Dimensions) Prop(d, a.Name, a.Types.FirstOrDefault() ?? "", Describe(a.Synonym, a.Comment, "Измерение"));
            foreach (var a in o.Resources) Prop(d, a.Name, a.Types.FirstOrDefault() ?? "", Describe(a.Synonym, a.Comment, "Ресурс"));
            foreach (var a in o.Attributes) Prop(d, a.Name, a.Types.FirstOrDefault() ?? "", Describe(a.Synonym, a.Comment, "Реквизит"));
        }

        if (prefix == reg + "Запись" || prefix == reg + "Выборка")
        {
            var d = new TypeDef { Name = name, Description = (prefix.EndsWith("Выборка") ? "Выборка" : "Запись") + $" регистра {o.Name}" };
            Fields(d);
            if (prefix.EndsWith("Выборка")) Method(d, "Следующий", "", "Булево", "Переходит к следующей записи; Ложь, если записей больше нет.");
            return d;
        }
        if (info && prefix == "РегистрСведенийМенеджерЗаписи")
        {
            var d = new TypeDef { Name = name, Description = $"Менеджер записи регистра сведений {o.Name}" };
            Fields(d);
            Method(d, "Записать", "[Замещать]", "", "Записывает запись в базу.");
            Method(d, "Прочитать", "", "", "Читает запись по заполненным ключевым полям.");
            Method(d, "Удалить", "", "", "Удаляет запись из базы.");
            Method(d, "Выбран", "", "Булево", "Прочитана ли запись.");
            return d;
        }
        if (prefix == reg + "НаборЗаписей")
        {
            var d = new TypeDef { Name = name, ElementType = rec, Description = $"Набор записей регистра {o.Name}" };
            Prop(d, "Отбор", "", "Отбор набора по измерениям (и регистратору): Набор.Отбор.Измерение.Установить(Значение).");
            Method(d, "Добавить", "", rec, "Добавляет запись в набор.");
            if (accum && !IsTurnovers(o))
            {
                Method(d, "ДобавитьПриход", "", rec, "Добавляет запись с видом движения Приход.");
                Method(d, "ДобавитьРасход", "", rec, "Добавляет запись с видом движения Расход.");
            }
            Method(d, "Записать", "[Замещать]", "", "Записывает набор в базу.");
            Method(d, "Прочитать", "", "", "Читает записи по отбору.");
            Method(d, "Количество", "", "Число", "Количество записей.");
            Method(d, "Очистить", "", "", "Удаляет все записи из набора.");
            Method(d, "Выгрузить", "", "ТаблицаЗначений", "Записи набора таблицей значений.");
            Method(d, "Загрузить", "Таблица", "", "Загружает записи из таблицы значений.");
            Prop(d, "ДополнительныеСвойства", "Структура", "Произвольные данные для обработчиков событий.");
            Prop(d, "ОбменДанными", "", "Параметры обмена данными.");
            return d;
        }
        return null;
    }

    private static TypeDef FormCollection(string name, string element)
    {
        var def = new TypeDef { Name = name, ElementType = element, Description = "Коллекция данных формы (табличная часть / таблица на форме)." };
        Method(def, "Добавить", "", element, "Добавляет строку.");
        Method(def, "Вставить", "Индекс", element, "Вставляет строку в позицию.");
        Method(def, "Количество", "", "Число", "Количество строк.");
        Method(def, "Очистить", "", "", "Удаляет все строки.");
        Method(def, "Удалить", "Строка", "", "Удаляет строку (по строке или индексу).");
        Method(def, "НайтиСтроки", "ПараметрыОтбора", "Массив", "Массив строк по отбору.");
        Method(def, "НайтиПоИдентификатору", "Идентификатор", element, "Строка по идентификатору (ТекущаяСтрока таблицы формы).");
        Method(def, "Получить", "Индекс", element, "Строка по индексу.");
        Method(def, "Индекс", "Строка", "Число", "Индекс строки.");
        Method(def, "Сдвинуть", "Строка, Смещение", "", "Сдвигает строку.");
        Method(def, "Выгрузить", "[Строки], [Колонки]", "ТаблицаЗначений", "Выгружает строки в таблицу значений.");
        Method(def, "Загрузить", "Таблица", "", "Загружает строки из таблицы значений.");
        return def;
    }

    private HashSet<string>? _commonAttrs;

    /// <summary>Common attributes (CommonAttributes/*.xml): present in many tables, not listed per object.</summary>
    public HashSet<string> CommonAttributeNames => _commonAttrs ??= LoadCommonAttributes();

    private HashSet<string> LoadCommonAttributes()
    {
        var res = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string dir = System.IO.Path.Combine(Config.Root, "CommonAttributes");
            if (System.IO.Directory.Exists(dir))
                foreach (var f in System.IO.Directory.GetFiles(dir, "*.xml")) res.Add(System.IO.Path.GetFileNameWithoutExtension(f));
        }
        catch (Exception ex) { Log.Debug("common attributes: " + ex.Message); }
        return res;
    }

    /// <summary>Export methods of global common modules: callable without the module name.</summary>
    public IEnumerable<string> GlobalModuleMethods() =>
        Config.Objects.TryGetValue(MdKind.CommonModule, out var cms)
            ? cms.Values.Where(c => c.Global).SelectMany(c => c.ExportMethods.Select(e => e.Name))
            : Enumerable.Empty<string>();

    private static readonly System.Text.RegularExpressions.Regex HeaderRx = new(
        @"^\s*(?:(?:Асинх|Async)\s+)?(?:Процедура|Функция|Procedure|Function)\s+(?<n>[\p{L}_][\p{L}\p{Nd}_]*)\s*\(",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly System.Text.RegularExpressions.Regex EndRx = new(
        @"^\s*(?:КонецПроцедуры|КонецФункции|EndProcedure|EndFunction)(?![\p{L}\p{Nd}_])",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// Source of a method of another module, for a peek: "ОбщийМодуль.Метод" (chain = [module]) or
    /// "Справочники.Номенклатура.Метод" (chain = [collection, object], manager module). Null if not in the dump.
    /// </summary>
    internal MdObject? ObjectByType(string? type)
    {
        if (type?.Split('.') is not [var prefix, var name]) return null;
        var kind = Kinds.FirstOrDefault(k => k.Manager == prefix || k.Ref == prefix || k.Obj == prefix);
        return kind != null ? Config.Find(kind.Kind, name) : null;
    }

    internal ModuleOwner? ResolveModule(IReadOnlyList<string> chain)
    {
        if (chain.Count == 1 && Config.Find(MdKind.CommonModule, chain[0]) is { } cm)
            return new ModuleOwner(cm, null, "Common");
        else if (chain.Count == 2)
        {
            var k = Kinds.FirstOrDefault(x => (x.Collection[..^"Менеджер".Length]).Equals(chain[0], StringComparison.OrdinalIgnoreCase));
            if (k != null && Config.Find(k.Kind, chain[1]) is { } obj) return new ModuleOwner(obj, null, "Manager");
        }
        return null;
    }

    private readonly ConcurrentDictionary<MdObject, Dictionary<string, MethodInfo>> _signatures = new();

    internal MethodInfo? ExportSignature(MdObject module, string name) =>
        _signatures.GetOrAdd(module, BuildSignatures).GetValueOrDefault(name);

    internal MethodInfo? ResolveExport(ModuleModel model, MethodInfo caller, BslSyntax.Node member)
    {
        string[] names = member.Children switch
        {
            [{ Kind: BslSyntax.Kind.Name } module] => [module.Text],
            [{ Kind: BslSyntax.Kind.Member, Children: [{ Kind: BslSyntax.Kind.Name } group] } obj] => [group.Text, obj.Text],
            _ => []
        };
        if (names.Length == 0 || model.FindVar(names[0], caller) != null ||
            ResolveModule(names)?.Object is not { } target) return null;
        return _signatures.GetOrAdd(target, BuildSignatures).GetValueOrDefault(member.Text);
    }

    private static Dictionary<string, MethodInfo> BuildSignatures(MdObject target)
    {
        var result = new Dictionary<string, MethodInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in target.ExportMethods.GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
        {
            // Multiple variants under conditional compilation cannot be selected reliably from a dump.
            if (group.Count() != 1) continue;
            var source = group.First();
            var method = new MethodInfo { Name = target.Name + "." + source.Name, IsFunction = source.IsFunction,
                Async = source.Async, Export = true, ParamsText = source.ParamsText,
                DocComment = source.DocComment, StartLine = source.Line - 1 };
            bool valid = true;
            foreach (var part in ModuleModel.SplitTopLevel(source.ParamsText))
            {
                if (source.ParamsText.Length == 0) break;
                string text = part.Trim();
                int eq = text.IndexOf('=');
                string name = (eq < 0 ? text : text[..eq]).Trim();
                bool byVal = name.StartsWith("Знач ", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Val ", StringComparison.OrdinalIgnoreCase);
                if (byVal)
                    name = name[(name.IndexOf(' ') + 1)..].Trim();
                if (name.Length == 0 || !name.All(CodeContext.IsIdentChar) || eq == text.Length - 1) { valid = false; break; }
                method.Params.Add(new VarInfo { Name = name, Kind = VarKind.Param, Method = method, ByVal = byVal,
                    Default = eq < 0 ? null : text[(eq + 1)..].Trim() });
            }
            if (valid) result[source.Name] = method;
        }
        return result;
    }

    public (string title, string location, string code)? MethodSource(IReadOnlyList<string> chain, string method)
    {
        var owner = ResolveModule(chain);
        if (owner?.Object is not { } o || owner.SourcePath is not { } path || !System.IO.File.Exists(path)) return null;
        string title = owner.Kind == "Common" ? $"ОбщийМодуль.{o.Name}" : $"{KindTitle(o.Kind)}.{o.Name} (модуль менеджера)";
        string[] lines;
        try { lines = System.IO.File.ReadAllLines(path); }
        catch (Exception ex) { Log.Debug("peek: " + ex.Message); return null; }
        int h = Array.FindIndex(lines, l => HeaderRx.Match(l) is { Success: true } m && m.Groups["n"].Value.Equals(method, StringComparison.OrdinalIgnoreCase));
        if (h < 0) return null;
        int start = h;
        while (start > 0 && lines[start - 1].TrimStart() is var t && (t.StartsWith("//") || t.StartsWith('&'))) start--;
        int end = h;
        while (end < lines.Length - 1 && !EndRx.IsMatch(lines[end])) end++;
        const int Max = 60;
        var body = lines[start..(Math.Min(end, start + Max - 1) + 1)].Select(l => l.Replace("\t", "    "));
        string code = string.Join("\n", body) + (end - start + 1 > Max ? $"\n… ещё {end - start + 1 - Max} строк" : "");
        return (title + "." + lines[h][(HeaderRx.Match(lines[h]).Groups["n"].Index)..].Split('(')[0], $"{System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(path)) ?? "")} · строка {h + 1}", code);
    }

    // ------------------------------------------------------------------ query language

    /// <summary>Object names for a query table class (Справочник -> Номенклатура, ...).</summary>
    public IEnumerable<(string name, string synonym)> QueryTables(string cls)
    {
        var k = Kinds.FirstOrDefault(x => x.QueryTable != null && x.QueryTable.Equals(cls, StringComparison.OrdinalIgnoreCase));
        if (k == null || !Config.Objects.TryGetValue(k.Kind, out var objs)) yield break;
        foreach (var o in objs.Values) yield return (o.Name, o.Synonym);
    }

    /// <summary>Names allowed after Класс.Объект. : tabular sections, virtual tables of registers.</summary>
    public IEnumerable<(string name, string desc)> QuerySubTables(string cls, string obj)
    {
        var k = Kinds.FirstOrDefault(x => x.QueryTable != null && x.QueryTable.Equals(cls, StringComparison.OrdinalIgnoreCase));
        var o = k != null ? Config.Find(k.Kind, obj) : null;
        if (o == null) yield break;
        foreach (var ts in o.TabularSections) yield return (ts.Name, "табличная часть");
        if (k!.Kind == MdKind.InformationRegister && IsPeriodic(o))
        {
            yield return ("СрезПоследних", "виртуальная таблица: срез последних на дату");
            yield return ("СрезПервых", "виртуальная таблица: срез первых после даты");
        }
        if (k.Kind == MdKind.AccumulationRegister)
        {
            if (!IsTurnovers(o)) { yield return ("Остатки", "виртуальная таблица остатков"); yield return ("ОстаткиИОбороты", "виртуальная таблица остатков и оборотов"); }
            yield return ("Обороты", "виртуальная таблица оборотов");
        }
    }

    internal static List<(string name, string type, string desc)> StandardQueryFields(string path)
    {
        var res = new List<(string, string, string)>();
        var p = path.Split('.');
        if (p.Length != 2 || p[1].Length == 0) return res;
        var k = Kinds.FirstOrDefault(x => string.Equals(x.QueryTable, p[0], StringComparison.OrdinalIgnoreCase));
        if (k?.Kind is MdKind.Catalog or MdKind.Document)
            AddStandardFields(res, k, k.Ref + "." + p[1]);
        return res;
    }

    private static void AddStandardFields(List<(string, string, string)> res, KindInfo k, string? refType)
    {
        if (refType != null) res.Add(("Ссылка", refType, "Ссылка на объект"));
        switch (k.Kind)
        {
            case MdKind.Catalog: case MdKind.ChartOfCharacteristicTypes: case MdKind.ChartOfAccounts: case MdKind.ExchangePlan:
                res.Add(("Код", "", "Код")); res.Add(("Наименование", "Строка", "Наименование"));
                res.Add(("ПометкаУдаления", "Булево", "Пометка удаления"));
                if (k.Kind != MdKind.ExchangePlan) res.Add(("Предопределенный", "Булево", "Предопределённый"));
                break;
            case MdKind.Document: case MdKind.BusinessProcess: case MdKind.Task:
                res.Add(("Номер", "", "Номер")); res.Add(("Дата", "Дата", "Дата")); res.Add(("ПометкаУдаления", "Булево", "Пометка удаления"));
                if (k.Kind == MdKind.Document) res.Add(("Проведен", "Булево", "Проведён"));
                break;
        }
    }

    /// <summary>Fields of a query source "Справочник.Номенклатура[.ТЧ|.ВиртТаблица]" with their 1C types.</summary>
    public List<(string name, string type, string desc)> QueryFields(string path)
    {
        var res = new List<(string, string, string)>();
        var p = path.Split('.');
        if (p.Length < 2) return res;
        var k = Kinds.FirstOrDefault(x => x.QueryTable != null && x.QueryTable.Equals(p[0], StringComparison.OrdinalIgnoreCase));
        var o = k != null ? Config.Find(k.Kind, p[1]) : null;
        if (o == null || k!.Kind == MdKind.AccountingRegister) return res; // accounting registers: fields depend on the chart of accounts
        void A(MdAttribute a, string kind) => res.Add((a.Name, a.Types.FirstOrDefault() ?? "", Describe(a.Synonym, a.Comment, kind)));
        string? refType = k!.Ref != null ? k.Ref + "." + o.Name : null;

        if (p.Length == 2)
        {
            AddStandardFields(res, k, refType);
            switch (k.Kind)
            {
                case MdKind.Enum:
                    res.Add(("Порядок", "Число", "Порядок значения"));
                    break;
                case MdKind.Constant:
                    res.Add(("Значение", o.Attributes.FirstOrDefault()?.Types.FirstOrDefault() ?? "", "Значение константы"));
                    break;
                case MdKind.InformationRegister:
                    if (IsPeriodic(o)) res.Add(("Период", "Дата", "Период"));
                    if (o.RecorderSubordinate)
                    {
                        res.Add(("Регистратор", "", "Регистратор")); res.Add(("НомерСтроки", "Число", "Номер строки"));
                        res.Add(("Активность", "Булево", "Активность"));
                    }
                    break;
                case MdKind.AccumulationRegister:
                    res.Add(("Период", "Дата", "Период")); res.Add(("Регистратор", "", "Регистратор"));
                    res.Add(("НомерСтроки", "Число", "Номер строки")); res.Add(("Активность", "Булево", "Активность"));
                    if (!IsTurnovers(o)) res.Add(("ВидДвижения", "", "Вид движения"));
                    break;
            }
            foreach (var a in o.Dimensions) A(a, "Измерение");
            foreach (var a in o.Resources) A(a, "Ресурс");
            if (k.Kind != MdKind.Constant) foreach (var a in AllAttributes(o)) A(a, "Реквизит");
            foreach (var ts in o.TabularSections) res.Add((ts.Name, "", "Табличная часть (вложенная таблица)"));
            return res;
        }

        string sub = p[2];
        var tsec = o.TabularSections.FirstOrDefault(t => t.Name.Equals(sub, StringComparison.OrdinalIgnoreCase));
        if (tsec != null)
        {
            if (refType != null) res.Add(("Ссылка", refType, "Ссылка на владельца"));
            res.Add(("НомерСтроки", "Число", "Номер строки"));
            foreach (var a in tsec.Attributes) A(a, "Реквизит табличной части");
            return res;
        }
        // virtual tables only; any other name (a field without a known type: Регистратор, ВидДвижения...) has no fields
        string v = sub.ToLowerInvariant();
        bool known = k.Kind == MdKind.InformationRegister && IsPeriodic(o) && v is "срезпоследних" or "срезпервых"
                     || k.Kind == MdKind.AccumulationRegister && (v == "обороты" || !IsTurnovers(o) && v is "остатки" or "остаткииобороты");
        if (!known) return res;
        foreach (var a in o.Dimensions) A(a, "Измерение");
        switch (v)
        {
            case "срезпоследних": case "срезпервых":
                res.Add(("Период", "Дата", "Период"));
                foreach (var a in o.Resources) A(a, "Ресурс");
                foreach (var a in o.Attributes) A(a, "Реквизит");
                break;
            case "остатки":
                foreach (var a in o.Resources) res.Add((a.Name + "Остаток", "Число", "Остаток ресурса " + a.Name));
                break;
            case "обороты":
                foreach (var a in o.Resources)
                {
                    if (!IsTurnovers(o)) { res.Add((a.Name + "Приход", "Число", "Приход ресурса " + a.Name)); res.Add((a.Name + "Расход", "Число", "Расход ресурса " + a.Name)); }
                    res.Add((a.Name + "Оборот", "Число", "Оборот ресурса " + a.Name));
                }
                break;
            case "остаткииобороты":
                foreach (var a in o.Resources)
                    foreach (var s in new[] { "НачальныйОстаток", "Приход", "Расход", "Оборот", "КонечныйОстаток" })
                        res.Add((a.Name + s, "Число", $"{s} ресурса {a.Name}"));
                break;
        }
        return res;
    }

    /// <summary>"СправочникСсылка.Номенклатура" -> "Справочник.Номенклатура" (query source for a reference type).</summary>
    public static string? QueryPathOfRef(string type)
    {
        int dot = type.IndexOf('.');
        if (dot < 0) return null;
        var k = Kinds.FirstOrDefault(x => x.Ref == type[..dot] && x.QueryTable != null);
        return k != null ? k.QueryTable + type[dot..] : null;
    }

    // ------------------------------------------------------------------ helpers

    private static KindInfo? Info(MdKind k) => Kinds.FirstOrDefault(x => x.Kind == k);
    private static string FormKey(MdObject o, MdForm f) => $"{o.Kind}.{o.Name}.{f.Name}";
    private static bool IsObjectType(string t) => Kinds.Any(k => k.Obj != null && t.StartsWith(k.Obj + ".", StringComparison.Ordinal));
    private static bool IsPeriodic(MdObject o) => o.Periodicity.Length > 0 && !o.Periodicity.Equals("Nonperiodical", StringComparison.OrdinalIgnoreCase);
    private static bool IsTurnovers(MdObject o) => o.RegisterType.Equals("Turnovers", StringComparison.OrdinalIgnoreCase);
    private static IEnumerable<MdAttribute> AllAttributes(MdObject o) => o.Kind == MdKind.Constant ? Enumerable.Empty<MdAttribute>() : o.Attributes;

    public static string Short(string type)
    {
        int dot = type.IndexOf('.');
        return dot > 0 && type.IndexOf('.', dot + 1) < 0 ? type[(dot + 1)..] : type;
    }

    private static string TypesText(MdAttribute a) => a.Types.Count == 0 ? "" : "Тип: " + string.Join(", ", a.Types);

    private static string CommonFlags(MdObject cm)
    {
        var f = new List<string>();
        if (cm.Global) f.Add("глобальный"); if (cm.Server) f.Add("сервер"); if (cm.Client) f.Add("клиент"); if (cm.ServerCall) f.Add("вызов сервера");
        return f.Count > 0 ? " · " + string.Join(", ", f) : "";
    }

    private static string ItemKind(string xmlTag) => xmlTag switch
    {
        "InputField" => "Поле ввода", "Table" => "Таблица", "Button" => "Кнопка", "UsualGroup" => "Группа", "Pages" => "Страницы",
        "Page" => "Страница", "LabelDecoration" => "Надпись", "PictureDecoration" => "Картинка", "CheckBoxField" => "Флажок",
        "LabelField" => "Поле надписи", "CommandBar" => "Командная панель", "RadioButtonField" => "Переключатель", _ => xmlTag,
    };

    private static string Describe(string synonym, string comment, string extra)
    {
        var parts = new List<string>();
        if (synonym.Length > 0) parts.Add(synonym + ".");
        if (comment.Length > 0) parts.Add(comment);
        if (extra.Length > 0) parts.Add(extra);
        return string.Join(" ", parts);
    }

    private static void Prop(TypeDef d, string name, string returns, string desc) =>
        d.Members[name] = new BuiltinDoc { Name = name, Params = null, Returns = returns, Description = desc, Owner = d.Name };

    private static void Method(TypeDef d, string name, string pars, string returns, string desc) =>
        d.Members[name] = new BuiltinDoc { Name = name, Params = pars, Returns = returns, Description = desc, Owner = d.Name };

    private static void AddExports(TypeDef d, List<MdMethod> methods)
    {
        foreach (var m in methods)
        {
            string desc = ModuleDoc.Description(m.DocComment);
            string? ret = m.IsFunction ? ModuleDoc.Returns(m.DocComment) : null;
            string retType = ret != null && System.Text.RegularExpressions.Regex.Match(ret, @"^[\p{L}_][\p{L}\p{Nd}_.]*") is { Success: true } rm
                && TypeRegistry.Contains(rm.Value) ? rm.Value : "";
            d.Members[m.Name] = new BuiltinDoc
            {
                Name = m.Name, Params = m.ParamsText, Returns = retType, Owner = d.Name,
                Description = (desc.Length > 0 ? desc : (m.IsFunction ? "Экспортная функция." : "Экспортная процедура.")) + (ret != null ? " Возвращает: " + ret : ""),
            };
        }
    }
}
