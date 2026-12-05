using System.Net;
using System.Text;
using System.Text.Json;
using Reelshelf.ApexLegends.LegendDetection;
using Xunit;

namespace Reelshelf.Test.ApexLegends;

/// <summary>
/// Runs the Gemini Decisions recognizer against canned HTTP replies, pinning direct HTTPS video requests,
/// hybrid video + HUD panel requests, resumable Files API staging/polling/cleanup for large clips, and answer parsing.
/// </summary>
public class GeminiDecisionsRequestTests
{
    private static string Response(
        double hud,
        string choice,
        double choiceProbability,
        string extraAnswers = "",
        string usage = """
            "usage": {
              "total_input_tokens": 5420,
              "input_tokens_by_modality": [
                { "modality": "video", "tokens": 2100 },
                { "modality": "image", "tokens": 1120 },
                { "modality": "text", "tokens": 2200 }
              ],
              "total_output_tokens": 0,
              "total_tokens": 5420
            }
            """)
    {
        string usagePart = string.IsNullOrEmpty(usage) ? "" : $", {usage}";
        return $$"""
            {
              "answers": {
                "hud_detected": { "type": "noul", "noul": {{hud}}, "confidence": 0.99 },
                "legend": {
                  "type": "choice",
                  "choice": "{{choice}}",
                  "probabilities": { "{{choice}}": {{choiceProbability}}, "unidentifiable": 0.01 },
                  "confidence": 0.5
                }{{extraAnswers}}
              }{{usagePart}}
            }
            """;
    }

    [Fact]
    public async Task PureVideo_SmallHttpsClip_SendsDirectUrlReferenceSheetAndContextQuestions()
    {
        LegendDetectionResources resources = new();
        string extraAnswers = """
            ,
            "apex_map": { "type": "choice", "choice": "kings_canyon", "confidence": 0.91 },
            "mood_clutch": { "type": "noul", "noul": 0.87, "confidence": 0.87 },
            "highlight_score": { "type": "score", "score": 3.4, "confidence": 0.72 }
            """;
        RecordingApiHandler apiHandler = new(Response(0.98, "Horizon", 0.94, extraAnswers));
        RecordingMediaHandler mediaHandler = new(contentLength: 6_000_000);

        GeminiDecisionsLegendRecognizer recognizer = new(
            new HttpClient(apiHandler),
            new HttpClient(mediaHandler),
            "gem-key",
            GeminiDecisionsLegendRecognizer.DefaultModel,
            resources,
            includeHudPanels: false,
            videoResolution: "medium",
            videoFps: 0.5,
            includeContextQuestions: true);

        Assert.Equal(LegendInputKind.Video, recognizer.InputKind);

        Uri clipUri = new("https://media.reelshelf.app/clips/abc/1/av1.mp4");
        LegendRecognition recognition = await recognizer.RecognizeAsync(
            new LegendClipInput([], VideoUri: clipUri),
            CancellationToken.None);

        // Only a HEAD check was needed; the video was never downloaded or uploaded to the Files API.
        Assert.Equal([HttpMethod.Head], mediaHandler.Methods);
        Assert.Single(apiHandler.Requests);
        CapturedRequest captured = apiHandler.Requests[0];
        Assert.Equal(GeminiDecisionsLegendRecognizer.DecisionsEndpoint, captured.Uri.ToString());
        Assert.Equal("gem-key", captured.ApiKey);

        JsonElement body = captured.Body!.Value;
        Assert.Equal("gemini-decision-1", body.GetProperty("model").GetString());

        List<JsonElement> input = body.GetProperty("input").EnumerateArray().ToList();
        Assert.Equal(resources.GeminiVideoDecisionsPrompt, input[0].GetProperty("text").GetString());

        JsonElement sheet = input.Single(item => item.GetProperty("type").GetString() == "image");
        Assert.Equal("image/png", sheet.GetProperty("mime_type").GetString());
        Assert.Equal("ultra_high", sheet.GetProperty("resolution").GetString());
        Assert.Equal(Convert.ToBase64String(resources.ReferenceSheet), sheet.GetProperty("data").GetString());

        JsonElement video = input.Single(item => item.GetProperty("type").GetString() == "video");
        Assert.Equal(clipUri.ToString(), video.GetProperty("uri").GetString());
        Assert.Equal("video/mp4", video.GetProperty("mime_type").GetString());
        Assert.Equal("medium", video.GetProperty("resolution").GetString());
        Assert.Equal("static", video.GetProperty("processing").GetProperty("type").GetString());
        Assert.Equal(0.5, video.GetProperty("processing").GetProperty("fps").GetDouble());

        JsonElement questions = body.GetProperty("questions");
        Assert.Equal("noul", questions.GetProperty("hud_detected").GetProperty("type").GetString());
        JsonElement legend = questions.GetProperty("legend");
        Assert.Equal("choice", legend.GetProperty("type").GetString());
        Assert.Equal([.. ApexLegendNames.All, "unidentifiable"],
            legend.GetProperty("criteria").EnumerateObject().Select(choice => choice.Name).ToList());

        // Experimental clip-context questions are included alongside legend detection.
        Assert.Equal("choice", questions.GetProperty("apex_map").GetProperty("type").GetString());
        Assert.Equal("choice", questions.GetProperty("apex_mode").GetProperty("type").GetString());
        Assert.Equal("choice", questions.GetProperty("clip_outcome").GetProperty("type").GetString());
        Assert.Equal("noul", questions.GetProperty("mood_clutch").GetProperty("type").GetString());
        Assert.Equal("noul", questions.GetProperty("has_player_speech").GetProperty("type").GetString());
        Assert.Equal("score", questions.GetProperty("highlight_score").GetProperty("type").GetString());
        Assert.Equal(5, questions.GetProperty("highlight_score").GetProperty("criteria").GetArrayLength());

        Assert.True(recognition.Result.HudDetected);
        Assert.Equal("Horizon", recognition.Result.Player.Legend);
        Assert.Equal(0.94, recognition.Result.Player.LegendConfidence);
        Assert.Equal(5420, recognition.InputTokens);
        Assert.Null(recognition.CachedInputTokens);
        Assert.Equal(0, recognition.OutputTokens);
        Assert.Null(recognition.CostUsd);
        Assert.Contains("\"apex_map\"", recognition.RawResponse);
        Assert.Contains("\"kings_canyon\"", recognition.RawResponse);
    }

