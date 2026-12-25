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
        "БизнесПроцессы", "ВнешниеИсточникиДанных", "ВнешниеОбработки", "ВнешниеОтчеты", "Документы",
        "ЖурналыДокументов", "Задачи", "ИсторияДанных", "Константы", "КритерииОтбора", "Метаданные",
        "Обработки", "ОбходРезультатаЗапроса", "Отчеты", "ПараметрыСеанса", "Перечисления", "ПланыВидовРасчета",
        "ПланыВидовХарактеристик", "ПланыОбмена", "ПланыСчетов", "ПолнотекстовыйПоиск",
        "ПользователиИнформационнойБазы", "Последовательности", "РасширенияКонфигурации", "РегистрыБухгалтерии",
        "РегистрыНакопления", "РегистрыРасчета", "РегистрыСведений", "РегламентныеЗадания",
        "СостояниеФоновогоЗадания", "СпособКодированияСтроки", "Справочники", "УровеньЖурналаРегистрации",
        "ФоновыеЗадания", "ХешФункция", "ХранилищеВариантовОтчетов", "ХранилищеНастроекДанныхФорм",
        "ХранилищеОбщихНастроек", "ХранилищеПользовательскихНастроекОтчетов", "ХранилищеСистемныхНастроек",
    };

    /// <summary>Managers whose names are also plausible names of form attributes.</summary>
    public static readonly HashSet<string> MaybeAttribute = new(StringComparer.OrdinalIgnoreCase)
    {
        "Документы", "Задачи", "Отчеты", "Обработки", "Константы", "Метаданные", "БизнесПроцессы", "Последовательности",
        "ФоновыеЗадания", "РегламентныеЗадания",
    };

    // The sets below are not written from memory: every global function of BslLibrary was compiled by the platform
    // (8.3.27, DESIGNER /CheckModules -ThinClient and -Server) in a client-only and in a server-only common module.

    /// <summary>Global functions the thin client does not have.</summary>
    public static readonly HashSet<string> ServerOnlyFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "ИнициализироватьПредопределенныеДанные", "КодЛокализацииИнформационнойБазы",
        "КонфигурацияБазыДанныхИзмененаДинамически", "КонфигурацияИзменена", "ПолучитьБлокировкуСеансов",
        "ПолучитьДопустимыеКодыЛокализации", "ПолучитьДопустимыеЧасовыеПояса",
        "ПолучитьЗначенияОтбораЖурналаРегистрации", "ПолучитьИспользованиеЖурналаРегистрации",
        "ПолучитьИспользованиеСобытияЖурналаРегистрации", "ПолучитьМаксимальныйСрокДействияПаролейПользователей",
        "ПолучитьМинимальнуюДлинуПаролейПользователей", "ПолучитьМинимальныйСрокДействияПаролейПользователей",
        "ПолучитьОбновлениеПредопределенныхДанныхИнформационнойБазы",
        "ПолучитьОграничениеПовторенияПаролейПользователейСредиПоследних", "ПолучитьОтключениеБезопасногоРежима",
        "ПолучитьПроверкуСложностиПаролейПользователей", "ПолучитьРазмерДанныхБазыДанных",
        "ПолучитьСоставСтандартногоИнтерфейсаOData",
        "ПолучитьСрокПредупрежденияОбИстеченииСрокаДействияПаролейПользователей",
        "ПолучитьЧасовойПоясИнформационнойБазы", "ПредставлениеКодаЛокализации", "ПредставлениеПриложения",
        "ПредставлениеСобытияЖурналаРегистрации", "ПредставлениеЧасовогоПояса", "СмещениеЛетнегоВремени",
        "СмещениеСтандартногоВремени", "УстановитьБезопасныйРежимРазделенияДанных", "УстановитьБлокировкуСеансов",
        "УстановитьИспользованиеСобытияЖурналаРегистрации", "УстановитьМаксимальныйСрокДействияПаролейПользователей",
        "УстановитьМинимальнуюДлинуПаролейПользователей", "УстановитьМинимальныйСрокДействияПаролейПользователей",
        "УстановитьОбновлениеПредопределенныхДанныхИнформационнойБазы",
        "УстановитьОграничениеПовторенияПаролейПользователейСредиПоследних",
        "УстановитьПроверкуСложностиПаролейПользователей", "УстановитьСоставСтандартногоИнтерфейсаOData",
        "УстановитьСрокПредупрежденияОбИстеченииСрокаДействияПаролейПользователей",
        "УстановитьЧасовойПоясИнформационнойБазы",
        "БезопасныйРежим", "ВыгрузитьЖурналРегистрации", "ВызватьПаузу", "ВыполнитьПроверкуПравДоступа",
        "ДанныеФормыВЗначение", "ЗаблокироватьДанныеДляРедактирования", "ЗаписьЖурналаРегистрации",
        "ЗафиксироватьТранзакцию", "ЗначениеВДанныеФормы", "ЗначениеВСтрокуВнутр", "ЗначениеВФайл",
        "ЗначениеИзСтрокиВнутр", "ЗначениеИзФайла", "КодироватьСтроку", "МонопольныйРежим", "НайтиПоСсылкам",
        "НайтиПомеченныеНаУдаление", "НачатьТранзакцию", "НомерСеансаИнформационнойБазы",
        "НомерСоединенияИнформационнойБазы", "ОтменитьТранзакцию", "ПараметрыДоступа", "ПолноеИмяПользователя",
        "ПолучитьВремяОжиданияБлокировкиДанных", "ПолучитьОбщийМакет", "ПолучитьОперативнуюОтметкуВремени",
        "ПолучитьРазделительПутиСервера", "ПолучитьСеансыИнформационнойБазы", "ПолучитьСклоненияСтроки",
        "ПолучитьСклоненияСтрокиПоЧислу", "ПолучитьСоединенияИнформационнойБазы",
        "ПолучитьСообщенияПользователю", "ПолучитьСоответствиеОбъектаИРеквизитаФормы",
        "ПолучитьТекущийСеансИнформационнойБазы", "ПолучитьФункциональнуюОпцию", "ПравоДоступа",
        "ПривилегированныйРежим", "РазблокироватьДанныеДляРедактирования", "РаскодироватьСтроку",
        "РольДоступна", "СтрЗаменитьПоРегулярномуВыражению", "СтрНайтиВсеПоРегулярномуВыражению",
        "СтрНайтиПоРегулярномуВыражению", "СтрПодобнаПоРегулярномуВыражению", "ТекущаяДатаСеанса",
        "ТекущаяУниверсальнаяДата", "ТекущийКодЛокализации", "ТранзакцияАктивна", "УдалитьОбъекты",
        "УстановитьБезопасныйРежим", "УстановитьВремяОжиданияБлокировкиДанных", "УстановитьМонопольныйРежим",
        "УстановитьОтключениеБезопасногоРежима", "УстановитьПривилегированныйРежим",
        "УстановитьСоответствиеОбъектаИРеквизитаФормы", "УстановитьЧасовойПоясСеанса", "ЧасовойПояс",
        "ЧасовойПоясСеанса",
    };

    /// <summary>Global functions the server does not have.</summary>
    public static readonly HashSet<string> ClientOnlyFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "ЗапроситьРазрешениеПользователя", "ЗапуститьСистему", "НачатьЗапросРазрешенияПользователя",
        "НачатьПодключениеРасширенияРаботыСКриптографией", "НачатьПолучениеКаталогаДокументов",
        "НачатьПолучениеРабочегоКаталогаДанныхПользователя", "НачатьУстановкуРасширенияРаботыСКриптографией",
        "ОткрытьСправку", "ПодключитьРасширениеРаботыСФайлами", "ПолучитьФайлы", "ПользователиОС", "ПоместитьФайлы",
        "УстановитьПараметрыФункциональныхОпцийИнтерфейса",
        "АктивноеОкно", "ВвестиДату", "ВвестиДатуАсинх", "ВвестиЗначение", "ВвестиЗначениеАсинх",
        "ВвестиСтроку", "ВвестиСтрокуАсинх", "ВвестиЧисло", "ВвестиЧислоАсинх", "Вопрос", "ВопросАсинх",
        "ВыполнитьОбработкуОповещения", "ЗавершитьРаботуСистемы", "КаталогДокументов", "КаталогДокументовАсинх",
        "КомандаСистемы", "НачатьПодключениеРасширенияРаботыСФайлами", "НачатьПолучениеФайлаССервера",
        "НачатьПолучениеФайлов", "НачатьПолучениеФайловССервера", "НачатьПомещениеФайла",
        "НачатьПомещениеФайлаНаСервер", "НачатьПомещениеФайлов", "НачатьПомещениеФайловНаСервер",
        "НачатьУстановкуВнешнейКомпоненты", "НачатьУстановкуРасширенияРаботыСФайлами", "ОбновитьИнтерфейс",
        "ОбработкаПрерыванияПользователя", "Оповестить", "ОповеститьОбИзменении", "ОтключитьОбработчикОжидания",
        "ОтключитьОбработчикОповещения", "ОткрытьЗначение", "ОткрытьЗначениеАсинх", "ОткрытьФорму",
        "ОткрытьФормуМодально", "ОчиститьСообщения", "ПерейтиПоНавигационнойСсылке",
        "ПодключитьОбработчикОжидания", "ПодключитьОбработчикОповещения",
        "ПодключитьРасширениеРаботыСКриптографиейАсинх", "ПодключитьРасширениеРаботыСФайламиАсинх",
        "ПоказатьВводДаты", "ПоказатьВводЗначения", "ПоказатьВводСтроки", "ПоказатьВводЧисла", "ПоказатьВопрос",
        "ПоказатьЗначение", "ПоказатьИнформациюОбОшибке", "ПоказатьОповещениеПользователя",
        "ПоказатьПредупреждение", "ПолучитьОкна", "ПолучитьФайл", "ПолучитьФайлССервераАсинх",
        "ПолучитьФайлыССервераАсинх", "ПолучитьФорму", "ПолучитьФункциональнуюОпциюИнтерфейса", "ПоместитьФайл",
        "ПоместитьФайлНаСерверАсинх", "ПоместитьФайлыНаСерверАсинх", "Предупреждение", "ПредупреждениеАсинх",
        "ПрекратитьРаботуСистемы", "РабочийКаталогДанныхПользователя", "РабочийКаталогДанныхПользователяАсинх",
        "Состояние", "УстановитьВнешнююКомпонентуАсинх", "УстановитьРасширениеРаботыСКриптографиейАсинх",
        "УстановитьРасширениеРаботыСФайламиАсинх",
    };

    /// <summary>Global properties and enumerations the server does not have.</summary>
    public static readonly HashSet<string> ClientOnlyGlobals = new(StringComparer.OrdinalIgnoreCase)
    {
        "КодВозвратаДиалога", "ПараметрЗапуска", "РежимДиалогаВопрос", "РежимДиалогаВыбораФайла",
        "СредстваБуфераОбмена",
    };

    /// <summary>Types that cannot be created on the server.</summary>
    public static readonly HashSet<string> ClientOnlyTypes = new(StringComparer.OrdinalIgnoreCase) {
        "ДиалогВыбораЦвета", "ДиалогВыбораШрифта", "ДиалогРасписанияРегламентногоЗадания",
        "ДиалогРедактированияСтандартногоПериода", "КонструкторСхемыКомпоновкиДанных", "КонструкторФорматнойСтроки",
        "ОписаниеКомандыСистемыВзаимодействия", "ЭлементБуфераОбмена",
        "ОписаниеОповещения", "ДиалогВыбораФайла", "ПараметрыДиалогаПолученияФайлов", "ПараметрыДиалогаПомещенияФайлов" };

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
        {
        "HTTPСервисОтвет", "SMSСообщение", "БлокировкаСеансов", "ВыражениеСхемыЗапроса", "ГенераторСлучайныхПаролей",
        "Граница", "ГруппаНастройкиСоставаИнтерфейсаКлиентскогоПриложения", "ИспользованиеСобытияЖурналаРегистрации",
        "НастройкиИнтерфейсаКлиентскогоПриложения", "НастройкиКомандногоИнтерфейса", "НастройкиНачальнойСтраницы",
        "НастройкиСервисаИнтеграции", "НастройкиСоставаИнтерфейсаКлиентскогоПриложения", "ОбрабатываемаяКартинка",
        "ОписаниеИспользованияСобытияДоступЖурналаРегистрации", "ОписаниеИсточникаДанных", "ОписаниеКонфигурации",
        "ОписаниеОбновленияКонфигурации", "ПараметрыПодключенияВнешнегоХранилищаДвоичныхДанных", "ПостроительЗапроса",
        "ПостроительОтчета", "СоставФормНачальнойСтраницы", "СхемаЗапроса", "УдалениеОбъекта",
        "ЭлементНастройкиСоставаИнтерфейсаКлиентскогоПриложения",
        "Запрос", "ТаблицаЗначений", "ДеревоЗначений", "МенеджерВременныхТаблиц", "ХранилищеЗначения", "БлокировкаДанных", "СравнениеЗначений", "ХешированиеДанных" };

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
