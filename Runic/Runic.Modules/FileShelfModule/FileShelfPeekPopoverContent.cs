using System.Globalization;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.Modules.FileShelfModule;

/// <summary>
/// Lightweight non-focus-stealing hover peek preview popover for the File Shelf Rune.
/// </summary>
public sealed class FileShelfPeekPopoverContent : IPopoverContent
{
    private const float PreferredWidthDip = 248f;
    private const float HeaderHeightDip = 22f;
    private const float RowHeightDip = 22f;
    private const int MaxPreviewItems = 4;

    private readonly IFileShelfService _fileShelfService;

    public string Id => FileShelfModule.PeekPopoverId;
    public bool RequestTemporaryFocusOnOpen => false;

    public FileShelfPeekPopoverContent(IFileShelfService fileShelfService)
    {
        ArgumentNullException.ThrowIfNull(fileShelfService);
        _fileShelfService = fileShelfService;
    }

    public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
    {
        _ = dpiScale;
        int visible = Math.Min(MaxPreviewItems, Math.Max(1, _fileShelfService.Items.Count));
        float height = HeaderHeightDip + (visible * RowHeightDip) + 6f;
        return new ModuleSize(Math.Min(maxWidthDip, PreferredWidthDip), Math.Min(maxHeightDip, height));
    }

    public void Render(IRenderContext context, RectF contentBoundsPx)
    {
        ArgumentNullException.ThrowIfNull(context);
        float dpi = context.DpiScale;
        ThemeTokens tokens = context.Tokens;
        float fontDip = Math.Max(10f, tokens.BaseFontSizeDip - 1.5f);
        float y = contentBoundsPx.Y;

        IReadOnlyList<FileShelfItem> items = _fileShelfService.Items;
        string header = items.Count > 0
            ? string.Create(CultureInfo.InvariantCulture, $"File Shelf · {items.Count}")
            : "File Shelf";
        context.DrawText(header, contentBoundsPx.X, y + (HeaderHeightDip * 0.42f * dpi), tokens.TextPrimaryHex, 0.96f, fontDip, 600, true);
        y += HeaderHeightDip * dpi;

        if (items.Count == 0)
        {
            context.DrawText("Drop files onto the bar", contentBoundsPx.X, y + (RowHeightDip * 0.5f * dpi), tokens.TextSecondaryHex, 0.72f, fontDip - 0.5f, 400, false);
            return;
        }

        int count = Math.Min(MaxPreviewItems, items.Count);
        float rowH = RowHeightDip * dpi;
        for (int i = 0; i < count; i++)
        {
            FileShelfItem item = items[i];
            float midY = y + (rowH * 0.5f);
            context.DrawCircle(contentBoundsPx.X + (4f * dpi), midY, 2.5f * dpi, item.IsDirectory ? tokens.AlertWarningHex : tokens.AccentHex, 0.90f);

            string meta = item.IsDirectory ? "Folder" : FileShelfPopoverContent.FormatFileSize(item.FileSizeBytes);
            float metaW = context.MeasureTextWidth(meta, fontDip - 1f, 400, true);
            context.DrawText(meta, contentBoundsPx.Right - metaW, midY, tokens.TextSecondaryHex, 0.65f, fontDip - 1f, 400, true);

            float maxNameW = Math.Max(32f * dpi, contentBoundsPx.Width - metaW - (20f * dpi));
            string name = FileShelfPopoverContent.ClipText(context, item.FileName, maxNameW, fontDip - 0.5f, tokens.FontWeight);
            context.DrawText(name, contentBoundsPx.X + (12f * dpi), midY, tokens.TextPrimaryHex, 0.90f, fontDip - 0.5f, tokens.FontWeight, false);
            y += rowH;
        }
    }
}