    [Fact]
    public async Task HybridMode_SendsVideoAndHighResolutionHudPanels_AndRespectsContextToggle()
    {
        LegendDetectionResources resources = new();
        RecordingApiHandler apiHandler = new(Response(0.95, "Wraith", 0.96));
        RecordingMediaHandler mediaHandler = new(contentLength: 4_000_000);

        GeminiDecisionsLegendRecognizer recognizer = new(
            new HttpClient(apiHandler),
            new HttpClient(mediaHandler),
            "gem-key",
            GeminiDecisionsLegendRecognizer.DefaultModel,
            resources,
            includeHudPanels: true,
            videoResolution: "high",
            videoFps: 1.0,
            includeContextQuestions: false);

        Assert.Equal(LegendInputKind.VideoAndPanels, recognizer.InputKind);

        LegendFrame[] panels = [new([1, 2, 3], "image/jpeg"), new([4, 5, 6], "image/jpeg")];
        await recognizer.RecognizeAsync(
            new LegendClipInput([], VideoUri: new Uri("https://media.reelshelf.app/clips/abc/1/av1.mp4"), HudPanels: panels),
            CancellationToken.None);

        JsonElement body = apiHandler.Requests[0].Body!.Value;
        List<JsonElement> input = body.GetProperty("input").EnumerateArray().ToList();
        Assert.Equal(resources.GeminiHybridDecisionsPrompt, input[0].GetProperty("text").GetString());

        List<JsonElement> images = input.Where(item => item.GetProperty("type").GetString() == "image").ToList();
        Assert.Equal(3, images.Count);
        Assert.Equal("ultra_high", images[0].GetProperty("resolution").GetString());
        Assert.Equal("high", images[1].GetProperty("resolution").GetString());
        Assert.Equal(Convert.ToBase64String([1, 2, 3]), images[1].GetProperty("data").GetString());
        Assert.Equal("high", images[2].GetProperty("resolution").GetString());
        Assert.Equal(Convert.ToBase64String([4, 5, 6]), images[2].GetProperty("data").GetString());
        Assert.Contains(input, item => item.GetProperty("type").GetString() == "text"
                                       && item.GetProperty("text").GetString() == "Close-up 2 of 2 of the bottom-left HUD panel:");

        JsonElement questions = body.GetProperty("questions");
        Assert.True(questions.TryGetProperty("hud_detected", out _));
        Assert.True(questions.TryGetProperty("legend", out _));
        Assert.False(questions.TryGetProperty("apex_map", out _));
    }

