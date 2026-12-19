using System.Collections.Generic;
using System.IO;
using System.Text;
using OpRec;

namespace OperationRecorderApp
{
    internal static class ReportExporter
    {
        // 書き込み済みのファイルは、後続のテンプレートで失敗した場合も呼び出し元に残す。
        public static void Write(ReportGenerator.Options options, bool markdown, bool html,
            List<string> markdownFiles, List<string> htmlFiles, ImageSharing sharing = null)
        {
            foreach (var (path, text) in ReportGenerator.Render(options))
            {
                if (markdown)
                {
                    File.WriteAllText(path, text, new UTF8Encoding(false));
                    markdownFiles.Add(path);
                }
                if (html) htmlFiles.Add(HtmlExporter.Write(path, text, sharing));
                else if (markdown && sharing != null) HtmlExporter.InspectMarkdown(text, sharing);
            }
        }
    }
}
