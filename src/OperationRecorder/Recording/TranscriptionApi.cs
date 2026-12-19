using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using OpRec;

namespace OperationRecorderApp
{
    static class TranscriptionApi
    {
        const string GeminiPrompt = "Transcribe the spoken words in their original language without summarizing or adding speech. " +
            "Return chronological segments with text and startMs/endMs measured in milliseconds from the beginning of this clip. " +
            "Break at natural pauses. Return an empty array for silence.";

        internal static async Task<JsonArray> Run(TranscriptionSettings options, TranscriptionCredentials credentials, string audio,
            CancellationToken cancellation = default)
        {
            string key = credentials.Read(options.Provider, options.Endpoint);
            if (key == null && options.Provider is not (TranscriptionProvider.Compatible or TranscriptionProvider.TranscriptionServer))
                throw new InvalidOperationException("「記録対象」で選択中のサービスのAPIキーを保存してください。");
            using var client = new HttpClient(new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseProxy = options.Provider != TranscriptionProvider.TranscriptionServer || !options.Endpoint.IsLoopback,
            }) { Timeout = Timeout.InfiniteTimeSpan };
            return await Run(options, key, audio, client, cancellation).ConfigureAwait(false);
        }

        internal static async Task<JsonArray> Run(TranscriptionSettings options, string key, string audio, HttpClient client,
            CancellationToken cancellation = default)
        {
            bool gemini = options.Provider == TranscriptionProvider.Gemini;
            bool managedServer = options.Provider == TranscriptionProvider.TranscriptionServer;
            bool compatible = options.Provider == TranscriptionProvider.Compatible;
            bool native = compatible && options.Endpoint.AbsolutePath.EndsWith("/inference", StringComparison.Ordinal);
            bool diarize = options.Provider == TranscriptionProvider.OpenAI &&
                options.Model.StartsWith("gpt-4o-transcribe-diarize", StringComparison.Ordinal);
            bool timed = compatible || managedServer || diarize || options.Model == "whisper-1";
            Uri endpoint = options.Provider switch
            {
                TranscriptionProvider.Gemini => GeminiEndpoint(options.Model),
                TranscriptionProvider.OpenAI => new Uri("https://api.openai.com/v1/audio/transcriptions"),
                _ => options.Endpoint,
            };

            using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timer.CancelAfter(TimeSpan.FromMinutes(30));
            var results = new TranscriptionResult();
            int secondsPerChunk = gemini ? 60 : compatible || !timed ? 20 : 180;
            try
            {
                string model = options.Model;
                if (managedServer)
                    (key, model) = await TranscriptionServerConnection.Prepare(client, endpoint, key, model, timer.Token).ConfigureAwait(false);
                foreach (var chunk in ReadChunks(audio, secondsPerChunk))
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
                    if (gemini)
                    {
                        request.Headers.Add("x-goog-api-key", key);
                        request.Content = GeminiContent(chunk.Wav);
                    }
                    else
                    {
                        if (key != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                        string format = diarize ? "diarized_json" : timed ? "verbose_json" : "json";
                        request.Content = MultipartContent(chunk.Wav, native ? null : model, format, diarize, native);
                    }
                    using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timer.Token).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        if (managedServer) throw TranscriptionServerConnection.RequestFailure(response.StatusCode, "音声の認識");
                        throw new IOException($"文字起こしサービスから HTTP {(int)response.StatusCode} が返りました。接続先・モデル・APIキーを確認してください。");
                    }
                    if (compatible && response.Headers.TryGetValues("X-Speech-Stop", out var stops) &&
                        System.Linq.Enumerable.Contains(stops, "model_limit"))
                        throw new InvalidDataException("互換サーバーのモデルが出力上限に達したため、文字起こしを保存できません。");

                    byte[] body = await ReadResponse(response.Content, timer.Token).ConfigureAwait(false);
                    results.Append(body, response.Content.Headers.ContentType?.MediaType, options.Provider,
                        chunk.OffsetMs, chunk.DurationMs);
                }
                return results.Segments;
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            { throw new TimeoutException("文字起こしサービスが30分以内に応答しませんでした。"); }
            catch (HttpRequestException) { throw new IOException("文字起こしサービスに接続できません。通信設定を確認してください。"); }
            catch (Exception error) when (error is JsonException or InvalidOperationException)
            {
                throw new InvalidDataException("文字起こしサービスから有効な応答を受け取れませんでした。");
            }
        }

        static Uri GeminiEndpoint(string model)
        {
            if (!Regex.IsMatch(model, @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,99}\z"))
                throw new ArgumentException("GeminiのモデルIDを確認してください。");
            return new Uri($"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent");
        }

        static HttpContent MultipartContent(byte[] wav, string model, string format, bool diarize, bool native)
        {
            var file = new ByteArrayContent(wav);
            file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
            var form = new MultipartFormDataContent { { file, "file", "narration.wav" }, { new StringContent(format), "response_format" } };
            if (model != null) form.Add(new StringContent(model), "model");
            if (diarize) form.Add(new StringContent("auto"), "chunking_strategy");
            if (native) form.Add(new StringContent("auto"), "language");
            return form;
        }

        static HttpContent GeminiContent(byte[] wav) => JsonContent.Create(new
        {
            contents = new[] { new { parts = new object[]
            {
                new { text = GeminiPrompt },
                new { inlineData = new { mimeType = "audio/wav", data = Convert.ToBase64String(wav) } },
            } } },
            generationConfig = new
            {
                responseMimeType = "application/json",
                responseSchema = new
                {
                    type = "ARRAY",
                    items = new
                    {
                        type = "OBJECT",
                        properties = new
                        {
                            startMs = new { type = "INTEGER" },
                            endMs = new { type = "INTEGER" },
                            text = new { type = "STRING" },
                        },
                        required = new[] { "startMs", "endMs", "text" },
                    },
                },
            },
        });

        internal static async Task<byte[]> ReadResponse(HttpContent content, CancellationToken token)
        {
            using var stream = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            byte[] data = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(data, token).ConfigureAwait(false)) != 0)
            {
                if (buffer.Length + read > SessionTranscript.MaximumBytes) throw new InvalidDataException("文字起こし応答が大きすぎます。");
                buffer.Write(data, 0, read);
            }
            return buffer.ToArray();
        }

        static IEnumerable<(byte[] Wav, long OffsetMs, long DurationMs)> ReadChunks(string path, int seconds)
        {
            using var source = new WaveFileReader(path);
            var format = source.WaveFormat;
            if (!RecordedNarration.IsSupportedFormat(format) || source.Length == 0 ||
                source.TotalTime > TimeSpan.FromDays(1))
                throw new InvalidDataException("OperationRecorderでマイク録音した有効なWAVが必要です。");
            byte[] buffer = new byte[format.AverageBytesPerSecond * seconds];
            long offset = 0;
            int read;
            while ((read = source.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false)) != 0)
            {
                using var output = new MemoryStream();
                using (var wav = new WaveFileWriter(output, format)) wav.Write(buffer, 0, read);
                long duration = (read * 1000L + format.AverageBytesPerSecond - 1) / format.AverageBytesPerSecond;
                yield return (output.ToArray(), offset, duration);
                offset += duration;
            }
        }
    }
}
