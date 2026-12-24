using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace OneCAssist.Completion;

/// <summary>Where a method of a form module runs, from its compiler directive.</summary>
internal enum ExecSide { Unknown, Client, Server, ServerNoContext, ClientServer, ClientServerNoContext }

/// <summary>
/// Rules of client/server availability in managed form modules: which module methods may be called from where,
/// which global managers exist only on the server, where the form context (Элементы, ЭтаФорма, attributes) is missing.
/// Only facts of the platform that hold for the thin client are listed.
/// </summary>
internal static class Directives
{
    private static readonly Regex AnnRx = new(@"&\s*(?<a>[\p{L}]+)", RegexOptions.CultureInvariant);

    /// <summary>Managers of application objects: not available in client code of a managed form.</summary>
    public static readonly HashSet<string> ServerOnlyGlobals = new(StringComparer.OrdinalIgnoreCase)
    {
        "Справочники", "Документы", "РегистрыСведений", "РегистрыНакопления", "РегистрыБухгалтерии", "РегистрыРасчета",
        "ПланыВидовХарактеристик", "ПланыСчетов", "ПланыВидовРасчета", "ПланыОбмена", "БизнесПроцессы", "Задачи",
        "Константы", "ЖурналыДокументов", "Последовательности", "Обработки", "Отчеты", "ВнешниеОбработки", "ВнешниеОтчеты",
        "Перечисления", "Метаданные", "ПараметрыСеанса", "ФоновыеЗадания", "РегламентныеЗадания",
        "ПользователиИнформационнойБазы", "ХранилищеОбщихНастроек",
    };

    /// <summary>Managers whose names are also plausible names of form attributes.</summary>
    public static readonly HashSet<string> MaybeAttribute = new(StringComparer.OrdinalIgnoreCase)
    {
        "Документы", "Задачи", "Отчеты", "Обработки", "Константы", "Метаданные", "БизнесПроцессы", "Последовательности",
        "ФоновыеЗадания", "РегламентныеЗадания",
    };

    // The two sets below are not written from memory: every global function of BslLibrary was compiled by the platform
    // (8.3.27, DESIGNER /CheckModules -ThinClient and -Server) in a client-only and in a server-only common module.

