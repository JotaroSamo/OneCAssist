using System;
using System.IO;
using System.Text;

namespace OneCAssist.Metadata;

/// <summary>
/// Writes a small configuration dump in the real 8.3 hierarchical XML format (format version 2.16).
/// Used by self-tests and for trying the metadata features without a real configuration.
/// </summary>
internal static class SampleDump
{
    private const string NsAttrs =
        "xmlns:app=\"http://v8.1c.ru/8.2/managed-application/core\" " +
        "xmlns:cfg=\"http://v8.1c.ru/8.1/data/enterprise/current-config\" " +
        "xmlns:cmi=\"http://v8.1c.ru/8.2/managed-application/cmi\" " +
        "xmlns:ent=\"http://v8.1c.ru/8.1/data/enterprise\" " +
        "xmlns:lf=\"http://v8.1c.ru/8.2/managed-application/logform\" " +
        "xmlns:style=\"http://v8.1c.ru/8.1/data/ui/style\" " +
        "xmlns:sys=\"http://v8.1c.ru/8.1/data/ui/fonts/system\" " +
        "xmlns:v8=\"http://v8.1c.ru/8.1/data/core\" " +
        "xmlns:v8ui=\"http://v8.1c.ru/8.1/data/ui\" " +
        "xmlns:web=\"http://v8.1c.ru/8.1/data/ui/colors/web\" " +
        "xmlns:win=\"http://v8.1c.ru/8.1/data/ui/colors/windows\" " +
        "xmlns:xen=\"http://v8.1c.ru/8.3/xcf/enums\" " +
        "xmlns:xpr=\"http://v8.1c.ru/8.3/xcf/predef\" " +
        "xmlns:xr=\"http://v8.1c.ru/8.3/xcf/readable\" " +
        "xmlns:xs=\"http://www.w3.org/2001/XMLSchema\" " +
        "xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" version=\"2.16\"";

    private const string Header = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n";
    private static readonly Encoding Utf8Bom = new UTF8Encoding(true);

