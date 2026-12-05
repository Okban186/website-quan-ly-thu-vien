using Markdig;

namespace WebsiteQuanLyThuVien.Common;

public static class SafeMarkDownRerender
{
    private static readonly MarkdownPipeline SafePipeline = new MarkdownPipelineBuilder()
        .DisableHtml()
        .UseAdvancedExtensions()
        .Build();

    public static string ToSafeHtml(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return string.Empty;
        return Markdown.ToHtml(markdown, SafePipeline);
    }

    public static string ToPlainText(string? markdown, int maxLength = 180)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return string.Empty;

        var plain = Markdown.ToPlainText(markdown, SafePipeline)
            .Replace("\r", " ")
            .Replace("\n", " ")
            .Trim();

        while (plain.Contains("  ", StringComparison.Ordinal))
        {
            plain = plain.Replace("  ", " ", StringComparison.Ordinal);
        }

        return plain.Length <= maxLength ? plain : plain[..maxLength].TrimEnd() + "...";
    }
}