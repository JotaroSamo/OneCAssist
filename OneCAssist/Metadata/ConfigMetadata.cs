using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace OneCAssist.Metadata;

/// <summary>
/// Configuration metadata loaded from a hierarchical XML dump ("Конфигурация → Выгрузить конфигурацию в файлы").
/// XML is matched by LocalName only, so any format version 2.x works. Missing folders and broken files are skipped.
/// Immutable after <see cref="Load"/>; <see cref="Prepare"/> and <see cref="FindModuleOwner(string)"/> are thread-safe.
/// </summary>
internal sealed class ConfigMetadata
{
    public string Root = "", Name = "";
    internal WorkspaceIndex? Workspace { get; set; }
    // XML is read-only. Retain small documents for one reload, with a bounded source-size budget.
    private readonly ConcurrentDictionary<string, (long ticks, long size, XDocument doc)> _xml = new(StringComparer.OrdinalIgnoreCase);
    private ConfigMetadata? _previous;
    private long _cachedBytes;
    private int _reused;
    internal int ReusedXml => _reused;
    public Dictionary<MdKind, Dictionary<string, MdObject>> Objects { get; } = new();

    private readonly Dictionary<string, List<string>> _definedTypes = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _ownerLock = new();
    private List<ModuleEntry>? _modules;
    private Dictionary<string, List<ModuleEntry>>? _byName; // method name -> modules that define it

    private sealed class ModuleEntry
    {
        public MdObject Obj = null!;
        public MdForm? Form;
        public string Kind = "";
        public HashSet<string> Names = null!;
        public int Length;
    }

    private static readonly (MdKind kind, string folder)[] Folders =
    {
        (MdKind.Catalog, "Catalogs"), (MdKind.Document, "Documents"), (MdKind.Enum, "Enums"),
        (MdKind.Constant, "Constants"), (MdKind.InformationRegister, "InformationRegisters"),
        (MdKind.AccumulationRegister, "AccumulationRegisters"), (MdKind.AccountingRegister, "AccountingRegisters"),
        (MdKind.ChartOfCharacteristicTypes, "ChartsOfCharacteristicTypes"), (MdKind.ChartOfAccounts, "ChartsOfAccounts"),
        (MdKind.ExchangePlan, "ExchangePlans"), (MdKind.BusinessProcess, "BusinessProcesses"), (MdKind.Task, "Tasks"),
        (MdKind.DataProcessor, "DataProcessors"), (MdKind.Report, "Reports"), (MdKind.CommonModule, "CommonModules"),
        (MdKind.DocumentJournal, "DocumentJournals"),
    };

    private ConfigMetadata()
    {
        foreach (MdKind k in Enum.GetValues(typeof(MdKind)))
            Objects[k] = new Dictionary<string, MdObject>(StringComparer.OrdinalIgnoreCase);
    }

    public MdObject? Find(MdKind kind, string name) =>
        Objects.TryGetValue(kind, out var d) && d.TryGetValue(name, out var o) ? o : null;

    public IEnumerable<MdObject> All => Objects.Values.SelectMany(d => d.Values);

    /// <summary>True when the dump was read but contained no objects (wrong folder, unsupported format).</summary>
    public bool IsEmpty => !All.Any();

    // ------------------------------------------------------------------ loading

