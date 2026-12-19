using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace OpRec
{
    public static partial class ReportGenerator
    {
        // marks が null でなければ、画像に印を合成する。参照(Link)なら <出力先>\<記録フォルダ名>_marked\ に書き、そこを指す
        static string ImageLink(JsonObject img, string alt, string sessionDir, string outDir, bool embed, MarkSpec marks, MarkOptions options)
        {
            string abs = Path.Combine(sessionDir, Str(img["file"]));
            if (marks != null && !marks.IsEmpty && options != null && options.Any && File.Exists(abs))
            {
                using (var source = new MemoryStream(File.ReadAllBytes(abs)))
                using (var bmp = new Bitmap(source))
                using (var canvas = new Bitmap(bmp.Width, bmp.Height, PixelFormat.Format24bppRgb))
                {
                    using (var g = Graphics.FromImage(canvas))
                    {
                        g.DrawImage(bmp, 0, 0, bmp.Width, bmp.Height);
                        MarkPainter.Draw(g, canvas.Size, marks, options);
                    }
                    if (embed)
                        using (var ms = new MemoryStream())
                        {
                            canvas.Save(ms, ImageFormat.Png);
                            return "![" + alt + "](data:image/png;base64," + Convert.ToBase64String(ms.ToArray()) + ")";
                        }
                    string dir = Path.Combine(outDir, Path.GetFileName(sessionDir.TrimEnd('\\', '/')) + "_marked");
                    Directory.CreateDirectory(dir);
                    abs = Path.Combine(dir, Path.GetFileName(abs));
                    canvas.Save(abs, ImageFormat.Png);
                }
            }
            if (embed) return "![" + alt + "](data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(abs)) + ")";
            string rel = Path.GetRelativePath(outDir, abs).Replace('\\', '/');
            if (Regex.IsMatch(rel, @"\s")) rel = "<" + rel + ">";
            return "![" + alt + "](" + rel + ")";
        }

        static void CheckImagePath(JsonNode node, string sessionDir, bool allowMissing = false)
        {
            if (node == null) return;
            string file = Str(node["file"]);
            if (string.IsNullOrWhiteSpace(file) || Path.IsPathRooted(file) || file.Contains(':'))
                throw new IOException("記録フォルダ外の画像は出力できません。");
            string path = Path.GetFullPath(Path.Combine(sessionDir, file));
            string root = Path.TrimEndingDirectorySeparator(sessionDir);
            if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
                throw new IOException("記録フォルダ内のPNGだけを出力できます。");
            for (; !string.Equals(path, root, StringComparison.OrdinalIgnoreCase); path = Path.GetDirectoryName(path))
                if ((!allowMissing || File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("リンク先の画像は出力できません。");
        }

        static Dictionary<string, object> ImageModel(JsonNode node, string alt, string sessionDir, string outDir, bool embed, MarkSpec marks = null, MarkOptions options = null)
        {
            var img = node as JsonObject;
            if (img == null) return null;
            return new Dictionary<string, object>
            {
                { "file", Str(img["file"]) }, { "image", ImageLink(img, alt, sessionDir, outDir, embed, marks, options) }, { "offsetMs", Value(img["offsetMs"]) },
                { "offsetBasis", Str(img["offsetBasis"]) }, { "area", Xywh(img["area"]) }, { "masked", Tf(img["masked"]) },
            };
        }

        // ---------- 画像の並べ方 ----------

        // 操作前と操作後が同じ画面か。記録時に比べた結果(imagesSame)があればそれを使い、無い(古い記録)ときはファイルを比べる
        static bool ImagesSame(JsonObject e, string sessionDir)
        {
            var v = e["imagesSame"] as JsonValue;
            bool b;
            if (v != null && v.TryGetValue(out b)) return b;
            try
            {
                string fa = Path.Combine(sessionDir, Str(e["before"]?["file"]) ?? "");
                string fb = Path.Combine(sessionDir, Str(e["after"]?["file"]) ?? "");
                if (!File.Exists(fa) || !File.Exists(fb)) return false;
                return File.ReadAllBytes(fa).AsSpan().SequenceEqual(File.ReadAllBytes(fb));
            }
            catch { return false; }
        }

        // 画像の部分の md。layout = side / vertical / before / after、merge = 同じ画面なので 1 枚にまとめる
        static string ImagesBlock(string layout, Dictionary<string, object> before, Dictionary<string, object> after, bool merge)
        {
            string b = before?["image"] as string, a = after?["image"] as string;
            if (b == null && a == null) return "";
            layout = (layout ?? "side").ToLowerInvariant();
            // 1 枚にまとめるのは 2 枚並べる並べ方(左右・縦)のときだけ。片方だけの並べ方は、もともと 1 枚なのでそのまま
            if (merge && b != null && a != null && layout != "before" && layout != "after") return "**操作前・操作後(画面の変化なし):**\n\n" + b.Replace(" 操作前](", " 操作前・操作後](");   // 1 枚で両方を表す画像(HTML の切り替えでは、どちらの表示でも出す)
            switch (layout)
            {
                case "before":
                    return b ?? "";
                case "after":
                    return a ?? "";
                case "vertical":
                    {
                        var parts = new List<string>();
                        if (b != null) parts.Add("**操作前:**\n\n" + b);
                        if (a != null) parts.Add("**操作後:**\n\n" + a);
                        return string.Join("\n\n", parts);
                    }
                default:   // side: 左右に並べる(片方しか無いときは、その 1 枚だけ)
                    if (b != null && a != null) return "| 操作前 | 操作後 |\n| --- | --- |\n| " + b + " | " + a + " |";
                    return b != null ? "**操作前:**\n\n" + b : "**操作後:**\n\n" + a;
            }
        }

        static Dictionary<string, object> ImageLayouts(Dictionary<string, object> before,
            Dictionary<string, object> after, bool same)
        {
            string side = ImagesBlock("side", before, after, false);
            string vertical = ImagesBlock("vertical", before, after, false);
            string merged = same ? ImagesBlock("side", before, after, true) : null;
            return new Dictionary<string, object>
            {
                ["side"] = side,
                ["vertical"] = vertical,
                ["before"] = ImagesBlock("before", before, after, false),
                ["after"] = ImagesBlock("after", before, after, false),
                ["sideMerged"] = merged ?? side,
                ["verticalMerged"] = merged ?? vertical,
            };
        }
    }
}