    public static string WriteTo(string dir)
    {
        Directory.CreateDirectory(dir);

        // Configuration.xml
        Write(dir, "Configuration.xml", Md("Configuration",
            "\t\t\t<Name>ДемоКонфигурация</Name>\r\n" + Syn("Демо конфигурация") +
            "\t\t\t<Comment/>\r\n\t\t\t<NamePrefix/>\r\n\t\t\t<ConfigurationExtensionCompatibilityMode>Version8_3_17</ConfigurationExtensionCompatibilityMode>\r\n" +
            "\t\t\t<DefaultRunMode>ManagedApplication</DefaultRunMode>\r\n\t\t\t<ScriptVariant>Russian</ScriptVariant>\r\n" +
            "\t\t\t<Vendor/>\r\n\t\t\t<Version>1.0.0.1</Version>\r\n\t\t\t<DefaultLanguage>Language.Русский</DefaultLanguage>\r\n",
            "\t\t\t<Language>Русский</Language>\r\n\t\t\t<DefinedType>ИсточникЦены</DefinedType>\r\n" +
            "\t\t\t<CommonModule>ОбщегоНазначенияСервер</CommonModule>\r\n\t\t\t<Constant>ОсновнаяВалюта</Constant>\r\n" +
            "\t\t\t<Catalog>ЕдиницыИзмерения</Catalog>\r\n\t\t\t<Catalog>Номенклатура</Catalog>\r\n" +
            "\t\t\t<Document>ЗаказКлиента</Document>\r\n\t\t\t<Enum>ВидыНоменклатуры</Enum>\r\n" +
            "\t\t\t<InformationRegister>ЦеныНоменклатуры</InformationRegister>\r\n" +
            "\t\t\t<AccumulationRegister>ОстаткиТоваров</AccumulationRegister>\r\n"));

        // Defined type (composite) used by a register attribute.
        Write(dir, "DefinedTypes/ИсточникЦены.xml", Md("DefinedType",
            "\t\t\t<Name>ИсточникЦены</Name>\r\n" + Syn("Источник цены") + "\t\t\t<Comment/>\r\n" +
            "\t\t\t<Type>\r\n\t\t\t\t<v8:Type>cfg:CatalogRef.Номенклатура</v8:Type>\r\n\t\t\t\t<v8:Type>cfg:DocumentRef.ЗаказКлиента</v8:Type>\r\n\t\t\t</Type>\r\n",
            null));

        // Catalog Номенклатура
        Write(dir, "Catalogs/Номенклатура.xml", Md("Catalog",
            "\t\t\t<Name>Номенклатура</Name>\r\n" + Syn("Номенклатура") + "\t\t\t<Comment/>\r\n" +
            "\t\t\t<Hierarchical>true</Hierarchical>\r\n\t\t\t<CodeLength>11</CodeLength>\r\n\t\t\t<DescriptionLength>100</DescriptionLength>\r\n" +
            "\t\t\t<DefaultObjectForm>Catalog.Номенклатура.Form.ФормаЭлемента</DefaultObjectForm>\r\n",
            Attr("Attribute", "Артикул", "Артикул", StrType(25)) +
            Attr("Attribute", "ЕдиницаИзмерения", "Единица измерения", RefType("cfg:CatalogRef.ЕдиницыИзмерения")) +
            Attr("Attribute", "ВидНоменклатуры", "Вид номенклатуры", RefType("cfg:EnumRef.ВидыНоменклатуры")) +
            Tabular("ДополнительныеРеквизиты", "Дополнительные реквизиты",
                Attr("Attribute", "Свойство", "Свойство", StrType(50), 5) +
                Attr("Attribute", "Значение", "Значение", StrType(0), 5)) +
            "\t\t\t<Form>ФормаЭлемента</Form>\r\n"));
        Write(dir, "Catalogs/Номенклатура/Forms/ФормаЭлемента.xml", Md("Form",
            "\t\t\t<Name>ФормаЭлемента</Name>\r\n" + Syn("Форма элемента") + "\t\t\t<Comment/>\r\n" +
            "\t\t\t<FormType>Managed</FormType>\r\n\t\t\t<IncludeHelpInContents>false</IncludeHelpInContents>\r\n" +
            "\t\t\t<UsePurposes>\r\n\t\t\t\t<v8:Value xsi:type=\"app:ApplicationUsePurpose\">PlatformApplication</v8:Value>\r\n" +
            "\t\t\t\t<v8:Value xsi:type=\"app:ApplicationUsePurpose\">MobilePlatformApplication</v8:Value>\r\n\t\t\t</UsePurposes>\r\n",
            null));
        Write(dir, "Catalogs/Номенклатура/Forms/ФормаЭлемента/Ext/Form.xml", NomenclatureForm);
        Write(dir, "Catalogs/Номенклатура/Forms/ФормаЭлемента/Ext/Form/Module.bsl", Bsl(
            "&НаСервере",
            "Процедура ПриСозданииНаСервере(Отказ, СтандартнаяОбработка)",
            "\tЕсли Объект.Ссылка.Пустая() Тогда",
            "\t\tОбъект.ВидНоменклатуры = Перечисления.ВидыНоменклатуры.Товар;",
            "\tКонецЕсли;",
            "КонецПроцедуры",
            "",
            "&НаКлиенте",
            "Процедура АртикулПриИзменении(Элемент)",
            "\tОбъект.Артикул = СокрЛП(Объект.Артикул);",
            "КонецПроцедуры"));
        Write(dir, "Catalogs/Номенклатура/Ext/ManagerModule.bsl", Bsl(
            "#Если Сервер Или ТолстыйКлиентОбычноеПриложение Или ВнешнееСоединение Тогда",
            "",
            "// Возвращает артикул номенклатуры.",
            "Функция АртикулНоменклатуры(Ссылка) Экспорт",
            "\tВозврат ОбщегоНазначенияСервер.ЗначениеРеквизитаОбъекта(Ссылка, \"Артикул\");",
            "КонецФункции",
            "",
            "#КонецЕсли"));

        // Catalog ЕдиницыИзмерения
        Write(dir, "Catalogs/ЕдиницыИзмерения.xml", Md("Catalog",
            "\t\t\t<Name>ЕдиницыИзмерения</Name>\r\n" + Syn("Единицы измерения") + "\t\t\t<Comment/>\r\n" +
            "\t\t\t<Hierarchical>false</Hierarchical>\r\n\t\t\t<CodeLength>9</CodeLength>\r\n\t\t\t<DescriptionLength>25</DescriptionLength>\r\n",
            ""));

        // Document ЗаказКлиента
        Write(dir, "Documents/ЗаказКлиента.xml", Md("Document",
            "\t\t\t<Name>ЗаказКлиента</Name>\r\n" + Syn("Заказ клиента") + "\t\t\t<Comment/>\r\n" +
            "\t\t\t<NumberType>String</NumberType>\r\n\t\t\t<NumberLength>11</NumberLength>\r\n\t\t\t<Posting>Allow</Posting>\r\n" +
            "\t\t\t<RegisterRecords>\r\n\t\t\t\t<xr:Item xsi:type=\"xr:MDObjectRef\">AccumulationRegister.ОстаткиТоваров</xr:Item>\r\n\t\t\t</RegisterRecords>\r\n",
            Attr("Attribute", "Контрагент", "Контрагент", StrType(100)) +
            Attr("Attribute", "Сумма", "Сумма", NumType(15, 2)) +
            Tabular("Товары", "Товары",
                Attr("Attribute", "Номенклатура", "Номенклатура", RefType("cfg:CatalogRef.Номенклатура"), 5) +
                Attr("Attribute", "Количество", "Количество", NumType(15, 3), 5) +
                Attr("Attribute", "Цена", "Цена", NumType(15, 2), 5) +
                Attr("Attribute", "Сумма", "Сумма", NumType(15, 2), 5))));
        Write(dir, "Documents/ЗаказКлиента/Ext/ObjectModule.bsl", Bsl(
            "#Если Сервер Или ТолстыйКлиентОбычноеПриложение Или ВнешнееСоединение Тогда",
            "",
            "Процедура ОбработкаПроведения(Отказ, РежимПроведения)",
            "\tДвижения.ОстаткиТоваров.Записывать = Истина;",
            "\tДля Каждого СтрокаТЧ Из Товары Цикл",
            "\t\tДвижение = Движения.ОстаткиТоваров.ДобавитьРасход();",
            "\t\tДвижение.Период = Дата;",
            "\t\tДвижение.Номенклатура = СтрокаТЧ.Номенклатура;",
            "\t\tДвижение.Количество = СтрокаТЧ.Количество;",
            "\tКонецЦикла;",
            "КонецПроцедуры",
            "",
            "#КонецЕсли"));

        // Enum ВидыНоменклатуры
        Write(dir, "Enums/ВидыНоменклатуры.xml", Md("Enum",
            "\t\t\t<Name>ВидыНоменклатуры</Name>\r\n" + Syn("Виды номенклатуры") + "\t\t\t<Comment/>\r\n" +
            "\t\t\t<UseStandardCommands>false</UseStandardCommands>\r\n",
            EnumValue("Товар", "Товар") + EnumValue("Услуга", "Услуга")));

        // Constant ОсновнаяВалюта
        Write(dir, "Constants/ОсновнаяВалюта.xml", Md("Constant",
            "\t\t\t<Name>ОсновнаяВалюта</Name>\r\n" + Syn("Основная валюта") + "\t\t\t<Comment/>\r\n" + StrType(3),
            null));

        // Information register ЦеныНоменклатуры
        Write(dir, "InformationRegisters/ЦеныНоменклатуры.xml", Md("InformationRegister",
            "\t\t\t<Name>ЦеныНоменклатуры</Name>\r\n" + Syn("Цены номенклатуры") + "\t\t\t<Comment/>\r\n" +
            "\t\t\t<InformationRegisterPeriodicity>Day</InformationRegisterPeriodicity>\r\n" +
            "\t\t\t<WriteMode>Independent</WriteMode>\r\n\t\t\t<MainFilterOnPeriod>true</MainFilterOnPeriod>\r\n",
            Attr("Resource", "Цена", "Цена", NumType(15, 2)) +
            Attr("Attribute", "Источник", "Источник", "\t\t\t\t\t<Type>\r\n\t\t\t\t\t\t<v8:TypeSet>cfg:DefinedType.ИсточникЦены</v8:TypeSet>\r\n\t\t\t\t\t</Type>\r\n") +
            Attr("Dimension", "Номенклатура", "Номенклатура", RefType("cfg:CatalogRef.Номенклатура")) +
            "\t\t\t<Form>ФормаЗаписи</Form>\r\n"));
        Write(dir, "InformationRegisters/ЦеныНоменклатуры/Forms/ФормаЗаписи/Ext/Form.xml", PriceRecordForm);
        Write(dir, "InformationRegisters/ЦеныНоменклатуры/Forms/ФормаЗаписи/Ext/Form/Module.bsl", Bsl(
            "&НаСервере",
            "Процедура ПриСозданииНаСервере(Отказ, СтандартнаяОбработка)",
            "\tТаблица.Очистить();",
            "КонецПроцедуры",
            "",
            "&НаСервере",
            "Процедура ПриЧтенииНаСервере(ТекущийОбъект)",
            "КонецПроцедуры"));

        // Accumulation register ОстаткиТоваров
        Write(dir, "AccumulationRegisters/ОстаткиТоваров.xml", Md("AccumulationRegister",
            "\t\t\t<Name>ОстаткиТоваров</Name>\r\n" + Syn("Остатки товаров") + "\t\t\t<Comment/>\r\n" +
            "\t\t\t<RegisterType>Balance</RegisterType>\r\n\t\t\t<EnableTotalsSplitting>true</EnableTotalsSplitting>\r\n",
            Attr("Resource", "Количество", "Количество", NumType(15, 3)) +
            Attr("Dimension", "Номенклатура", "Номенклатура", RefType("cfg:CatalogRef.Номенклатура"))));

        // Common module ОбщегоНазначенияСервер
        Write(dir, "CommonModules/ОбщегоНазначенияСервер.xml", Md("CommonModule",
            "\t\t\t<Name>ОбщегоНазначенияСервер</Name>\r\n" + Syn("Общего назначения (сервер)") + "\t\t\t<Comment/>\r\n" +
            "\t\t\t<Global>false</Global>\r\n\t\t\t<ClientManagedApplication>false</ClientManagedApplication>\r\n" +
            "\t\t\t<Server>true</Server>\r\n\t\t\t<ExternalConnection>false</ExternalConnection>\r\n" +
            "\t\t\t<ClientOrdinaryApplication>false</ClientOrdinaryApplication>\r\n\t\t\t<ServerCall>true</ServerCall>\r\n" +
            "\t\t\t<Privileged>false</Privileged>\r\n\t\t\t<ReturnValuesReuse>DontUse</ReturnValuesReuse>\r\n",
            null));
        Write(dir, "CommonModules/ОбщегоНазначенияСервер/Ext/Module.bsl", Bsl(
            "#Область ПрограммныйИнтерфейс",
            "",
            "// Возвращает значение реквизита, прочитанного из информационной базы по ссылке на объект.",
            "//",
            "// Параметры:",
            "//  Ссылка       - ЛюбаяСсылка - объект, значение реквизита которого необходимо получить.",
            "//  ИмяРеквизита - Строка      - имя получаемого реквизита.",
            "//",
            "// Возвращаемое значение:",
            "//  Произвольный - значение прочитанного реквизита.",
            "//",
            "Функция ЗначениеРеквизитаОбъекта(Ссылка,",
            "\t\tИмяРеквизита) Экспорт",
            "\tЗапрос = Новый Запрос(\"ВЫБРАТЬ ПЕРВЫЕ 1 * ИЗ Справочник.Номенклатура\");",
            "\tПроверитьИмяРеквизита(ИмяРеквизита);",
            "\tВыборка = Запрос.Выполнить().Выбрать();",
            "\tВозврат ?(Выборка.Следующий(), Выборка[ИмяРеквизита], Неопределено);",
            "КонецФункции",
            "",
            "#КонецОбласти",
            "",
            "#Область СлужебныеПроцедурыИФункции",
            "",
            "Процедура ПроверитьИмяРеквизита(ИмяРеквизита)",
            "\tЕсли ПустаяСтрока(ИмяРеквизита) Тогда",
            "\t\tВызватьИсключение \"Не указано имя реквизита\";",
            "\tКонецЕсли;",
            "КонецПроцедуры",
            "",
            "#КонецОбласти"));

        return dir;
    }

