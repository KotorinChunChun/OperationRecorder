using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace OpRec
{
    internal static class SessionEvents
    {
        // 入力はフォーカスが外れた時点で保存されるため、記録一覧、合成と出力で操作時刻順に戻す。
        public static List<JsonObject> Load(string sessionDir)
        {
            string path = Path.Combine(sessionDir, "events.jsonl");
            if (!File.Exists(path)) return [];
            return File.ReadLines(path, Encoding.UTF8)
                .Where(line => !string.IsNullOrWhiteSpace(line))
                .Select(line => JsonNode.Parse(line).AsObject())
                .OrderBy(entry => Number(entry["tMs"]))
                .ThenBy(entry => Number(entry["seq"]))
                .ToList();
        }

        public static double Number(JsonNode node) =>
            node is JsonValue value && value.TryGetValue<double>(out var number) ? number : 0;
    }
}
