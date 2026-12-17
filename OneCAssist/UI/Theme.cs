using System.Collections.Generic;
using System.Drawing;
using OneCAssist.Completion;

namespace OneCAssist.UI;

internal sealed class Theme
{
    public string Name = "";
    public Color Back, Border, Text, SelBack, SelText, Match, Muted;
    public Color DocBack, DocTitle, DocText, DocMuted, CodeBack, CodeText;
    public Color Keyword, Function, Type, Method, Variable, Property, Field;

    public Color IconColor(CandidateKind k) => k switch
    {
        CandidateKind.Keyword or CandidateKind.Annotation or CandidateKind.Preprocessor => Keyword,
        CandidateKind.GlobalFunction => Function,
        CandidateKind.Type => Type,
        CandidateKind.Method or CandidateKind.TypeMethod => Method,
        CandidateKind.GlobalProperty or CandidateKind.TypeProperty => Property,
        CandidateKind.Field or CandidateKind.QueryField => Field,
        CandidateKind.QueryKeyword or CandidateKind.Snippet => Keyword,
        CandidateKind.Metadata or CandidateKind.QueryTable => Type,
        CandidateKind.Error => Color.FromArgb(0xE0, 0x4F, 0x4F),
        CandidateKind.Warning => Color.FromArgb(0xE5, 0xA5, 0x2B),
        CandidateKind.Hint => Color.FromArgb(0x4A, 0x9A, 0xD9),
        _ => Variable,
    };

    public static string IconLetter(CandidateKind k) => k switch
    {
        CandidateKind.Keyword => "K",
        CandidateKind.Annotation => "&",
        CandidateKind.Preprocessor => "#",
        CandidateKind.GlobalFunction => "ƒ",
        CandidateKind.GlobalProperty => "G",
        CandidateKind.Type => "T",
        CandidateKind.Method => "m",
        CandidateKind.TypeMethod => "m",
        CandidateKind.TypeProperty => "p",
        CandidateKind.ModuleVar => "V",
        CandidateKind.Param => "a",
        CandidateKind.Local => "v",
        CandidateKind.Loop => "i",
        CandidateKind.Field => "f",
        CandidateKind.QueryField => "q",
        CandidateKind.Extra => "d",
        CandidateKind.Metadata => "M",
        CandidateKind.Snippet => "⌁",
        CandidateKind.QueryKeyword => "K",
        CandidateKind.QueryTable => "▦",
        CandidateKind.Error or CandidateKind.Warning => "!",
        CandidateKind.Hint => "?",
        _ => "w",
    };

    private static Color H(string hex) => ColorTranslator.FromHtml(hex);