    // ------------------------------------------------------------------ builders

    private static string Md(string tag, string props, string? childObjects)
    {
        var sb = new StringBuilder(Header);
        sb.Append("<MetaDataObject xmlns=\"http://v8.1c.ru/8.3/MDClasses\" ").Append(NsAttrs).Append(">\r\n");
        sb.Append('\t').Append('<').Append(tag).Append(" uuid=\"").Append(Guid.NewGuid()).Append("\">\r\n");
        if (tag != "Configuration" && tag != "Form" && tag != "DefinedType" && tag != "CommonModule")
            sb.Append("\t\t<InternalInfo>\r\n\t\t\t<xr:GeneratedType name=\"").Append(tag).Append("Manager.")
              .Append(NameOf(props)).Append("\" category=\"Manager\">\r\n\t\t\t\t<xr:TypeId>").Append(Guid.NewGuid())
              .Append("</xr:TypeId>\r\n\t\t\t\t<xr:ValueId>").Append(Guid.NewGuid())
              .Append("</xr:ValueId>\r\n\t\t\t</xr:GeneratedType>\r\n\t\t</InternalInfo>\r\n");
        sb.Append("\t\t<Properties>\r\n").Append(props).Append("\t\t</Properties>\r\n");
        if (childObjects != null)
            sb.Append(childObjects.Length == 0 ? "\t\t<ChildObjects/>\r\n" : "\t\t<ChildObjects>\r\n" + childObjects + "\t\t</ChildObjects>\r\n");
        sb.Append("\t</").Append(tag).Append(">\r\n</MetaDataObject>");
        return sb.ToString();
    }