    /// <summary>Global functions the thin client does not have.</summary>
    public static readonly HashSet<string> ServerOnlyFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "ДанныеФормыВЗначение", "ЗаблокироватьДанныеДляРедактирования", "ЗаписьЖурналаРегистрации", "ЗафиксироватьТранзакцию",
        "ЗначениеВДанныеФормы", "ЗначениеВСтрокуВнутр", "ЗначениеВФайл", "ЗначениеИзСтрокиВнутр", "ЗначениеИзФайла",
        "КодироватьСтроку", "МонопольныйРежим", "НачатьТранзакцию", "НомерСеансаИнформационнойБазы", "ОтменитьТранзакцию",
        "ПолноеИмяПользователя", "ПолучитьОбщийМакет", "ПолучитьСеансыИнформационнойБазы",
        "ПолучитьСоединенияИнформационнойБазы", "ПолучитьФункциональнуюОпцию", "ПравоДоступа", "ПривилегированныйРежим",
        "РазблокироватьДанныеДляРедактирования", "РаскодироватьСтроку", "РольДоступна", "ТекущаяДатаСеанса",
        "ТекущаяУниверсальнаяДата", "ТекущийКодЛокализации", "ТранзакцияАктивна", "УстановитьБезопасныйРежим",
        "УстановитьМонопольныйРежим", "УстановитьПривилегированныйРежим", "ЧасовойПояс", "ЧасовойПоясСеанса",
    };

    /// <summary>Global functions the server does not have.</summary>
    public static readonly HashSet<string> ClientOnlyFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "Вопрос", "ВыполнитьОбработкуОповещения", "ЗавершитьРаботуСистемы", "ОбновитьИнтерфейс",
        "ОбработкаПрерыванияПользователя", "Оповестить", "ОповеститьОбИзменении", "ОтключитьОбработчикОжидания",
        "ОткрытьЗначение", "ОткрытьФорму", "ПерейтиПоНавигационнойСсылке", "ПодключитьОбработчикОжидания",
        "ПоказатьВводДаты", "ПоказатьВводЗначения", "ПоказатьВводСтроки", "ПоказатьВводЧисла", "ПоказатьВопрос",
        "ПоказатьЗначение", "ПоказатьОповещениеПользователя", "ПоказатьПредупреждение", "ПолучитьФорму", "Предупреждение",
    };

    /// <summary>Types that cannot be created on the server.</summary>
    public static readonly HashSet<string> ClientOnlyTypes = new(StringComparer.OrdinalIgnoreCase) { "ОписаниеОповещения" };

    /// <summary>Is a global function missing where the code runs? Code for both sides needs functions available on both.</summary>
    public static bool FunctionMissing(string name, ExecSide side) =>
        side != ExecSide.Server && side != ExecSide.ServerNoContext && side != ExecSide.Unknown && ServerOnlyFunctions.Contains(name) ||
        side != ExecSide.Client && side != ExecSide.Unknown && ClientOnlyFunctions.Contains(name);

    public static bool TypeMissing(string name, ExecSide side) =>
        IsClient(side) && ServerOnlyTypes.Contains(name) || IsServer(side) && ClientOnlyTypes.Contains(name);

    /// <summary>Where the code of a common module runs by its flags; Unknown when it is compiled for both sides.</summary>
    public static ExecSide SideOf(Metadata.MdObject module) =>
        module.Server && !module.Client ? ExecSide.ServerNoContext : module.Client && !module.OrdinaryClient && !module.Server ? ExecSide.Client : ExecSide.Unknown;

    /// <summary>Types that cannot be created on the thin client.</summary>
    public static readonly HashSet<string> ServerOnlyTypes = new(StringComparer.OrdinalIgnoreCase)
        { "Запрос", "ТаблицаЗначений", "ДеревоЗначений", "МенеджерВременныхТаблиц", "ХранилищеЗначения" };

    /// <summary>Names of the form context: missing in &amp;НаСервереБезКонтекста.</summary>
    public static readonly HashSet<string> FormContext = new(StringComparer.OrdinalIgnoreCase) { "Элементы", "ЭтаФорма", "ЭтотОбъект" };

    public static ExecSide SideOf(MethodInfo? m, bool formModule)
    {
        if (m == null || !formModule) return ExecSide.Unknown;
        if (m.Annotation != null)
            foreach (Match a in AnnRx.Matches(m.Annotation))
                switch (a.Groups["a"].Value.ToLowerInvariant())
                {
                    case "наклиенте": return ExecSide.Client;
                    case "насервере": return ExecSide.Server;
                    case "насерверебезконтекста": return ExecSide.ServerNoContext;
                    case "наклиентенасервере": return ExecSide.ClientServer;
                    case "наклиентенасерверебезконтекста": return ExecSide.ClientServerNoContext;
                }
        return ExecSide.Server; // a form module method without a directive runs on the server
    }

    /// <summary>Whether a method running on <paramref name="caller"/> may call a module method running on <paramref name="callee"/>.</summary>
    public static bool CanCall(ExecSide caller, ExecSide callee) => caller switch
    {
        ExecSide.Server or ExecSide.ClientServer => callee != ExecSide.Client,
        ExecSide.ServerNoContext or ExecSide.ClientServerNoContext => callee is not (ExecSide.Client or ExecSide.Server),
        _ => true, // client code may call server methods (server call); unknown: no rules
    };

    public static bool IsClient(ExecSide s) => s is ExecSide.Client;
    public static bool NoContext(ExecSide s) => s is ExecSide.ServerNoContext or ExecSide.ClientServerNoContext;
    public static bool IsServer(ExecSide s) => s is ExecSide.Server or ExecSide.ServerNoContext;

    public static string Title(ExecSide s) => s switch
    {
        ExecSide.Client => "&НаКлиенте",
        ExecSide.Server => "&НаСервере",
        ExecSide.ServerNoContext => "&НаСервереБезКонтекста",
        ExecSide.ClientServer => "&НаКлиентеНаСервере",
        ExecSide.ClientServerNoContext => "&НаКлиентеНаСервереБезКонтекста",
        _ => "",
    };
}