    public static readonly List<Theme> All = new()
    {
        new Theme
        {
            Name = "Тёмная (VS Code)",
            Back = H("#252526"), Border = H("#454545"), Text = H("#D4D4D4"), SelBack = H("#04395E"), SelText = H("#FFFFFF"),
            Match = H("#2AAAFF"), Muted = H("#8B8B8B"),
            DocBack = H("#252526"), DocTitle = H("#E8E8E8"), DocText = H("#CCCCCC"), DocMuted = H("#8B8B8B"), CodeBack = H("#1E1E1E"), CodeText = H("#CE9178"),
            Keyword = H("#569CD6"), Function = H("#DCDCAA"), Type = H("#4EC9B0"), Method = H("#C586C0"), Variable = H("#9CDCFE"), Property = H("#75BEFF"), Field = H("#B5CEA8"),
        },
        new Theme
        {
            Name = "Darcula (Rider)",
            Back = H("#2B2D30"), Border = H("#43454A"), Text = H("#DFE1E5"), SelBack = H("#2E436E"), SelText = H("#FFFFFF"),
            Match = H("#57A8F5"), Muted = H("#868A91"),
            DocBack = H("#2B2D30"), DocTitle = H("#DFE1E5"), DocText = H("#BCBEC4"), DocMuted = H("#868A91"), CodeBack = H("#1E1F22"), CodeText = H("#6AAB73"),
            Keyword = H("#CF8E6D"), Function = H("#56A8F5"), Type = H("#2FBAA3"), Method = H("#56A8F5"), Variable = H("#C77DBB"), Property = H("#C77DBB"), Field = H("#C77DBB"),
        },
        new Theme
        {
            Name = "Светлая (Rider Light)",
            Back = H("#FFFFFF"), Border = H("#C9CCD6"), Text = H("#080808"), SelBack = H("#D5E1FF"), SelText = H("#000000"),
            Match = H("#2154D9"), Muted = H("#818594"),
            DocBack = H("#F7F8FA"), DocTitle = H("#080808"), DocText = H("#202020"), DocMuted = H("#818594"), CodeBack = H("#EBECF0"), CodeText = H("#067D17"),
            Keyword = H("#0033B3"), Function = H("#00627A"), Type = H("#008080"), Method = H("#00627A"), Variable = H("#871094"), Property = H("#871094"), Field = H("#067D17"),
        },
        new Theme
        {
            Name = "Классическая 1С",
            Back = H("#FFFFFF"), Border = H("#A0A0A0"), Text = H("#000000"), SelBack = H("#FBEC88"), SelText = H("#000000"),
            Match = H("#FF0000"), Muted = H("#7F7F7F"),
            DocBack = H("#FFFFE1"), DocTitle = H("#000000"), DocText = H("#000000"), DocMuted = H("#7F7F7F"), CodeBack = H("#F4F4F4"), CodeText = H("#0000FF"),
            Keyword = H("#FF0000"), Function = H("#0000FF"), Type = H("#0000FF"), Method = H("#0000FF"), Variable = H("#0000FF"), Property = H("#0000FF"), Field = H("#008000"),
        },
        new Theme
        {
            Name = "Monokai",
            Back = H("#272822"), Border = H("#49483E"), Text = H("#F8F8F2"), SelBack = H("#49483E"), SelText = H("#F8F8F2"),
            Match = H("#E6DB74"), Muted = H("#75715E"),
            DocBack = H("#272822"), DocTitle = H("#F8F8F2"), DocText = H("#E0E0D8"), DocMuted = H("#75715E"), CodeBack = H("#1E1F1C"), CodeText = H("#E6DB74"),
            Keyword = H("#F92672"), Function = H("#A6E22E"), Type = H("#66D9EF"), Method = H("#A6E22E"), Variable = H("#FD971F"), Property = H("#AE81FF"), Field = H("#E6DB74"),
        },
        new Theme
        {
            Name = "Solarized Light",
            Back = H("#FDF6E3"), Border = H("#D3CBB7"), Text = H("#586E75"), SelBack = H("#EEE8D5"), SelText = H("#073642"),
            Match = H("#268BD2"), Muted = H("#93A1A1"),
            DocBack = H("#FDF6E3"), DocTitle = H("#073642"), DocText = H("#586E75"), DocMuted = H("#93A1A1"), CodeBack = H("#EEE8D5"), CodeText = H("#2AA198"),
            Keyword = H("#859900"), Function = H("#268BD2"), Type = H("#B58900"), Method = H("#268BD2"), Variable = H("#CB4B16"), Property = H("#6C71C4"), Field = H("#2AA198"),
        },
        new Theme
        {
            Name = "Высокий контраст",
            Back = H("#000000"), Border = H("#FFFFFF"), Text = H("#FFFFFF"), SelBack = H("#1AEBFF"), SelText = H("#000000"),
            Match = H("#FFFF00"), Muted = H("#C0C0C0"),
            DocBack = H("#000000"), DocTitle = H("#FFFFFF"), DocText = H("#FFFFFF"), DocMuted = H("#C0C0C0"), CodeBack = H("#101010"), CodeText = H("#FFFF00"),
            Keyword = H("#FFFF00"), Function = H("#00FF00"), Type = H("#00FFFF"), Method = H("#00FF00"), Variable = H("#FF80FF"), Property = H("#FF80FF"), Field = H("#FFFFFF"),
        },
        new Theme
        {
            Name = "Visual Studio · Синяя",
            Back = H("#F5F7FE"), Border = H("#8297BA"), Text = H("#1E2638"), SelBack = H("#C7DCF7"), SelText = H("#091C3B"),
            Match = H("#004FA4"), Muted = H("#526384"),
            DocBack = H("#FFFFFF"), DocTitle = H("#1A355A"), DocText = H("#263447"), DocMuted = H("#50617C"), CodeBack = H("#EAF0FA"), CodeText = H("#8C3A10"),
            Keyword = H("#294CB6"), Function = H("#733991"), Type = H("#007676"), Method = H("#793697"), Variable = H("#245593"), Property = H("#37659B"), Field = H("#176749"),
        },
        new Theme
        {
            Name = "Rider · Ночная",
            Back = H("#202331"), Border = H("#444D68"), Text = H("#E3E7F5"), SelBack = H("#453A75"), SelText = H("#FFFFFF"),
            Match = H("#8DD9FF"), Muted = H("#A5ABC4"),
            DocBack = H("#25293A"), DocTitle = H("#E6EAFE"), DocText = H("#D3D7E8"), DocMuted = H("#ABB0C7"), CodeBack = H("#171A26"), CodeText = H("#9FDEAE"),
            Keyword = H("#E79A70"), Function = H("#7FB7FF"), Type = H("#52D3C4"), Method = H("#8CAEFF"), Variable = H("#D699EF"), Property = H("#D699EF"), Field = H("#D6C185"),
        },
    };

    public static Theme ByName(string? name) => All.Find(t => t.Name == name) ?? All[0];
}