    private static string NameOf(string props)
    {
        int a = props.IndexOf("<Name>", StringComparison.Ordinal) + 6;
        int b = props.IndexOf("</Name>", StringComparison.Ordinal);
        return a >= 6 && b > a ? props.Substring(a, b - a) : "";
    }

    private static string Syn(string text, int indent = 3)
    {
        string t = new('\t', indent);
        return $"{t}<Synonym>\r\n{t}\t<v8:item>\r\n{t}\t\t<v8:lang>ru</v8:lang>\r\n{t}\t\t<v8:content>{text}</v8:content>\r\n{t}\t</v8:item>\r\n{t}</Synonym>\r\n";
    }

    private static string StrType(int length) =>
        "\t\t\t<Type>\r\n\t\t\t\t<v8:Type>xs:string</v8:Type>\r\n\t\t\t\t<v8:StringQualifiers>\r\n" +
        $"\t\t\t\t\t<v8:Length>{length}</v8:Length>\r\n\t\t\t\t\t<v8:AllowedLength>Variable</v8:AllowedLength>\r\n" +
        "\t\t\t\t</v8:StringQualifiers>\r\n\t\t\t</Type>\r\n";

    private static string NumType(int digits, int fraction) =>
        "\t\t\t<Type>\r\n\t\t\t\t<v8:Type>xs:decimal</v8:Type>\r\n\t\t\t\t<v8:NumberQualifiers>\r\n" +
        $"\t\t\t\t\t<v8:Digits>{digits}</v8:Digits>\r\n\t\t\t\t\t<v8:FractionDigits>{fraction}</v8:FractionDigits>\r\n" +
        "\t\t\t\t\t<v8:AllowedSign>Any</v8:AllowedSign>\r\n\t\t\t\t</v8:NumberQualifiers>\r\n\t\t\t</Type>\r\n";