    /// <summary>Loads the dump at <paramref name="root"/>; null if there is no Configuration.xml.</summary>
    public static ConfigMetadata? Load(string root, ConfigMetadata? previous = null)
    {
        string cfgPath;
        try
        {
            root = Path.GetFullPath(root);
            cfgPath = Path.Combine(root, "Configuration.xml");
            if (!File.Exists(cfgPath)) return null;
        }
        catch (Exception ex)
        {
            Log.Write($"Метаданные: неверный путь «{root}»: {ex.Message}");
            return null;
        }

        var sw = Stopwatch.StartNew();
        var md = new ConfigMetadata { Root = root, _previous = previous };
        var cfg = md.LoadXml(cfgPath);
        if (cfg != null) md.Name = Text(El(El(MainElement(cfg), "Properties"), "Name"));

        md.LoadDefinedTypes(Path.Combine(root, "DefinedTypes"));

        var jobs = new List<(MdKind kind, string xml)>();
        foreach (var (kind, folder) in Folders)
        {
            string dir = Path.Combine(root, folder);
            try
            {
                if (Directory.Exists(dir))
                    foreach (var f in Directory.EnumerateFiles(dir, "*.xml", SearchOption.TopDirectoryOnly)) jobs.Add((kind, f));
            }
            catch (Exception ex) { Log.Debug($"Метаданные: не прочитана папка {dir}: {ex.Message}"); }
        }

        var bag = new ConcurrentBag<MdObject>();
        Parallel.ForEach(jobs, job =>
        {
            try
            {
                var o = md.LoadObject(job.kind, job.xml);
                if (o != null) bag.Add(o);
            }
            catch (Exception ex) { Log.Debug($"Метаданные: пропущен {job.xml}: {ex.Message}"); }
        });

        md._previous = null;
        int forms = 0;
        foreach (var o in bag)
        {
            md.Objects[o.Kind][o.Name] = o;
            forms += o.Forms.Count;
        }
        Log.Write($"Метаданные «{md.Name}»: {bag.Count} объектов, {forms} форм за {sw.ElapsedMilliseconds} мс ({root})");
        return md;
    }

