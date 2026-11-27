using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace SmaAudioSpace
{
    internal static class EzAudioClient
    {
        internal const string Endpoint = "http://127.0.0.1:8766/v1/render";
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromMinutes(10)
        };

        internal struct Origin
        {
            public string adapter, bank, sources, references, generatedSourceId, soloContextSeed, soloStrategy, soloNoiseSeed;
            public int soloContextRank, soloOutputRank;
        }

        [Serializable] private class Request
        {
            public string variant, scene, referenceId;
            public float[] envelope;
            public int seed;
        }
        [Serializable] private sealed class TrajectoryRequest : Request
        {
            public int routeSeed, routeSeconds;
            public float windowStartSeconds;
            public RouteVAKey[] routePoints, windowVA;
        }

        private static string Header(HttpResponseMessage response, string name) =>
            response.Headers.TryGetValues(name, out var values) ? values.SingleOrDefault() : null;

        private static bool ValidHash(string value) => value?.Length == 64 && value.All(Uri.IsHexDigit);

        private static string OptionalSeed(HttpResponseMessage response, string name)
        {
            string text = Header(response, name);
            if (text != null && !uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                throw new InvalidDataException("Invalid seed in " + name);
            return text;
        }

        private static int OptionalRank(HttpResponseMessage response, string name)
        {
            string text = Header(response, name);
            if (text == null) return 0;
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int result) || result < 1 || result > 521)
                throw new InvalidDataException("Invalid classifier rank in " + name);
            return result;
        }

        [Serializable] private sealed class Status { public bool ready, grounded; }

        internal static async Task<bool> GroundedReady()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            try
            {
                using var response = await Client.GetAsync("http://127.0.0.1:8766/v1/status", timeout.Token);
                if (!response.IsSuccessStatusCode) return false;
                var status = JsonUtility.FromJson<Status>(await response.Content.ReadAsStringAsync());
                return status != null && status.ready && status.grounded;
            }
            catch (HttpRequestException) { return false; }
            catch (OperationCanceledException) { return false; }
            catch (ArgumentException) { return false; }
        }

        // Called on the route worker. All AudioClip and scene operations stay on Unity's main thread.
        internal static float[] Render(string variant, string scene, RatedSoundReference reference, int seed,
            AffectRouteScore score, float offset, RouteVAKey[] windowVA, CancellationToken token, out Origin origin)
        {
            Request request = windowVA != null
                ? new TrajectoryRequest { routeSeed = score.seed, routeSeconds = score.seconds, windowStartSeconds = offset,
                    routePoints = score.ControlPoints(), windowVA = windowVA }
                : new Request();
            request.variant = variant; request.scene = scene; request.referenceId = reference.id;
            request.envelope = reference.envelope; request.seed = seed;
            using var body = new StringContent(JsonUtility.ToJson(request), Encoding.UTF8, "application/json");
            try
            {
                using var response = Client.PostAsync(Endpoint, body, token).GetAwaiter().GetResult();
                if (!response.IsSuccessStatusCode)
                {
                    string reason = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    if (reason.Length > 240) reason = reason.Substring(0, 240);
                    throw new InvalidDataException($"EzAudio HTTP {(int)response.StatusCode} · {reason}");
                }
                origin = new Origin { adapter = Header(response, variant == "solo" ? "X-Solo-Adapter-SHA256" : "X-EigenScape-Adapter-SHA256"),
                    bank = Header(response, "X-Grounded-Bank-SHA256"), sources = Header(response, "X-Grounded-Sources"),
                    references = Header(response, "X-Grounded-References"), generatedSourceId = Header(response, "X-Solo-Source") };
                if (variant == "solo" && (!ValidHash(origin.adapter) || string.IsNullOrWhiteSpace(origin.generatedSourceId)))
                    throw new InvalidDataException("Solo response is missing the generated source or adapter fingerprint.");
                if (variant == "solo")
                {
                    origin.soloContextSeed = OptionalSeed(response, "X-Solo-Context-Seed");
                    origin.soloContextRank = OptionalRank(response, "X-Solo-Context-Rank");
                    origin.soloStrategy = Header(response, "X-Solo-Strategy");
                    if (origin.soloStrategy != null && origin.soloStrategy != "direct" && origin.soloStrategy != "primed")
                        throw new InvalidDataException("Invalid solo output selection strategy");
                    origin.soloNoiseSeed = OptionalSeed(response, "X-Solo-Noise-Seed");
                    origin.soloOutputRank = OptionalRank(response, "X-Solo-Output-Rank");
                }
                if (variant == "eigenscape" && !ValidHash(origin.adapter))
                    throw new InvalidDataException("EzAudio response is missing the EigenScape adapter fingerprint.");
                if (variant == "pretrained" && origin.adapter != null)
                    throw new InvalidDataException("EzAudio returned a fine-tuned clip for a pretrained request.");
                if (variant == "grounded" && (!ValidHash(origin.bank) || string.IsNullOrWhiteSpace(origin.sources)
                    || string.IsNullOrWhiteSpace(origin.references) || (origin.adapter != null && !ValidHash(origin.adapter))))
                    throw new InvalidDataException("Grounded response is missing recording or reference provenance.");
                return DecodeWav(response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult());
            }
            catch (HttpRequestException e)
            {
                throw new IOException("EzAudio 无法连接。请运行 Training/ezaudio/Start-EzAudio.ps1，再点击生成。", e);
            }
            catch (OperationCanceledException e) when (!token.IsCancellationRequested)
            {
                throw new TimeoutException("EzAudio 生成超时，请检查本机服务后重试。", e);
            }
        }

        private static float[] DecodeWav(byte[] bytes)
        {
            using var stream = new MemoryStream(bytes, false);
            using var wave = new BinaryReader(stream);
            if (bytes.Length < 44 || wave.ReadUInt32() != 0x46464952 || wave.ReadUInt32() + 8L != bytes.Length ||
                wave.ReadUInt32() != 0x45564157) throw new InvalidDataException("Invalid EzAudio WAV header.");
            bool format = false;
            while (stream.Position + 8 <= stream.Length)
            {
                uint id = wave.ReadUInt32();
                uint size = wave.ReadUInt32();
                long end = stream.Position + size;
                if (end > stream.Length) throw new InvalidDataException("Truncated EzAudio WAV.");
                if (id == 0x20746D66)
                {
                    if (size < 16 || wave.ReadUInt16() != 1 || wave.ReadUInt16() != 1 || wave.ReadInt32() != 16000 ||
                        wave.ReadInt32() != 32000 || wave.ReadUInt16() != 2 || wave.ReadUInt16() != 16)
                        throw new InvalidDataException("EzAudio must return mono 16 kHz signed PCM16 WAV.");
                    format = true;
                }
                if (id == 0x61746164)
                {
                    if (!format || size != 2 * 80000) throw new InvalidDataException("EzAudio must return exactly five seconds.");
                    var pcm = new float[80000];
                    for (int i = 0; i < pcm.Length; i++) pcm[i] = wave.ReadInt16() / 32768f;
                    return pcm;
                }
                stream.Position = end + (size & 1);
            }
            throw new InvalidDataException("Missing EzAudio WAV data.");
        }
    }
}
