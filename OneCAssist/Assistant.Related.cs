using System;
using System.Linq;
using OneCAssist.Completion;
using OneCAssist.Metadata;

namespace OneCAssist;

internal sealed partial class Assistant
{
    internal static MdObject? RelatedObject(ModuleModel model, MetadataIndex md, int? line, string before, string word)
    {
        if (line == null) return null;
        var context = CodeContext.Parse(before);
        if (context.InStringOrComment || !context.AfterDot || Chain.Backward(before, context.DotIndex) is not { } chain)
            return null;
        chain.Add(new Seg(word, false, false));
        var method = model.MethodAt(line);
        var flow = model.FlowAt(method, line, CaretCol(before));
        return md.ObjectByType(model.ResolveChain(chain, method, flow: flow)?.Name);
    }

    private void OpenRelated(MdObject obj, MetadataIndex md, EditorSnapshot snap, int seq)
    {
        string? target = obj.ObjectModulePath ?? obj.ManagerModulePath;
        if (target != null)
        {
            var matches = EditorReader.OpenModules(snap.Document, () => Fresh(seq))
                .Where(e => string.Equals(md.OwnerOf(e.Text)?.SourcePath, target, StringComparison.OrdinalIgnoreCase))
                .Take(2).ToList();
            if (matches.Count == 1 && !matches[0].Id.Matches(snap.Document) &&
                EditorReader.TryJump(snap.Document, matches[0], 0, () => Fresh(seq))) return;
        }
        if (!Fresh(seq) || !EditorReader.IsFocused(snap.Document)) return;
        var card = new Symbol(obj.Name, MetadataIndex.KindTitle(obj.Kind), 0, null, obj).Item().Preview!;
        PostUi(() => ShowPeek(seq, card, snap.CaretRect));
    }
}