    private void LoadDefinedTypes(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            foreach (var f in Directory.EnumerateFiles(dir, "*.xml"))
            {
                var doc = LoadXml(f);
                if (doc == null) continue;
                var props = El(MainElement(doc), "Properties");
                string name = Text(El(props, "Name"));
                if (name.Length == 0) name = Path.GetFileNameWithoutExtension(f);
                // Defined types never nest other defined types, so no recursive expansion is needed.
                _definedTypes[name] = ParseType(El(props, "Type"));
            }
        }
        catch (Exception ex) { Log.Debug($"Метаданные: определяемые типы не прочитаны: {ex.Message}"); }
    }

    private MdObject? LoadObject(MdKind kind, string xmlPath)
    {
        var doc = LoadXml(xmlPath);
        if (doc == null) return null;
        var main = MainElement(doc);
        if (main == null) return null;
        var props = El(main, "Properties");
        string stem = Path.GetFileNameWithoutExtension(xmlPath);
        var o = new MdObject
        {
            Kind = kind,
            Name = Text(El(props, "Name")) is { Length: > 0 } n ? n : stem,
            Synonym = Synonym(El(props, "Synonym")),
            Comment = Text(El(props, "Comment")),
        };
        string dir = Path.Combine(Path.GetDirectoryName(xmlPath)!, stem);

        var formNames = new List<string>();
        var child = El(main, "ChildObjects");
        if (child != null)
        {
            foreach (var e in child.Elements())
            {
                switch (e.Name.LocalName)
                {
                    case "Attribute":
                    case "AddressingAttribute":
                        o.Attributes.Add(ParseAttribute(e)); break;
                    case "Dimension": o.Dimensions.Add(ParseAttribute(e)); break;
                    case "Resource": o.Resources.Add(ParseAttribute(e)); break;
                    case "TabularSection":
                        var tsProps = El(e, "Properties");
                        var ts = new MdTabular { Name = Text(El(tsProps, "Name")), Synonym = Synonym(El(tsProps, "Synonym")) };
                        foreach (var a in Els(El(e, "ChildObjects"), "Attribute")) ts.Attributes.Add(ParseAttribute(a));
                        if (ts.Name.Length > 0) o.TabularSections.Add(ts);
                        break;
                    case "EnumValue":
                        string v = Text(El(El(e, "Properties"), "Name"));
                        if (v.Length > 0) o.EnumValues.Add(v);
                        break;
                    case "Form":
                        string fn = Text(e);
                        if (fn.Length > 0) formNames.Add(fn);
                        break;
                }
            }
        }

        switch (kind)
        {
            case MdKind.Document:
                foreach (var item in Els(El(props, "RegisterRecords"), "Item"))
                    o.RegisterRecords.Add(Text(item).Trim());
                break;
            case MdKind.Constant:
                // A constant has no attributes; its value type is exposed as the "Значение" pseudo-attribute.
                var types = ParseType(El(props, "Type"));
                if (types.Count > 0) o.Attributes.Add(new MdAttribute { Name = "Значение", Types = types });
                break;
            case MdKind.InformationRegister:
                o.Periodicity = Text(El(props, "InformationRegisterPeriodicity"));
                o.RecorderSubordinate = Text(El(props, "WriteMode")).Equals("RecorderSubordinate", StringComparison.OrdinalIgnoreCase);
                break;
            case MdKind.AccumulationRegister:
                o.RegisterType = Text(El(props, "RegisterType"));
                break;
            case MdKind.CommonModule:
                o.Server = Bool(props, "Server");
                o.Client = Bool(props, "ClientManagedApplication") || Bool(props, "ClientOrdinaryApplication");
                o.OrdinaryClient = Bool(props, "ClientOrdinaryApplication");
                o.ServerCall = Bool(props, "ServerCall");
                o.Global = Bool(props, "Global");
                break;
            case MdKind.ChartOfCharacteristicTypes:
            case MdKind.ChartOfAccounts:
                LoadPredefined(Path.Combine(dir, "Ext", "Predefined.xml"), o.EnumValues);
                break;
        }

        string ext = Path.Combine(dir, "Ext");
        if (kind == MdKind.CommonModule)
            o.ModulePath = Existing(Path.Combine(ext, "Module.bsl"));
        else
        {
            o.ObjectModulePath = Existing(Path.Combine(ext, "ObjectModule.bsl"))
                              ?? Existing(Path.Combine(ext, "RecordSetModule.bsl"))
                              ?? Existing(Path.Combine(ext, "ValueManagerModule.bsl"));
            o.ManagerModulePath = Existing(Path.Combine(ext, "ManagerModule.bsl"));
        }
        string? exportSource = o.ModulePath ?? o.ManagerModulePath;
        if (exportSource != null)
        {
            try { o.ExportMethods = BslScanner.Scan(File.ReadAllText(exportSource), exportOnly: true); }
            catch (Exception ex) { Log.Debug($"Метаданные: не прочитан модуль {exportSource}: {ex.Message}"); }
        }

        LoadForms(o, dir, formNames);
        return o;
    }

    private void LoadForms(MdObject o, string dir, List<string> names)
    {
        string formsDir = Path.Combine(dir, "Forms");
        var all = new List<string>(names);
        try
        {
            if (Directory.Exists(formsDir))
                foreach (var d in Directory.EnumerateDirectories(formsDir))
                {
                    string n = Path.GetFileName(d);
                    if (!all.Contains(n, StringComparer.OrdinalIgnoreCase)) all.Add(n);
                }
        }
        catch (Exception ex) { Log.Debug($"Метаданные: не прочитана папка {formsDir}: {ex.Message}"); }

        foreach (var name in all)
        {
            var form = new MdForm { Name = name };
            string fext = Path.Combine(formsDir, name, "Ext");
            form.ModulePath = Existing(Path.Combine(fext, "Form", "Module.bsl"));
            string formXml = Path.Combine(fext, "Form.xml"); // managed forms only; ordinary forms have Form.bin
            if (File.Exists(formXml))
            {
                var doc = LoadXml(formXml);
                if (doc?.Root != null) ParseForm(doc.Root, form);
            }
            o.Forms.Add(form);
        }
    }

    private void ParseForm(XElement root, MdForm form)
    {
        foreach (var a in Els(El(root, "Attributes"), "Attribute"))
        {
            var attr = new MdAttribute
            {
                Name = (string?)a.Attribute("name") ?? "",
                Synonym = Synonym(El(a, "Title")),
                Types = ParseType(El(a, "Type")),
            };
            if (attr.Name.Length == 0) continue;
            form.Attributes.Add(attr);
            var cols = El(a, "Columns");
            if (cols == null) continue;
            var list = new List<MdAttribute>();
            foreach (var c in Els(cols, "Column"))
            {
                string cn = (string?)c.Attribute("name") ?? "";
                if (cn.Length > 0)
                    list.Add(new MdAttribute { Name = cn, Synonym = Synonym(El(c, "Title")), Types = ParseType(El(c, "Type")) });
            }
            if (list.Count > 0) form.AttributeColumns[attr.Name] = list;
        }

        // Items: every named element whose parent is ChildItems (including buttons inside command bars).
        foreach (var e in root.Descendants())
        {
            if (e.Parent?.Name.LocalName != "ChildItems") continue;
            string n = (string?)e.Attribute("name") ?? "";
            if (n.Length == 0) continue;
            form.Items.Add(new MdFormItem { Name = n, Kind = e.Name.LocalName, DataPath = Text(El(e, "DataPath")) });
        }
    }

    private void LoadPredefined(string path, List<string> into)
    {
        if (!File.Exists(path)) return;
        var doc = LoadXml(path);
        if (doc == null) return;
        foreach (var item in doc.Descendants().Where(x => x.Name.LocalName == "Item"))
        {
            string n = Text(El(item, "Name"));
            if (n.Length > 0 && !into.Contains(n, StringComparer.OrdinalIgnoreCase)) into.Add(n);
        }
    }

    private MdAttribute ParseAttribute(XElement e)
    {
        var props = El(e, "Properties");
        return new MdAttribute
        {
            Name = Text(El(props, "Name")),
            Synonym = Synonym(El(props, "Synonym")),
            Comment = Text(El(props, "Comment")),
            Types = ParseType(El(props, "Type")),
        };
    }

    // ------------------------------------------------------------------ types

    private List<string> ParseType(XElement? type)
    {
        var list = new List<string>();
        if (type == null) return list;
        foreach (var t in type.Elements())
        {
            string ln = t.Name.LocalName;
            if (ln != "Type" && ln != "TypeSet") continue;
            string raw = Text(t);
            if (raw.Length == 0) continue;
            string bare = StripPrefix(raw);
            if (ln == "TypeSet" && bare.StartsWith("DefinedType.", StringComparison.Ordinal))
            {
                if (_definedTypes.TryGetValue(bare.Substring("DefinedType.".Length), out var expanded))
                    foreach (var x in expanded) Add(list, x);
                else Add(list, "ОпределяемыйТип." + bare.Substring("DefinedType.".Length));
                continue;
            }
            Add(list, NormalizeType(raw));
        }
        return list;

        static void Add(List<string> l, string s) { if (!l.Contains(s)) l.Add(s); }
    }

    private static readonly Dictionary<string, string> TypeMap = new(StringComparer.Ordinal)
    {
        ["string"] = "Строка", ["decimal"] = "Число", ["boolean"] = "Булево", ["dateTime"] = "Дата",
        ["base64Binary"] = "ДвоичныеДанные",
        ["ValueStorage"] = "ХранилищеЗначения", ["UUID"] = "УникальныйИдентификатор",
        ["ValueTable"] = "ТаблицаЗначений", ["ValueTree"] = "ДеревоЗначений", ["ValueListType"] = "СписокЗначений",
        ["StandardPeriod"] = "СтандартныйПериод", ["FormattedString"] = "ФорматированнаяСтрока",
        ["DynamicList"] = "ДинамическийСписок", ["AnyRef"] = "ЛюбаяСсылка", ["ConstantsSet"] = "НаборКонстант",
        ["CatalogRef"] = "СправочникСсылка", ["DocumentRef"] = "ДокументСсылка", ["EnumRef"] = "ПеречислениеСсылка",
        ["ChartOfCharacteristicTypesRef"] = "ПланВидовХарактеристикСсылка", ["ChartOfAccountsRef"] = "ПланСчетовСсылка",
        ["ExchangePlanRef"] = "ПланОбменаСсылка", ["BusinessProcessRef"] = "БизнесПроцессСсылка", ["TaskRef"] = "ЗадачаСсылка",
        ["CatalogObject"] = "СправочникОбъект", ["DocumentObject"] = "ДокументОбъект",
        ["DataProcessorObject"] = "ОбработкаОбъект", ["ReportObject"] = "ОтчетОбъект",
        ["ChartOfCharacteristicTypesObject"] = "ПланВидовХарактеристикОбъект", ["ChartOfAccountsObject"] = "ПланСчетовОбъект",
        ["ExchangePlanObject"] = "ПланОбменаОбъект", ["BusinessProcessObject"] = "БизнесПроцессОбъект",
        ["TaskObject"] = "ЗадачаОбъект",
        ["Characteristic"] = "Характеристика",
        ["InformationRegisterRecordManager"] = "РегистрСведенийМенеджерЗаписи",
        ["InformationRegisterRecordSet"] = "РегистрСведенийНаборЗаписей",
        ["AccumulationRegisterRecordSet"] = "РегистрНакопленияНаборЗаписей",
    };

    private static string StripPrefix(string raw)
    {
        int colon = raw.IndexOf(':');
        return colon >= 0 ? raw.Substring(colon + 1) : raw;
    }

    /// <summary>"cfg:CatalogRef.X" → "СправочникСсылка.X", "xs:string" → "Строка"; unknown types lose only the prefix.</summary>
    internal static string NormalizeType(string raw)
    {
        string bare = StripPrefix(raw.Trim());
        int dot = bare.IndexOf('.');
        string head = dot >= 0 ? bare.Substring(0, dot) : bare;
        return TypeMap.TryGetValue(head, out var ru) ? ru + (dot >= 0 ? bare.Substring(dot) : "") : bare;
    }

    // ------------------------------------------------------------------ module owner

    /// <summary>
    /// Builds the module index used by <see cref="FindModuleOwner(string)"/> (reads every .bsl of the dump).
    /// Call it from a background thread right after <see cref="Load"/>; otherwise the first lookup builds it.
    /// </summary>
    public void Prepare()
    {
        try { EnsureModules(); }
        catch (Exception ex) { Log.Debug("Метаданные: индекс модулей не построен: " + ex.Message); }
    }

    /// <summary>
    /// Finds which dump module the given editor text belongs to, by Jaccard similarity of procedure/function name sets.
    /// See <see cref="FindModuleOwner(HashSet{string}, int)"/>.
    /// </summary>
    public (MdObject? obj, MdForm? form, string moduleKind)? FindModuleOwner(string moduleText)
    {
        if (string.IsNullOrEmpty(moduleText)) return null;
        return FindModuleOwner(BslScanner.MethodNames(moduleText), moduleText.Length);
    }

    /// <summary>
    /// Owner by method names: Jaccard ≥ 0.6 with at least two common names (one is enough only for a single-method
    /// module whose method name is unique in the dump). Ties are resolved by the closest text length, but if another
    /// module scores the same or almost the same, the owner is ambiguous and null is returned.
    /// </summary>
    public (MdObject? obj, MdForm? form, string moduleKind)? FindModuleOwner(HashSet<string> names, int textLength)
    {
        if (names.Count == 0) return null;
        var byName = EnsureModules().byName;

        var common = new Dictionary<ModuleEntry, int>();
        foreach (var n in names)
            if (byName.TryGetValue(n, out var list))
                foreach (var m in list) common[m] = common.TryGetValue(m, out int c) ? c + 1 : 1;

        string? single = names.Count == 1 ? names.First() : null;
        bool uniqueSingle = single != null && byName.TryGetValue(single, out var sl) && sl.Count == 1;

        const double Near = 0.05;
        ModuleEntry? best = null;
        double bestScore = 0, secondScore = 0;
        int bestLenDiff = int.MaxValue;
        foreach (var (m, c) in common)
        {
            if (c < 2 && !(uniqueSingle && m.Names.Count == 1)) continue;
            double j = (double)c / (names.Count + m.Names.Count - c);
            if (j < 0.6) continue;
            int lenDiff = Math.Abs(m.Length - textLength);
            if (best == null || j > bestScore + 1e-9 || (Math.Abs(j - bestScore) <= 1e-9 && lenDiff < bestLenDiff))
            {
                if (best != null) secondScore = Math.Max(secondScore, bestScore);
                best = m; bestScore = j; bestLenDiff = lenDiff;
            }
            else secondScore = Math.Max(secondScore, j);
        }
        if (best == null) return null;
        if (secondScore > 0 && secondScore >= bestScore - Near) return null; // another module fits as well: do not guess
        return (best.Obj, best.Form, best.Kind);
    }

    private (List<ModuleEntry> modules, Dictionary<string, List<ModuleEntry>> byName) EnsureModules()
    {
        lock (_ownerLock)
        {
            if (_modules != null && _byName != null) return (_modules, _byName);
            var sw = Stopwatch.StartNew();
            var sources = new List<(MdObject obj, MdForm? form, string kind, string path)>();
            foreach (var o in All)
            {
                if (o.ObjectModulePath != null) sources.Add((o, null, "Object", o.ObjectModulePath));
                if (o.ManagerModulePath != null) sources.Add((o, null, "Manager", o.ManagerModulePath));
                if (o.ModulePath != null) sources.Add((o, null, "Common", o.ModulePath));
                foreach (var f in o.Forms)
                    if (f.ModulePath != null) sources.Add((o, f, "Form", f.ModulePath));
            }
            var bag = new ConcurrentBag<ModuleEntry>();
            Parallel.ForEach(sources, s =>
            {
                try
                {
                    if (Workspace == null || !Workspace.TryMethods(s.path, out var set, out int length))
                    {
                        string text = BslScanner.Normalize(File.ReadAllText(s.path));
                        set = BslScanner.MethodNames(text);
                        length = text.Length;
                    }
                    if (set.Count > 0)
                        bag.Add(new ModuleEntry { Obj = s.obj, Form = s.form, Kind = s.kind, Names = set, Length = length });
                }
                catch (Exception ex) { Log.Debug($"Метаданные: не прочитан модуль {s.path}: {ex.Message}"); }
            });
            var modules = bag.ToList();
            var byName = new Dictionary<string, List<ModuleEntry>>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in modules)
                foreach (var n in m.Names)
                {
                    if (!byName.TryGetValue(n, out var list)) byName[n] = list = new List<ModuleEntry>();
                    list.Add(m);
                }
            _byName = byName;
            _modules = modules;
            Log.Debug($"Метаданные: индекс модулей {modules.Count} за {sw.ElapsedMilliseconds} мс");
            return (modules, byName);
        }
    }

    // ------------------------------------------------------------------ XML helpers (namespace-agnostic)

    private XDocument? LoadXml(string path)
    {
        try
        {
            var file = new FileInfo(path);
            long ticks = file.LastWriteTimeUtc.Ticks, size = file.Length;
            XDocument doc;
            if (_previous != null && _previous._xml.TryGetValue(path, out var old)
                && old.ticks == ticks && old.size == size)
            {
                doc = old.doc;
                System.Threading.Interlocked.Increment(ref _reused);
            }
            else doc = XDocument.Load(path, LoadOptions.None);
            if (size <= 512 * 1024 && System.Threading.Interlocked.Add(ref _cachedBytes, size) <= 8 * 1024 * 1024)
                _xml[path] = (ticks, size, doc);
            return doc;
        }
        catch (Exception ex)
        {
            Log.Debug($"Метаданные: не разобран {path}: {ex.Message}");
            return null;
        }
    }

    // MetaDataObject → its single object element (Catalog, Document, Configuration...).
    private static XElement? MainElement(XDocument doc)
    {
        var r = doc.Root;
        if (r == null) return null;
        return r.Name.LocalName == "MetaDataObject" ? r.Elements().FirstOrDefault() : r;
    }

    private static XElement? El(XElement? e, string localName) =>
        e?.Elements().FirstOrDefault(x => x.Name.LocalName == localName);

    private static IEnumerable<XElement> Els(XElement? e, string localName) =>
        e == null ? Enumerable.Empty<XElement>() : e.Elements().Where(x => x.Name.LocalName == localName);

    private static string Text(XElement? e) => e?.Value.Trim() ?? "";

    private static bool Bool(XElement? props, string name) =>
        Text(El(props, name)).Equals("true", StringComparison.OrdinalIgnoreCase);

    // Localized string: v8:item/v8:lang + v8:content; "ru" wins, otherwise the first item; plain text as fallback.
    private static string Synonym(XElement? e)
    {
        if (e == null) return "";
        string? first = null;
        foreach (var item in Els(e, "item"))
        {
            string content = Text(El(item, "content"));
            if (Text(El(item, "lang")).Equals("ru", StringComparison.OrdinalIgnoreCase)) return content;
            first ??= content;
        }
        return first ?? (e.HasElements ? "" : Text(e));
    }

    private static string? Existing(string path) => File.Exists(path) ? path : null;
}
