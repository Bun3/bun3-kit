using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using Cysharp.Text;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace Bun3.Unity.Telemetry.PostHog
{
    /// <summary>Posts a JSON body and returns the HTTP status and body.</summary>
    public interface IPostHogTransport
    {
        /// <summary>Posts <paramref name="json"/> to <paramref name="url"/>. A network failure returns status 0.</summary>
        UniTask<(int Status, string Body)> PostAsync(string url, string json, CancellationToken ct);
    }

    /// <summary>How the sink handles a response.</summary>
    public enum PostHogOutcome : byte
    {
        /// <summary>Accepted.</summary>
        Sent,

        /// <summary>Accepted but the project is over quota; sending stops for the run.</summary>
        QuotaLimited,

        /// <summary>The key was rejected; sending stops for the run.</summary>
        Unauthorized,

        /// <summary>Rejected for good; the batch is discarded.</summary>
        Drop,

        /// <summary>Failed transiently; the batch is requeued.</summary>
        Retry,
    }

    /// <summary>Transport backed by UnityWebRequest.</summary>
    public sealed class UnityWebRequestPostHogTransport : IPostHogTransport
    {
        /// <inheritdoc />
        public async UniTask<(int Status, string Body)> PostAsync(string url, string json, CancellationToken ct)
        {
            using var req = new UnityWebRequest(url, "POST");
            req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json));
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/json");
            req.timeout = 10;
            try
            {
                await req.SendWebRequest().ToUniTask(cancellationToken: ct);
            }
            catch (UnityWebRequestException e)
            {
                return ((int)e.ResponseCode, e.Text ?? string.Empty);
            }

            return ((int)req.responseCode, req.downloadHandler.text ?? string.Empty);
        }
    }

    /// <summary>Batches records and posts them to PostHog <c>/batch/</c>, one request at a time. Engine log records are never sent.</summary>
    public sealed class PostHogSink : ITelemetrySink
    {
        readonly struct Entry
        {
            public readonly TelemetryRecord Record;
            public readonly string Uuid;

            public Entry(TelemetryRecord record)
            {
                Record = record;
                Uuid = Guid.NewGuid().ToString("D");
            }
        }

        readonly string _url,
            _apiKey;
        readonly int _batchSize,
            _maxQueue;
        readonly float _flushSeconds;
        readonly IPostHogTransport _transport;
        readonly List<Entry> _queue = new();
        bool _timerStarted,
            _inFlight,
            _stopped,
            _retryWait;
        double _nextDue;

        /// <summary>Creates a sink.</summary>
        public PostHogSink(
            string host,
            string apiKey,
            int batchSize,
            float flushSeconds,
            int maxQueue,
            IPostHogTransport transport
        )
        {
            _url = ZString.Concat(host.TrimEnd('/'), "/batch/");
            _apiKey = apiKey;
            _batchSize = Math.Max(1, batchSize);
            _flushSeconds = flushSeconds;
            _maxQueue = Math.Max(1, maxQueue);
            _transport = transport;
        }

        /// <inheritdoc />
        public bool Remote => true;

        internal int QueuedCount => _queue.Count;

        /// <inheritdoc />
        public void Write(TelemetryRecord record)
        {
            if (_stopped || record.Category == TelemetryCategory.EngineLog)
            {
                return;
            }

            _queue.Add(new Entry(record));
            if (_queue.Count > _maxQueue)
            {
                _queue.RemoveRange(0, _queue.Count - _maxQueue);
            }
        }

        /// <inheritdoc />
        public void Tick(double now)
        {
            if (!_timerStarted)
            {
                _timerStarted = true;
                _nextDue = now + _flushSeconds;
            }

            if (_stopped || _inFlight || _queue.Count == 0)
            {
                return;
            }

            var due = now >= _nextDue;
            // After a failure, wait for the next interval even when a full batch is queued.
            if (_retryWait ? !due : (_queue.Count < _batchSize && !due))
            {
                return;
            }

            SendOnce(CancellationToken.None, now).Forget();
        }

        /// <inheritdoc />
        public async UniTask FlushAsync(TimeSpan timeout)
        {
            try
            {
                using var cts = new CancellationTokenSource(timeout);
                while (_inFlight && !_stopped)
                {
                    await UniTask.Yield(cts.Token);
                }

                while (!_stopped && _queue.Count > 0)
                {
                    if (await SendOnce(cts.Token, 0) != PostHogOutcome.Sent)
                    {
                        break;
                    }
                }
            }
            catch (Exception)
            {
                // Shutdown delivery is best effort.
            }
        }

        async UniTask<PostHogOutcome> SendOnce(CancellationToken ct, double now)
        {
            var count = Math.Min(_batchSize, _queue.Count);
            var batch = _queue.GetRange(0, count);
            _queue.RemoveRange(0, count);
            _inFlight = true;
            PostHogOutcome outcome;
            var status = 0;
            try
            {
                var (s, body) = await _transport.PostAsync(_url, BuildBody(batch), ct);
                status = s;
                outcome = Classify(s, body);
            }
            catch (Exception)
            {
                outcome = PostHogOutcome.Retry;
            }

            _inFlight = false;

            _nextDue = now + _flushSeconds;
            _retryWait = outcome == PostHogOutcome.Retry;
            switch (outcome)
            {
                case PostHogOutcome.Retry:
                    _queue.InsertRange(0, batch);
                    if (_queue.Count > _maxQueue)
                    {
                        _queue.RemoveRange(0, _queue.Count - _maxQueue);
                    }

                    break;
                case PostHogOutcome.QuotaLimited:
                case PostHogOutcome.Unauthorized:
                    // The next batch would fail the same way.
                    _stopped = true;
                    _queue.Clear();
                    Debug.LogWarning(
                        outcome == PostHogOutcome.QuotaLimited
                            ? "[Bun3.Telemetry] PostHog quota limited, sending stopped for this run"
                            : "[Bun3.Telemetry] PostHog 401 unauthorized, sending stopped for this run"
                    );
                    break;
                case PostHogOutcome.Drop:
                    Debug.LogWarning(
                        ZString.Format(
                            "[Bun3.Telemetry] PostHog dropped a batch of {0} records, status={1}",
                            count,
                            status
                        )
                    );
                    break;
            }

            return outcome;
        }

        internal static PostHogOutcome Classify(int status, string body)
        {
            if (status == 200)
            {
                return body != null && body.Contains("\"quota_limited\"")
                    ? PostHogOutcome.QuotaLimited
                    : PostHogOutcome.Sent;
            }

            if (status == 401)
            {
                return PostHogOutcome.Unauthorized;
            }

            if (status == 400 || status == 413)
            {
                return PostHogOutcome.Drop;
            }

            if (status == 0 || status == 408 || status == 429 || (status >= 500 && status <= 599))
            {
                return PostHogOutcome.Retry;
            }

            return PostHogOutcome.Drop;
        }

        string BuildBody(List<Entry> batch)
        {
            var sb = ZString.CreateStringBuilder();
            try
            {
                sb.Append("{\"api_key\":");
                TelemetryJson.WriteString(ref sb, _apiKey);
                sb.Append(",\"batch\":[");
                for (var i = 0; i < batch.Count; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(',');
                    }

                    AppendEvent(ref sb, batch[i]);
                }

                sb.Append("]}");
                return sb.ToString();
            }
            finally
            {
                sb.Dispose();
            }
        }

        static void AppendEvent(ref Utf16ValueStringBuilder sb, in Entry e)
        {
            var r = e.Record;
            var c = r.Context;
            sb.Append("{\"event\":");
            TelemetryJson.WriteString(ref sb, r.Name);
            sb.Append(",\"timestamp\":\"");
            sb.Append(r.Utc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
            sb.Append("\",\"uuid\":\"");
            sb.Append(e.Uuid);
            sb.Append("\",\"properties\":{\"distinct_id\":");
            TelemetryJson.WriteString(ref sb, c.DistinctId);
            sb.Append(",\"$process_person_profile\":false");
            TelemetryJson.WriteField(ref sb, "run_id", c.RunId);
            TelemetryJson.WriteField(ref sb, "build", c.Build);
            TelemetryJson.WriteField(ref sb, "environment", c.Environment);
            TelemetryJson.WriteField(ref sb, "scene", c.Scene);
            TelemetryJson.WriteField(ref sb, "language", c.Language);
            TelemetryJson.WriteMembers(ref sb, c.Extra, skipNull: true);
            sb.Append(",\"seq\":");
            sb.Append(r.Seq.ToString(CultureInfo.InvariantCulture));
            TelemetryJson.WriteMembers(ref sb, r.Props, skipNull: false);
            sb.Append("}}");
        }
    }
}
