using System;
using System.Drawing;
using System.Windows.Automation.Text;
using OneCAssist.Completion;

namespace OneCAssist;

internal sealed partial class Assistant
{
    private bool _checkedUnusedLocals;

    internal static string? LocalTypeNote(ModuleModel model, int line, int column)
    {
        string code = model.CodeLine(line);
        if (column < 0 || column > code.Length) return null;
        while (column > 0 && CodeContext.IsIdentChar(code[column - 1])) column--;
        if (!model.Bindings.TryGetValue((line, column), out var binding)) return null;
        var symbol = binding.Symbol;
        if (symbol.Method == null) return null;
        var fact = model.FlowAt(symbol.Method, line, column + (binding.Write ? 1 : 0))?.Get(symbol);
        return fact is { State: ModuleModel.Certainty.Known, Type.Name: { Length: > 0 } name }
            ? $"{symbol.Name}  ·  {name}" : null;
    }

    // Measure the real token relative to the collapsed selection, including tab stops.
    // Wrapped, folded and stale ranges are skipped rather than guessed.
    private static Rectangle ProblemBounds(EditorSnapshot snap, string text, int column, int problemColumn)
    {
        if (text.Length == 0 || problemColumn < 0 || problemColumn > text.Length || snap.CaretRect.IsEmpty)
            return Rectangle.Empty;
        try
        {
            int start = Math.Min(problemColumn, text.Length - 1);
            int end = start + 1;
            while (end < text.Length && CodeContext.IsIdentChar(text[end]) && CodeContext.IsIdentChar(text[start])) end++;
            var selection = snap.Pattern.GetSelection();
            if (selection.Length != 1) return Rectangle.Empty;
            var token = selection[0].Clone();
            if (token.CompareEndpoints(TextPatternRangeEndpoint.Start, token, TextPatternRangeEndpoint.End) != 0)
                return Rectangle.Empty;
            if (start < column)
                token.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, start - column);
            token.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, end - column);
            if (start > column)
                token.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, start - column);
            if (token.GetText(-1) != text[start..end]) return Rectangle.Empty;
            var bounds = token.GetBoundingRectangles();
            if (bounds.Length != 1 || bounds[0].Width < 1 || Math.Abs(bounds[0].Top - snap.CaretRect.Top) > 2)
                return Rectangle.Empty;
            return new Rectangle((int)bounds[0].Left, (int)bounds[0].Bottom - 2, (int)bounds[0].Width, 2);
        }
        catch (Exception ex) { Log.Debug("Подчёркивание: " + ex.Message); return Rectangle.Empty; }
    }
}
