using System;
using System.Text.RegularExpressions;

namespace OperationRecorderApp;

// テンプレートに直接書かれた画像も対象にする。参照先へ接続したりファイルを開いたりしない。
internal sealed class ImageSharing
{
    bool separate, external, uncertain;

    public string Message => (separate, external, uncertain) switch
    {
        (true, true, _) => "画像の同梱と外部参照の確認が必要",
        (true, _, true) => "画像の同梱と追加の参照確認が必要",
        (true, _, _) => "画像の同梱が必要",
        (_, true, _) => "外部画像の参照を確認",
        (_, _, true) => "画像の参照先を確認",
        _ => "単独ファイルで共有可能",
    };

    const RegexOptions IgnoreCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    public void InspectHtml(string html)
    {
        // srcset、CSS、SVGなど複数の候補がある場合は単独配布できると断定しない。
        if (Regex.IsMatch(html, @"<(?:source|image|object|iframe|link)\b|\bsrcset\s*=|url\s*\(", IgnoreCase))
            uncertain = true;
        foreach (var tag in Regex.EnumerateMatches(html, @"<img\b[^>]*>", IgnoreCase))
        {
            var image = html.AsSpan(tag.Index, tag.Length);
            // alt内の文字列をsrcとして扱わない。引用符で囲まれた属性値はまとめて読み飛ばす。
            bool found = false;
            foreach (var part in Regex.EnumerateMatches(image, """\s+src\s*=\s*["']?|"[^"]*"|'[^']*'""", IgnoreCase))
            {
                if (!char.IsWhiteSpace(image[part.Index])) continue;
                var source = image[(part.Index + part.Length)..].TrimStart();
                found = true;
                if (source.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) break;
                if (source.StartsWith("//", StringComparison.Ordinal) || Regex.IsMatch(source, @"^[a-z][a-z0-9+.-]*:", IgnoreCase))
                    external = true;
                else separate = true;
                break;
            }
            if (!found) uncertain = true;
        }
    }
}
