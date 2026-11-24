using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpRec
{
    public sealed record WaitConditionReview(long OriginSequence, long NextSequence, WaitDefinition Definition);

    internal sealed record WaitConditionReport(WaitDefinition Definition, WaitStatistics Statistics,
        long OriginSequence, long NextSequence, IReadOnlyList<WaitObservation> Observations,
        string Source = "author-reviewed")
    {
        internal static Dictionary<long, WaitConditionReport> Load(string sessionDir, IReadOnlyList<JsonObject> events)
        {
            var result = new Dictionary<long, WaitConditionReport>();
            var path = Path.Combine(sessionDir, "wait-conditions.json");
            var file = new FileInfo(path);
            if (!file.Exists) return result;
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length > 1024 * 1024)
                throw new InvalidDataException("待ち条件には記録フォルダー内の1 MiB以下の通常ファイルを指定してください。");
            var reviews = JsonSerializer.Deserialize<WaitConditionReview[]>(File.ReadAllText(path), WaitConditionEvaluator.Json);
            if (reviews == null || reviews.Any(review => review == null || !WaitConditionEvaluator.IsConfirmed(review.Definition)) ||
                reviews.Select(review => review.NextSequence).Distinct().Count() != reviews.Length)
                throw new InvalidDataException("待ち条件の確認ファイルを読み取れません。");

            var bySeq = events.Where(row => Sequence(row) > 0).GroupBy(Sequence)
                .Where(rows => rows.Count() == 1).ToDictionary(rows => rows.Key, rows => rows.Single());
            var bound = reviews.Select(review =>
            {
                if (!bySeq.TryGetValue(review.OriginSequence, out var origin) || !bySeq.TryGetValue(review.NextSequence, out var next) ||
                    review.OriginSequence >= review.NextSequence)
                    throw new InvalidDataException("待ち条件に対応する起点と次の操作を特定できません。");
                return (Review: review, Observation: FindObservation(origin, next, review.Definition));
            }).ToArray();

            foreach (var group in bound.GroupBy(row => ComparisonKey(row.Review.Definition)))
            {
                var observations = group.Select(row => row.Observation).OfType<WaitObservation>().ToArray();
                var statistics = WaitStatistics.Summarize(observations, group.Any(row => row.Review.Definition.Variable));
                foreach (var (review, _) in group)
                    result.Add(review.NextSequence, new(review.Definition, statistics,
                        review.OriginSequence, review.NextSequence, observations));
            }
            return result;
        }

        static long Sequence(JsonObject row) => row["seq"] is JsonValue value && value.TryGetValue<long>(out long seq) ? seq : 0;

        static WaitObservation FindObservation(JsonObject origin, JsonObject next, WaitDefinition definition)
        {
            if (origin["operationContext"] is not JsonObject originContext ||
                originContext["inputMs"] is not JsonValue time || !time.TryGetValue<long>(out long originMs) ||
                next["operationContext"] is not JsonObject nextContext || nextContext["inputMs"] is not JsonValue nextTime ||
                !nextTime.TryGetValue<long>(out long nextMs)) return null;
            if (definition.All.Length == 1 && nextContext["waitCandidates"] is JsonArray candidates)
            {
                var matches = candidates.Deserialize<RecordedWaitCandidate[]>(WaitConditionEvaluator.Json)
                    .Where(candidate => candidate != null && candidate.Clause == definition.All[0] && SameInterval(candidate.Observation))
                    .ToArray();
                if (matches.Length == 1) return matches[0].Observation;
            }
            var diagnostic = (nextContext["waitObservation"] as JsonObject)?.Deserialize<WaitObservation>(WaitConditionEvaluator.Json);
            return SameInterval(diagnostic) ? diagnostic : null;

            bool SameInterval(WaitObservation observation) => observation?.OriginMs == originMs && observation.NextInputMs == nextMs;
        }

        static string ComparisonKey(WaitDefinition definition) => JsonSerializer.Serialize(new
        {
            definition.Origin,
            definition.ComparisonGroup,
            All = definition.All.Select(clause => JsonSerializer.Serialize(clause, WaitConditionEvaluator.Json))
                .OrderBy(clause => clause, StringComparer.Ordinal)
        });
    }
}
