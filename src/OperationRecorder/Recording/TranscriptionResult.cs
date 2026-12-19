using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using OpRec;

namespace OperationRecorderApp
{
    // 分割音声ごとの応答を記録開始からの相対時刻に直し、全区間のサイズを制限する。
    internal sealed class TranscriptionResult
    {
        public JsonArray Segments { get; } = [];
        long totalTextBytes;

        public void Append(byte[] body, string mediaType, TranscriptionProvider provider, long offsetMs, long durationMs)
        {
            JsonNode result;
            if (provider == TranscriptionProvider.Compatible && mediaType == "text/plain")
                result = new JsonObject { ["text"] = System.Text.Encoding.UTF8.GetString(body) };
            else
                result = JsonNode.Parse(body);
            if (provider == TranscriptionProvider.TranscriptionServer &&
                 (result is not JsonObject serverResult || serverResult["segments"] is not JsonArray))
                throw new InvalidDataException("TranscriptionServerから時刻付きの認識区間を取得できません。");
            foreach (var segment in ReadSegments(result, provider == TranscriptionProvider.Gemini, durationMs))
            {
                totalTextBytes += System.Text.Encoding.UTF8.GetByteCount(segment.Text) + 96;
                if (totalTextBytes > SessionTranscript.MaximumBytes) throw new InvalidDataException("文字起こし結果が大きすぎます。");
                Segments.Add(new JsonObject
                {
                    ["startMs"] = offsetMs + segment.StartMs,
                    ["endMs"] = offsetMs + segment.EndMs,
                    ["text"] = segment.Text,
                });
            }
        }

        static IEnumerable<(long StartMs, long EndMs, string Text)> ReadSegments(JsonNode result, bool gemini, long durationMs)
        {
            JsonArray segments;
            if (gemini)
            {
                if (result?["candidates"] is not JsonArray candidates || candidates.Count == 0 ||
                    candidates[0]?["finishReason"]?.GetValue<string>() != "STOP" ||
                    candidates[0]?["content"]?["parts"] is not JsonArray parts)
                    throw new InvalidDataException("Geminiの文字起こしが完了しませんでした。");
                var json = new System.Text.StringBuilder();
                foreach (var part in parts)
                    if (part?["thought"]?.GetValue<bool>() != true && part?["text"] is JsonValue text)
                        json.Append(text.GetValue<string>());
                segments = JsonNode.Parse(json.ToString()).AsArray();
            }
            else if (result is JsonObject obj && obj["segments"] is JsonArray timed)
                segments = timed;
            else if (result is JsonObject untimed && untimed["text"] is JsonValue value && value.TryGetValue<string>(out var text))
            {
                if (!string.IsNullOrWhiteSpace(text)) yield return (0, durationMs, text);
                yield break;
            }
            else throw new InvalidDataException("文字起こし応答に本文がありません。");

            foreach (var segment in segments)
            {
                if (segment is not JsonObject entry || entry["text"] is not JsonValue caption ||
                    !caption.TryGetValue<string>(out string words))
                    throw new InvalidDataException("文字起こし応答の区間に本文がありません。");
                if (string.IsNullOrWhiteSpace(words)) continue;
                long start = ReadClock(entry, gemini ? "startMs" : "start", gemini ? 1 : 1000, durationMs);
                long end = ReadClock(entry, gemini ? "endMs" : "end", gemini ? 1 : 1000, durationMs);
                if (end <= start) throw new InvalidDataException("文字起こし応答の区間時刻が音声の長さと一致しません。");
                yield return (start, end, words);
            }
        }

        static long ReadClock(JsonObject segment, string name, int scale, long durationMs)
        {
            if (segment[name] is not JsonValue value || !value.TryGetValue<double>(out double time) || !double.IsFinite(time))
                throw new InvalidDataException("文字起こし応答の区間時刻が無効です。");
            return (long)Math.Clamp(Math.Round(time * scale), 0, durationMs);
        }
    }
}
