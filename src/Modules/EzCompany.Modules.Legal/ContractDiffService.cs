using DiffPlex;
using DiffPlex.DiffBuilder;
using DiffPlex.DiffBuilder.Model;

namespace EzCompany.Modules.Legal;

public enum ContractDiffKind
{
    Unchanged = 0,
    Added = 1,
    Deleted = 2,
    Modified = 3
}

public sealed record SideBySideDiffLine(
    int Index,
    int? OldLineNumber,
    string OldText,
    int? NewLineNumber,
    string NewText,
    ContractDiffKind Kind);

public sealed record InlineDiffLine(
    int Index,
    string Prefix,
    string Text,
    ContractDiffKind Kind);

public enum ContractCompareStatus
{
    Matched = 0,
    Different = 1,
    MissingInLeft = 2,
    MissingInRight = 3
}

public sealed record DiffTextSegment(string Text, bool IsEmphasized);

public sealed record ContractCompareRow(
    int RowIndex,
    int? LeftLineNumber,
    string LeftText,
    int? RightLineNumber,
    string RightText,
    ContractCompareStatus Status,
    IReadOnlyList<DiffTextSegment> LeftSegments,
    IReadOnlyList<DiffTextSegment> RightSegments)
{
    public string StatusBadge => Status switch
    {
        ContractCompareStatus.Matched => "Giống",
        ContractCompareStatus.Different => "Khác",
        ContractCompareStatus.MissingInLeft => "Thiếu trái",
        ContractCompareStatus.MissingInRight => "Thiếu phải",
        _ => string.Empty
    };
}

public sealed record ContractStudioDiffResult(
    IReadOnlyList<ContractCompareRow> Rows,
    IReadOnlyList<int> ChangeIndices,
    int MatchedCount,
    int DifferentCount,
    int MissingCount);

public sealed record ContractDiffResult(
    IReadOnlyList<SideBySideDiffLine> SideBySideLines,
    IReadOnlyList<InlineDiffLine> InlineLines,
    IReadOnlyList<int> SideBySideChangeIndices,
    IReadOnlyList<int> InlineChangeIndices,
    int AddedCount,
    int DeletedCount,
    int ModifiedCount);

public sealed class ContractDiffService
{
    private readonly DocxTextExtractor _extractor;

    public ContractDiffService(DocxTextExtractor extractor)
    {
        _extractor = extractor;
    }

    public ContractDiffResult CompareDocxFiles(string originalPath, string revisedPath)
    {
        string oldText = _extractor.ExtractJoinedText(originalPath);
        string newText = _extractor.ExtractJoinedText(revisedPath);
        return CompareTexts(oldText, newText);
    }

    public ContractDiffResult CompareTexts(string oldText, string newText)
    {
        var differ = new Differ();
        SideBySideDiffModel sbsModel = new SideBySideDiffBuilder(differ).BuildDiffModel(oldText, newText);
        DiffPaneModel inlineModel = new InlineDiffBuilder(differ).BuildDiffModel(oldText, newText);

        var sideBySide = new List<SideBySideDiffLine>();
        var sbsChanges = new List<int>();
        int added = 0;
        int deleted = 0;
        int modified = 0;

        int maxCount = Math.Max(sbsModel.OldText.Lines.Count, sbsModel.NewText.Lines.Count);
        for (int i = 0; i < maxCount; i++)
        {
            DiffPiece? oldPiece = i < sbsModel.OldText.Lines.Count ? sbsModel.OldText.Lines[i] : null;
            DiffPiece? newPiece = i < sbsModel.NewText.Lines.Count ? sbsModel.NewText.Lines[i] : null;

            ContractDiffKind kind = ResolveSideBySideKind(oldPiece?.Type, newPiece?.Type);
            switch (kind)
            {
                case ContractDiffKind.Added:
                    added++;
                    sbsChanges.Add(i);
                    break;
                case ContractDiffKind.Deleted:
                    deleted++;
                    sbsChanges.Add(i);
                    break;
                case ContractDiffKind.Modified:
                    modified++;
                    sbsChanges.Add(i);
                    break;
            }

            sideBySide.Add(new SideBySideDiffLine(
                i,
                oldPiece?.Position,
                oldPiece?.Text ?? string.Empty,
                newPiece?.Position,
                newPiece?.Text ?? string.Empty,
                kind));
        }

        var inlineLines = new List<InlineDiffLine>();
        var inlineChanges = new List<int>();
        for (int i = 0; i < inlineModel.Lines.Count; i++)
        {
            DiffPiece piece = inlineModel.Lines[i];
            (string prefix, ContractDiffKind kind) = piece.Type switch
            {
                ChangeType.Inserted => ("+", ContractDiffKind.Added),
                ChangeType.Deleted => ("-", ContractDiffKind.Deleted),
                ChangeType.Modified => ("~", ContractDiffKind.Modified),
                _ => (" ", ContractDiffKind.Unchanged)
            };

            if (kind != ContractDiffKind.Unchanged)
            {
                inlineChanges.Add(i);
            }

            inlineLines.Add(new InlineDiffLine(i, prefix, piece.Text ?? string.Empty, kind));
        }

        return new ContractDiffResult(sideBySide, inlineLines, sbsChanges, inlineChanges, added, deleted, modified);
    }

