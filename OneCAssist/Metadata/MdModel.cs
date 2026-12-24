using System;
using System.Collections.Generic;

namespace OneCAssist.Metadata;

/// <summary>Kinds of configuration objects read from a hierarchical XML dump.</summary>
internal enum MdKind
{
    Catalog, Document, Enum, Constant, InformationRegister, AccumulationRegister, AccountingRegister,
    ChartOfCharacteristicTypes, ChartOfAccounts, ExchangePlan, BusinessProcess, Task, DataProcessor, Report,
    CommonModule, DocumentJournal,
}

/// <summary>Attribute / dimension / resource / form attribute / column. Types are normalized to 1C names.</summary>
internal sealed class MdAttribute
{
    public string Name = "", Synonym = "", Comment = "";
    public List<string> Types = new();
    public override string ToString() => $"{Name}: {string.Join(", ", Types)}";
}

internal sealed class MdTabular
{
    public string Name = "", Synonym = "";
    public List<MdAttribute> Attributes = new();
}

/// <summary>Procedure or function header found in a .bsl file of the dump.</summary>
internal sealed class MdMethod
{
    public string Name = "", ParamsText = "", DocComment = "";
    public bool IsFunction, Async;
    public int Line; // 1-based
    public override string ToString() => $"{Name}({ParamsText})";
}

/// <summary>Form item. Kind is the XML tag of the item (Table, InputField, Button, UsualGroup...).</summary>
internal sealed class MdFormItem
{
    public string Name = "", Kind = "", DataPath = "";
}

internal sealed class MdForm
{
    public string Name = "";
    public string? ModulePath;                              // absolute path to the form Module.bsl
    public List<MdAttribute> Attributes = new();            // form attributes (incl. "Объект")
    public List<MdFormItem> Items = new();                  // all form items (ChildItems, recursively)
    public Dictionary<string, List<MdAttribute>> AttributeColumns = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed class MdObject
{
    public MdKind Kind;
    public string Name = "", Synonym = "", Comment = "";
    public List<MdAttribute> Attributes = new(), Dimensions = new(), Resources = new();
    public List<MdTabular> TabularSections = new();
    public List<string> RegisterRecords = new();
    public List<string> EnumValues = new();                 // enum values; predefined items for charts
    public List<MdForm> Forms = new();
    public string? ObjectModulePath, ManagerModulePath, ModulePath;
    public List<MdMethod> ExportMethods = new();            // export methods of manager module / common module
    public bool Server, Client, ServerCall, Global;         // common module flags; Client: managed or ordinary
    public bool OrdinaryClient;                             // the thick client has the server's functions too
    public string Periodicity = "";                         // information register periodicity
    public bool RecorderSubordinate;                        // information register: WriteMode = RecorderSubordinate
    public string RegisterType = "";                        // accumulation register: Balance / Turnovers
    public override string ToString() => $"{Kind}.{Name}";
}