    [Fact]
    public async Task InlineProxyVideo_SendsBase64DataDirectly_WithZeroMediaCallsAndTiming()
    {
        LegendDetectionResources resources = new();
        RecordingApiHandler apiHandler = new(Response(0.96, "Octane", 0.92));
        RecordingMediaHandler mediaHandler = new(contentLength: 99_000_000);
        byte[] proxyBytes = [0x00, 0x00, 0x00, 0x20, 0x66, 0x74, 0x79, 0x70];

        GeminiDecisionsLegendRecognizer recognizer = new(
            new HttpClient(apiHandler),
            new HttpClient(mediaHandler),
            "gem-key",
            GeminiDecisionsLegendRecognizer.DefaultModel,
            resources,
            includeHudPanels: true,
            videoResolution: "medium",
            videoFps: 1.0,
            includeContextQuestions: true);

        LegendRecognition recognition = await recognizer.RecognizeAsync(
            new LegendClipInput(
                [],
                VideoUri: null,
                HudPanels: [new LegendFrame([9, 8, 7], "image/jpeg")],
                InlineVideo: new LegendFrame(proxyBytes, "video/mp4")),
            CancellationToken.None);

        Assert.Empty(mediaHandler.Methods);
        JsonElement body = apiHandler.Requests[0].Body!.Value;
        JsonElement video = body.GetProperty("input").EnumerateArray()
            .Single(item => item.GetProperty("type").GetString() == "video");
        Assert.Equal(Convert.ToBase64String(proxyBytes), video.GetProperty("data").GetString());
        Assert.False(video.TryGetProperty("uri", out _));
        Assert.Equal("video/mp4", video.GetProperty("mime_type").GetString());
        Assert.Equal("Octane", recognition.Result.Player.Legend);
        Assert.NotNull(recognition.StageDurationMs);
        Assert.NotNull(recognition.ApiDurationMs);
    }

    [Fact]
    public async Task LargeClip_StagesViaResumableFilesApi_PollsUntilActive_AndDeletesFileAfterwards()
    {
        LegendDetectionResources resources = new();
        byte[] fakeVideo = [0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70];
        RecordingMediaHandler mediaHandler = new(
            contentLength: GeminiDecisionsLegendRecognizer.MaxDirectUrlBytes + 1,
            videoBytes: fakeVideo);
        FilesApiAndDecisionsHandler apiHandler = new(
            decisionsResponse: Response(0.92, "Ash", 0.91),
            pollStates: ["PROCESSING", "ACTIVE"]);

        GeminiDecisionsLegendRecognizer recognizer = new(
            new HttpClient(apiHandler),
            new HttpClient(mediaHandler),
            "gem-key",
            GeminiDecisionsLegendRecognizer.DefaultModel,
            resources,
            includeHudPanels: false,
            filePollInterval: TimeSpan.Zero);

        LegendRecognition recognition = await recognizer.RecognizeAsync(
            new LegendClipInput([], VideoUri: new Uri("https://media.reelshelf.app/clips/big/1/av1.mp4")),
            CancellationToken.None);

        Assert.Equal([HttpMethod.Head, HttpMethod.Get], mediaHandler.Methods);
        Assert.Equal("Ash", recognition.Result.Player.Legend);
        Assert.Equal(fakeVideo, apiHandler.UploadedBytes);
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/files/clip123", apiHandler.VideoUriSentToDecisions);
        Assert.Equal(2, apiHandler.PollCount);
        Assert.Equal(["files/clip123"], apiHandler.DeletedFiles);
    }

    [Fact]
    public async Task FilesApi_FailedProcessingOrDecisionsError_StillDeletesUploadedFile()
    {
        LegendDetectionResources resources = new();
        RecordingMediaHandler mediaHandler = new(contentLength: null, videoBytes: [1, 2, 3, 4]);

        FilesApiAndDecisionsHandler failedFileHandler = new(
            decisionsResponse: Response(0.9, "Ash", 0.9),
            pollStates: ["FAILED"]);
        GeminiDecisionsLegendRecognizer failedFileRecognizer = new(
            new HttpClient(failedFileHandler),
            new HttpClient(mediaHandler),
            "gem-key",
            GeminiDecisionsLegendRecognizer.DefaultModel,
            resources,
            includeHudPanels: false,
            filePollInterval: TimeSpan.Zero);

        InvalidOperationException fileEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            failedFileRecognizer.RecognizeAsync(
                new LegendClipInput([], VideoUri: new Uri("http://localhost:9000/clip.mp4")),
                CancellationToken.None));
        Assert.Contains("unsupported codec", fileEx.Message);
        Assert.Equal(["files/clip123"], failedFileHandler.DeletedFiles);