    private static string RefType(string type) =>
        $"\t\t\t<Type>\r\n\t\t\t\t<v8:Type>{type}</v8:Type>\r\n\t\t\t</Type>\r\n";

    private static string Attr(string tag, string name, string synonym, string type, int indent = 3)
    {
        string t = new('\t', indent);
        return $"{t}<{tag} uuid=\"{Guid.NewGuid()}\">\r\n{t}\t<Properties>\r\n{t}\t\t<Name>{name}</Name>\r\n" +
               Syn(synonym, indent + 2) + $"{t}\t\t<Comment/>\r\n" + type +
               $"{t}\t\t<PasswordMode>false</PasswordMode>\r\n{t}\t\t<Format/>\r\n{t}\t\t<ToolTip/>\r\n" +
               $"{t}\t\t<FillChecking>DontCheck</FillChecking>\r\n{t}\t\t<Indexing>DontIndex</Indexing>\r\n" +
               $"{t}\t</Properties>\r\n{t}</{tag}>\r\n";
    }

    private static string Tabular(string name, string synonym, string attributes) =>
        $"\t\t\t<TabularSection uuid=\"{Guid.NewGuid()}\">\r\n\t\t\t\t<InternalInfo>\r\n" +
        $"\t\t\t\t\t<xr:GeneratedType name=\"TabularSection.{name}\" category=\"TabularSection\">\r\n" +
        $"\t\t\t\t\t\t<xr:TypeId>{Guid.NewGuid()}</xr:TypeId>\r\n\t\t\t\t\t\t<xr:ValueId>{Guid.NewGuid()}</xr:ValueId>\r\n" +
        "\t\t\t\t\t</xr:GeneratedType>\r\n\t\t\t\t</InternalInfo>\r\n\t\t\t\t<Properties>\r\n" +
        $"\t\t\t\t\t<Name>{name}</Name>\r\n" + Syn(synonym, 5) + "\t\t\t\t\t<Comment/>\r\n\t\t\t\t\t<ToolTip/>\r\n" +
        "\t\t\t\t\t<FillChecking>DontCheck</FillChecking>\r\n\t\t\t\t</Properties>\r\n" +
        "\t\t\t\t<ChildObjects>\r\n" + attributes + "\t\t\t\t</ChildObjects>\r\n\t\t\t</TabularSection>\r\n";

