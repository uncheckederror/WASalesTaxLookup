using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Flurl.Http;

namespace SalesTax.Observability;

public sealed class UpstreamResilience
{
    private const int RetryAttempts = 3;
    private const int CircuitFailureThreshold = 5;
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CircuitBreakDuration = TimeSpan.FromSeconds(30);
    private static readonly ConcurrentDictionary<string, CircuitState> Circuits = new(StringComparer.OrdinalIgnoreCase);

    public static void ResetCircuitsForTesting()
    {
        Circuits.Clear();
    }

    public static async Task<T> PostFormJsonAsync<T>(
        string baseUrl,
        IReadOnlyDictionary<string, string?> form,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new HttpRequestException("Upstream URL is invalid.");
        }

        var circuit = Circuits.GetOrAdd(uri.Host, _ => new CircuitState());
        if (circuit.OpenUntilUtc is { } openUntil
            && openUntil > DateTimeOffset.UtcNow)
        {
            throw new HttpRequestException(
                "Upstream circuit is open.",
                null,
                HttpStatusCode.ServiceUnavailable);
        }

        Exception? lastException = null;
        for (var attempt = 1; attempt <= RetryAttempts; attempt++)
        {
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(AttemptTimeout);
            try
            {
                var response = await uri.ToString()
                    .WithTimeout(AttemptTimeout)
                    .PostUrlEncodedAsync(
                        form.Where(pair => pair.Value is not null)
                            .ToDictionary(pair => pair.Key, pair => pair.Value!),
                        HttpCompletionOption.ResponseContentRead,
                        timeoutSource.Token);
                var statusCode = response.StatusCode;
                if (statusCode >= 500
                    || statusCode == 408
                    || statusCode == 429)
                {
                    circuit.RecordFailure();
                    lastException = new HttpRequestException(
                        $"Upstream returned {statusCode}.",
                        null,
                        (HttpStatusCode)statusCode);
                    if (attempt < RetryAttempts)
                    {
                        await Task.Delay(
                            GetRetryDelay(attempt, statusCode),
                            cancellationToken);
                        continue;
                    }
                    throw lastException;
                }
                var value = await response.GetJsonAsync<T>();
                if (value is null)
                {
                    throw new InvalidOperationException("Upstream returned an empty JSON response.");
                }

                circuit.RecordSuccess();
                return value;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                circuit.RecordFailure();
                lastException = new TimeoutException("Upstream request timed out.");
            }
            catch (FlurlParsingException ex)
            {
                circuit.RecordFailure();
                lastException = new HttpRequestException(
                    "Upstream returned malformed JSON.",
                    ex,
                    HttpStatusCode.BadGateway);
            }
            catch (JsonException ex)
            {
                circuit.RecordFailure();
                lastException = new HttpRequestException(
                    "Upstream returned malformed JSON.",
                    ex,
                    HttpStatusCode.BadGateway);
            }
            catch (FlurlHttpException ex)
            {
                circuit.RecordFailure();
                var status = ex.StatusCode;
                lastException = status is 408 or 429 or >= 500
                    ? new HttpRequestException(
                        $"Upstream returned {status}.",
                        ex,
                        status is null ? null : (HttpStatusCode)status)
                    : ex;
            }
            catch (HttpRequestException ex)
            {
                circuit.RecordFailure();
                lastException = ex;
            }

            if (attempt < RetryAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt), cancellationToken);
            }
        }

        throw lastException ?? new HttpRequestException("Upstream request failed.");
    }

    public static async Task<T> PostFormJsonAsync<T>(
        HttpClient httpClient,
        string baseUrl,
        IReadOnlyDictionary<string, string?> form,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new HttpRequestException("Upstream URL is invalid.");
        }

        using var content = new FormUrlEncodedContent(
            form
                .Where(pair => pair.Value is not null)
                .Select(pair => new KeyValuePair<string, string>(pair.Key, pair.Value!)));
        using var response = await httpClient.PostAsync(uri, content, cancellationToken);
        response.EnsureSuccessStatusCode();
        try
        {
            var value = await response.Content.ReadFromJsonAsync<T>(cancellationToken: cancellationToken);
            return value ?? throw new InvalidOperationException("Upstream returned an empty JSON response.");
        }
        catch (JsonException ex)
        {
            throw new HttpRequestException(
                "Upstream returned malformed JSON.",
                ex,
                HttpStatusCode.BadGateway);
        }
    }

    public static async Task<string> DownloadFileAsync(
        string url,
        string destinationDirectory,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new HttpRequestException("Upstream URL is invalid.");
        }

        var circuit = Circuits.GetOrAdd(uri.Host, _ => new CircuitState());
        if (circuit.OpenUntilUtc is { } openUntil
            && openUntil > DateTimeOffset.UtcNow)
        {
            throw new HttpRequestException(
                "Upstream circuit is open.",
                null,
                HttpStatusCode.ServiceUnavailable);
        }

        Exception? lastException = null;
        for (var attempt = 1; attempt <= RetryAttempts; attempt++)
        {
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(AttemptTimeout);
            try
            {
                var path = await uri.ToString()
                    .WithTimeout(AttemptTimeout)
                    .DownloadFileAsync(destinationDirectory)
                    .WaitAsync(timeoutSource.Token);
                circuit.RecordSuccess();
                return path;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                circuit.RecordFailure();
                lastException = new TimeoutException("Upstream download timed out.");
            }
            catch (FlurlHttpException ex)
            {
                lastException = ex;
                var statusCode = ex.StatusCode;
                if (statusCode is >= 400 and < 500 && statusCode != 429)
                {
                    throw;
                }
                if (statusCode is 408 or 429 or >= 500)
                {
                    circuit.RecordFailure();
                    if (attempt < RetryAttempts)
                    {
                        await Task.Delay(
                            GetRetryDelay(attempt, statusCode),
                            cancellationToken);
                        continue;
                    }
                }
            }
            catch (HttpRequestException ex)
            {
                circuit.RecordFailure();
                lastException = ex;
            }

            if (attempt < RetryAttempts)
            {
                await Task.Delay(GetRetryDelay(attempt, null), cancellationToken);
            }
        }

        throw lastException ?? new HttpRequestException("Upstream download failed.");
    }

    private static TimeSpan GetRetryDelay(int attempt, int? statusCode)
    {
        var baseMilliseconds = statusCode == 429
            ? 500 * attempt
            : 100 * attempt;
        var jitter = Random.Shared.Next(0, 100);
        return TimeSpan.FromMilliseconds(
            Math.Min(5000, baseMilliseconds + jitter));
    }

    private sealed class CircuitState
    {
        private readonly object sync = new();
        private int consecutiveFailures;
        public DateTimeOffset? OpenUntilUtc { get; private set; }

        public void RecordFailure()
        {
            lock (sync)
            {
                consecutiveFailures++;
                if (consecutiveFailures >= CircuitFailureThreshold)
                {
                    OpenUntilUtc = DateTimeOffset.UtcNow.Add(CircuitBreakDuration);
                }
            }
        }

        public void RecordSuccess()
        {
            lock (sync)
            {
                consecutiveFailures = 0;
                OpenUntilUtc = null;
            }
        }
    }
}