        FilesApiAndDecisionsHandler decisionsErrorHandler = new(
            decisionsResponse: """{ "error": { "message": "quota exceeded" } }""",
            pollStates: ["ACTIVE"],
            decisionsStatus: HttpStatusCode.TooManyRequests);
        GeminiDecisionsLegendRecognizer errorRecognizer = new(
            new HttpClient(decisionsErrorHandler),
            new HttpClient(mediaHandler),
            "gem-key",
            GeminiDecisionsLegendRecognizer.DefaultModel,
            resources,
            includeHudPanels: false,
            filePollInterval: TimeSpan.Zero);

        HttpRequestException httpEx = await Assert.ThrowsAsync<HttpRequestException>(() =>
            errorRecognizer.RecognizeAsync(
                new LegendClipInput([], VideoUri: new Uri("http://localhost:9000/clip.mp4")),
                CancellationToken.None));
        Assert.Equal(HttpStatusCode.TooManyRequests, httpEx.StatusCode);
        Assert.Contains("quota exceeded", httpEx.Message);
        Assert.Equal(["files/clip123"], decisionsErrorHandler.DeletedFiles);
    }

    [Fact]
    public void Read_AndConfigValidation_HandleEdgeCases()
    {
        LegendRecognition unidentifiable = GeminiDecisionsLegendRecognizer.Read(Response(0.2, "unidentifiable", 0.88));
        Assert.False(unidentifiable.Result.HudDetected);
        Assert.Null(unidentifiable.Result.Player.Legend);
        Assert.Equal(0, unidentifiable.Result.Player.LegendConfidence);

        LegendRecognition offSheet = GeminiDecisionsLegendRecognizer.Read(Response(0.9, "Kraber", 0.9));
        Assert.Null(offSheet.Result.Player.Legend);
        Assert.Equal(0, offSheet.Result.Player.LegendConfidence);

        Assert.True(GeminiDecisionsLegendRecognizer.Read(Response(0.5, "Wraith", 0.8)).Result.HudDetected);
        Assert.False(GeminiDecisionsLegendRecognizer.Read(Response(0.499, "Wraith", 0.8)).Result.HudDetected);

        const string noProbabilities = """
            {
              "answers": {
                "hud_detected": { "type": "noul", "noul": 0.9 },
                "legend": { "type": "choice", "choice": "Ash", "confidence": 0.71 }
              },
              "usage": { "input_tokens": 3000, "output_tokens": 0 }
            }
            """;
        LegendRecognition fallback = GeminiDecisionsLegendRecognizer.Read(noProbabilities);
        Assert.Equal("Ash", fallback.Result.Player.Legend);
        Assert.Equal(0.71, fallback.Result.Player.LegendConfidence);
        Assert.Equal(3000, fallback.InputTokens);
        Assert.Equal(0, fallback.OutputTokens);

        const string wrongType = """
            {
              "answers": {
                "hud_detected": { "type": "choice", "noul": 0.9 },
                "legend": { "type": "choice", "choice": "Ash", "confidence": 0.9 }
              }
            }
            """;
        Assert.Throws<JsonException>(() => GeminiDecisionsLegendRecognizer.Read(wrongType));

        const string missingLegend = """{ "answers": { "hud_detected": { "type": "noul", "noul": 0.9 } } }""";
        Assert.Throws<InvalidOperationException>(() => GeminiDecisionsLegendRecognizer.Read(missingLegend));

        Assert.Equal("low", GeminiDecisionsLegendRecognizer.NormalizeVideoResolution(" LOW "));
        Assert.Equal("medium", GeminiDecisionsLegendRecognizer.NormalizeVideoResolution(null));
        Assert.Throws<ArgumentException>(() => GeminiDecisionsLegendRecognizer.NormalizeVideoResolution("ultra_high"));
        Assert.Throws<ArgumentException>(() => GeminiDecisionsLegendRecognizer.NormalizeVideoFps(0));
        Assert.Throws<ArgumentException>(() => GeminiDecisionsLegendRecognizer.NormalizeVideoFps(6));
    }

    private sealed record CapturedRequest(Uri Uri, string? ApiKey, JsonElement? Body);

    private sealed class RecordingApiHandler(string responseJson, HttpStatusCode status = HttpStatusCode.OK)
        : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string? apiKey = request.Headers.TryGetValues("x-goog-api-key", out IEnumerable<string>? values)
                ? values.FirstOrDefault()
                : null;
            JsonElement? body = null;
            if (request.Content is not null)
            {
                string raw = await request.Content.ReadAsStringAsync(cancellationToken);
                body = JsonDocument.Parse(raw).RootElement.Clone();
            }

            Requests.Add(new CapturedRequest(request.RequestUri!, apiKey, body));
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class RecordingMediaHandler(long? contentLength, byte[]? videoBytes = null)
        : HttpMessageHandler
    {
        public List<HttpMethod> Methods { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Methods.Add(request.Method);
            if (request.Method == HttpMethod.Head)
            {
                HttpResponseMessage head = new(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([])
                };
                head.Content.Headers.ContentLength = contentLength;
                return Task.FromResult(head);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(videoBytes ?? [1, 2, 3])
            });
        }
    }

    private sealed class FilesApiAndDecisionsHandler(
        string decisionsResponse,
        string[] pollStates,
        HttpStatusCode decisionsStatus = HttpStatusCode.OK) : HttpMessageHandler
    {
        private const string UploadSessionUrl = "https://generativelanguage.googleapis.com/upload/v1beta/files?upload_id=test-session";

        public byte[]? UploadedBytes { get; private set; }
        public string? VideoUriSentToDecisions { get; private set; }
        public int PollCount { get; private set; }
        public List<string> DeletedFiles { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.ToString();

            if (url == GeminiDecisionsLegendRecognizer.FilesUploadEndpoint)
            {
                Assert.Equal("resumable", Header(request, "X-Goog-Upload-Protocol"));
                Assert.Equal("start", Header(request, "X-Goog-Upload-Command"));
                HttpResponseMessage startResponse = new(HttpStatusCode.OK);
                startResponse.Headers.Add("X-Goog-Upload-URL", UploadSessionUrl);
                return startResponse;
            }

            if (url == UploadSessionUrl)
            {
                Assert.Equal("upload, finalize", Header(request, "X-Goog-Upload-Command"));
                UploadedBytes = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
                return JsonResponse("""
                    {
                      "file": {
                        "name": "files/clip123",
                        "uri": "https://generativelanguage.googleapis.com/v1beta/files/clip123",
                        "state": "PROCESSING"
                      }
                    }
                    """);
            }

            if (url == "https://generativelanguage.googleapis.com/v1beta/files/clip123" && request.Method == HttpMethod.Get)
            {
                string state = pollStates[Math.Min(PollCount, pollStates.Length - 1)];
                PollCount++;
                string errorField = state == "FAILED" ? """, "error": { "message": "unsupported codec" }""" : "";
                return JsonResponse($$"""
                    {
                      "name": "files/clip123",
                      "uri": "https://generativelanguage.googleapis.com/v1beta/files/clip123",
                      "state": "{{state}}"{{errorField}}
                    }
                    """);
            }

            if (url == "https://generativelanguage.googleapis.com/v1beta/files/clip123" && request.Method == HttpMethod.Delete)
            {
                DeletedFiles.Add("files/clip123");
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            if (url == GeminiDecisionsLegendRecognizer.DecisionsEndpoint)
            {
                string body = await request.Content!.ReadAsStringAsync(cancellationToken);
                using JsonDocument doc = JsonDocument.Parse(body);
                JsonElement video = doc.RootElement.GetProperty("input").EnumerateArray()
                    .Single(item => item.GetProperty("type").GetString() == "video");
                VideoUriSentToDecisions = video.GetProperty("uri").GetString();
                return JsonResponse(decisionsResponse, decisionsStatus);
            }

            throw new InvalidOperationException($"Unexpected request {request.Method} {url}");
        }

        private static string? Header(HttpRequestMessage request, string name)
        {
            return request.Headers.TryGetValues(name, out IEnumerable<string>? values) ? values.FirstOrDefault() : null;
        }

        private static HttpResponseMessage JsonResponse(string json, HttpStatusCode status = HttpStatusCode.OK)
        {
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }
    }
}