    private static string EnumValue(string name, string synonym) =>
        $"\t\t\t<EnumValue uuid=\"{Guid.NewGuid()}\">\r\n\t\t\t\t<Properties>\r\n\t\t\t\t\t<Name>{name}</Name>\r\n" +
        Syn(synonym, 5) + "\t\t\t\t\t<Comment/>\r\n\t\t\t\t</Properties>\r\n\t\t\t</EnumValue>\r\n";

    private static string Bsl(params string[] lines) => string.Join("\r\n", lines) + "\r\n";

    private static void Write(string root, string relative, string content)
    {
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, Utf8Bom);
    }

    // Record form of an information register: main attribute is a record manager; a value table without columns.
    private static readonly string PriceRecordForm = Header +
        "<Form xmlns=\"http://v8.1c.ru/8.3/xcf/logform\" " + NsAttrs + ">\r\n" +
        "\t<AutoCommandBar name=\"ФормаКоманднаяПанель\" id=\"-1\"/>\r\n" +
        "\t<Attributes>\r\n" +
        "\t\t<Attribute name=\"Запись\" id=\"1\">\r\n" +
        "\t\t\t<Type>\r\n\t\t\t\t<v8:Type>cfg:InformationRegisterRecordManager.ЦеныНоменклатуры</v8:Type>\r\n\t\t\t</Type>\r\n" +
        "\t\t\t<MainAttribute>true</MainAttribute>\r\n\t\t\t<SavedData>true</SavedData>\r\n" +
        "\t\t</Attribute>\r\n" +
        "\t\t<Attribute name=\"Таблица\" id=\"2\">\r\n" +
        "\t\t\t<Type>\r\n\t\t\t\t<v8:Type>v8:ValueTable</v8:Type>\r\n\t\t\t</Type>\r\n" +
        "\t\t</Attribute>\r\n" +
        "\t</Attributes>\r\n" +
        "</Form>";

    private static readonly string NomenclatureForm = Header +
        "<Form xmlns=\"http://v8.1c.ru/8.3/xcf/logform\" " + NsAttrs + ">\r\n" +
        "\t<WindowOpeningMode>LockOwnerWindow</WindowOpeningMode>\r\n" +
        "\t<AutoCommandBar name=\"ФормаКоманднаяПанель\" id=\"-1\"/>\r\n" +
        "\t<Events>\r\n\t\t<Event name=\"OnCreateAtServer\">ПриСозданииНаСервере</Event>\r\n\t</Events>\r\n" +
        "\t<ChildItems>\r\n" +
        "\t\t<InputField name=\"Наименование\" id=\"1\">\r\n\t\t\t<DataPath>Объект.Description</DataPath>\r\n" +
        "\t\t\t<ContextMenu name=\"НаименованиеКонтекстноеМеню\" id=\"2\"/>\r\n" +
        "\t\t\t<ExtendedTooltip name=\"НаименованиеРасширеннаяПодсказка\" id=\"3\"/>\r\n\t\t</InputField>\r\n" +
        "\t\t<InputField name=\"Артикул\" id=\"4\">\r\n\t\t\t<DataPath>Объект.Артикул</DataPath>\r\n" +
        "\t\t\t<ContextMenu name=\"АртикулКонтекстноеМеню\" id=\"5\"/>\r\n" +
        "\t\t\t<ExtendedTooltip name=\"АртикулРасширеннаяПодсказка\" id=\"6\"/>\r\n" +
        "\t\t\t<Events>\r\n\t\t\t\t<Event name=\"OnChange\">АртикулПриИзменении</Event>\r\n\t\t\t</Events>\r\n\t\t</InputField>\r\n" +
        "\t\t<Table name=\"ДополнительныеРеквизиты\" id=\"7\">\r\n" +
        "\t\t\t<Representation>List</Representation>\r\n\t\t\t<DataPath>Объект.ДополнительныеРеквизиты</DataPath>\r\n" +
        "\t\t\t<ContextMenu name=\"ДополнительныеРеквизитыКонтекстноеМеню\" id=\"8\"/>\r\n" +
        "\t\t\t<AutoCommandBar name=\"ДополнительныеРеквизитыКоманднаяПанель\" id=\"9\"/>\r\n" +
        "\t\t\t<ExtendedTooltip name=\"ДополнительныеРеквизитыРасширеннаяПодсказка\" id=\"10\"/>\r\n" +
        "\t\t\t<ChildItems>\r\n" +
        "\t\t\t\t<InputField name=\"ДополнительныеРеквизитыСвойство\" id=\"11\">\r\n" +
        "\t\t\t\t\t<DataPath>Объект.ДополнительныеРеквизиты.Свойство</DataPath>\r\n" +
        "\t\t\t\t\t<ContextMenu name=\"ДополнительныеРеквизитыСвойствоКонтекстноеМеню\" id=\"12\"/>\r\n" +
        "\t\t\t\t\t<ExtendedTooltip name=\"ДополнительныеРеквизитыСвойствоРасширеннаяПодсказка\" id=\"13\"/>\r\n" +
        "\t\t\t\t</InputField>\r\n" +
        "\t\t\t\t<InputField name=\"ДополнительныеРеквизитыЗначение\" id=\"14\">\r\n" +
        "\t\t\t\t\t<DataPath>Объект.ДополнительныеРеквизиты.Значение</DataPath>\r\n" +
        "\t\t\t\t\t<ContextMenu name=\"ДополнительныеРеквизитыЗначениеКонтекстноеМеню\" id=\"15\"/>\r\n" +
        "\t\t\t\t\t<ExtendedTooltip name=\"ДополнительныеРеквизитыЗначениеРасширеннаяПодсказка\" id=\"16\"/>\r\n" +
        "\t\t\t\t</InputField>\r\n" +
        "\t\t\t</ChildItems>\r\n\t\t</Table>\r\n" +
        "\t</ChildItems>\r\n" +
        "\t<Attributes>\r\n" +
        "\t\t<Attribute name=\"Объект\" id=\"1\">\r\n" +
        "\t\t\t<Type>\r\n\t\t\t\t<v8:Type>cfg:CatalogObject.Номенклатура</v8:Type>\r\n\t\t\t</Type>\r\n" +
        "\t\t\t<MainAttribute>true</MainAttribute>\r\n\t\t\t<SavedData>true</SavedData>\r\n" +
        "\t\t</Attribute>\r\n" +
        "\t\t<Attribute name=\"ИсторияЦен\" id=\"2\">\r\n" +
        "\t\t\t<Title>\r\n\t\t\t\t<v8:item>\r\n\t\t\t\t\t<v8:lang>ru</v8:lang>\r\n\t\t\t\t\t<v8:content>История цен</v8:content>\r\n\t\t\t\t</v8:item>\r\n\t\t\t</Title>\r\n" +
        "\t\t\t<Type>\r\n\t\t\t\t<v8:Type>v8:ValueTable</v8:Type>\r\n\t\t\t</Type>\r\n" +
        "\t\t\t<Columns>\r\n" +
        "\t\t\t\t<Column name=\"Период\" id=\"1\">\r\n\t\t\t\t\t<Type>\r\n\t\t\t\t\t\t<v8:Type>xs:dateTime</v8:Type>\r\n" +
        "\t\t\t\t\t\t<v8:DateQualifiers>\r\n\t\t\t\t\t\t\t<v8:DateFractions>Date</v8:DateFractions>\r\n\t\t\t\t\t\t</v8:DateQualifiers>\r\n" +
        "\t\t\t\t\t</Type>\r\n\t\t\t\t</Column>\r\n" +
        "\t\t\t\t<Column name=\"Цена\" id=\"2\">\r\n\t\t\t\t\t<Type>\r\n\t\t\t\t\t\t<v8:Type>xs:decimal</v8:Type>\r\n" +
        "\t\t\t\t\t\t<v8:NumberQualifiers>\r\n\t\t\t\t\t\t\t<v8:Digits>15</v8:Digits>\r\n\t\t\t\t\t\t\t<v8:FractionDigits>2</v8:FractionDigits>\r\n" +
        "\t\t\t\t\t\t\t<v8:AllowedSign>Any</v8:AllowedSign>\r\n\t\t\t\t\t\t</v8:NumberQualifiers>\r\n" +
        "\t\t\t\t\t</Type>\r\n\t\t\t\t</Column>\r\n" +
        "\t\t\t</Columns>\r\n\t\t</Attribute>\r\n" +
        "\t</Attributes>\r\n" +
        "</Form>";
}