    /// <summary>
    /// Lightroom-style 3-color side-by-side comparison:
    /// Green (<see cref="ContractCompareStatus.Matched"/>),
    /// Red (<see cref="ContractCompareStatus.Different"/> with word-level segments),
    /// Yellow (<see cref="ContractCompareStatus.MissingInLeft"/> / <see cref="ContractCompareStatus.MissingInRight"/>).
    /// </summary>
    public ContractStudioDiffResult CompareForStudio(string leftText, string rightText)
    {
        string normalizedLeft = (leftText ?? string.Empty).Replace("\r\n", "\n");
        string normalizedRight = (rightText ?? string.Empty).Replace("\r\n", "\n");

        var differ = new Differ();
        SideBySideDiffModel sbs = new SideBySideDiffBuilder(differ).BuildDiffModel(normalizedLeft, normalizedRight);

        var rows = new List<ContractCompareRow>();
        var changeIndices = new List<int>();
        int matched = 0;
        int different = 0;
        int missing = 0;

        int maxCount = Math.Max(sbs.OldText.Lines.Count, sbs.NewText.Lines.Count);
        for (int i = 0; i < maxCount; i++)
        {
            DiffPiece? oldPiece = i < sbs.OldText.Lines.Count ? sbs.OldText.Lines[i] : null;
            DiffPiece? newPiece = i < sbs.NewText.Lines.Count ? sbs.NewText.Lines[i] : null;

            ContractCompareStatus status = ResolveStudioStatus(oldPiece?.Type, newPiece?.Type);
            switch (status)
            {
                case ContractCompareStatus.Matched:
                    matched++;
                    break;
                case ContractCompareStatus.Different:
                    different++;
                    changeIndices.Add(i);
                    break;
                case ContractCompareStatus.MissingInLeft:
                case ContractCompareStatus.MissingInRight:
                    missing++;
                    changeIndices.Add(i);
                    break;
            }

            IReadOnlyList<DiffTextSegment> leftSegments = BuildSegments(oldPiece, status == ContractCompareStatus.Different);
            IReadOnlyList<DiffTextSegment> rightSegments = BuildSegments(newPiece, status == ContractCompareStatus.Different);

            rows.Add(new ContractCompareRow(
                i,
                oldPiece?.Position,
                oldPiece?.Text ?? string.Empty,
                newPiece?.Position,
                newPiece?.Text ?? string.Empty,
                status,
                leftSegments,
                rightSegments));
        }

        return new ContractStudioDiffResult(rows, changeIndices, matched, different, missing);
    }

    private static ContractCompareStatus ResolveStudioStatus(ChangeType? oldType, ChangeType? newType)
    {
        if (oldType == ChangeType.Modified || newType == ChangeType.Modified)
        {
            return ContractCompareStatus.Different;
        }

        if (oldType == ChangeType.Deleted && (newType is null or ChangeType.Imaginary))
        {
            return ContractCompareStatus.MissingInRight;
        }

        if ((oldType is null or ChangeType.Imaginary) && newType == ChangeType.Inserted)
        {
            return ContractCompareStatus.MissingInLeft;
        }

        if (oldType == ChangeType.Deleted || newType == ChangeType.Inserted)
        {
            return ContractCompareStatus.Different;
        }

        return ContractCompareStatus.Matched;
    }

    private static IReadOnlyList<DiffTextSegment> BuildSegments(DiffPiece? piece, bool includeWordHighlights)
    {
        if (piece is null || string.IsNullOrEmpty(piece.Text))
        {
            return [];
        }

        if (includeWordHighlights && piece.SubPieces is { Count: > 0 })
        {
            var segments = new List<DiffTextSegment>(piece.SubPieces.Count);
            foreach (DiffPiece sub in piece.SubPieces)
            {
                if (string.IsNullOrEmpty(sub.Text))
                {
                    continue;
                }

                bool emphasized = sub.Type is ChangeType.Deleted or ChangeType.Inserted or ChangeType.Modified;
                segments.Add(new DiffTextSegment(sub.Text, emphasized));
            }

            if (segments.Count > 0)
            {
                return segments;
            }
        }

        return [new DiffTextSegment(piece.Text, false)];
    }

    private static ContractDiffKind ResolveSideBySideKind(ChangeType? oldType, ChangeType? newType)
    {
        if (oldType == ChangeType.Modified || newType == ChangeType.Modified)
        {
            return ContractDiffKind.Modified;
        }

        if (oldType == ChangeType.Deleted && (newType is null or ChangeType.Imaginary))
        {
            return ContractDiffKind.Deleted;
        }

        if ((oldType is null or ChangeType.Imaginary) && newType == ChangeType.Inserted)
        {
            return ContractDiffKind.Added;
        }

        if (oldType == ChangeType.Deleted || newType == ChangeType.Inserted)
        {
            return ContractDiffKind.Modified;
        }

        return ContractDiffKind.Unchanged;
    }
}
