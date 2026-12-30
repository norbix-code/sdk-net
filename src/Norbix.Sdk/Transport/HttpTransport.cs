using System.Linq;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Web;

using Microsoft.Extensions.Logging;

using Norbix.Sdk.Types;

namespace Norbix.Sdk.Transport;

/// <summary>
/// Internal native-<see cref="HttpClient"/> transport. Not part of the
/// public surface — consumers see only the client (<c>NorbixApiClient</c> / <c>NorbixHubClient</c>).
/// </summary>
internal sealed class HttpTransport : INorbixTransport, IDisposable
{
    private static class Log
    {
        public static readonly Action<ILogger, string, string, Exception?> RequestStart =
            LoggerMessage.Define<string, string>(
                LogLevel.Debug,
                new EventId(1000, nameof(RequestStart)),
                "Norbix request {Method} {Url}");

        public static readonly Action<ILogger, string, string, double, Exception?> RequestFinished =
            LoggerMessage.Define<string, string, double>(
                LogLevel.Debug,
                new EventId(1001, nameof(RequestFinished)),
                "Norbix request finished {Method} {Url} in {ElapsedMs}ms");

        public static readonly Action<ILogger, string, string, Exception?> RequestTimedOut =
            LoggerMessage.Define<string, string>(
                LogLevel.Warning,
                new EventId(1100, nameof(RequestTimedOut)),
                "Norbix request timed out {Method} {Url}");

        public static readonly Action<ILogger, Exception?> SessionTokenCallbackFailed =
            LoggerMessage.Define(
                LogLevel.Warning,
                new EventId(1102, nameof(SessionTokenCallbackFailed)),
                "Norbix OnSessionToken callback threw; the new token is still in use");

        public static readonly Action<ILogger, string, string, Exception?> NetworkError =
            LoggerMessage.Define<string, string>(
                LogLevel.Warning,
                new EventId(1101, nameof(NetworkError)),
                "Norbix network error {Method} {Url}");
    }

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        // The gateway writes enums as camelCase names and reads polymorphic
        // bodies by a string discriminator (`source`, `provider`), so a number
        // there is rejected. Reading still accepts numbers.
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    // Request bodies only: nested DTOs are written as their runtime type, so a
    // polymorphic child (a scheduler task, an email campaign audience) keeps
    // its own fields. Responses are read with JsonOptions, unchanged.
    private static readonly JsonSerializerOptions BodyJsonOptions = new(JsonOptions)
    {
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver
        {
            Modifiers = { RuntimeTypeProperties.Modify },
        },
    };

    private readonly NorbixClientOptions _options;
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly ILogger? _logger;

    internal HttpClient HttpClient => _http;
    internal ILogger? Logger => _logger;

    public HttpTransport(NorbixClientOptions options, HttpClient? httpClient = null, ILogger? logger = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        // No cookie jar: a sign-in answers with a session cookie, and one client
        // serves many people. A kept cookie made the next anonymous call, such
        // as a sign-up, run as the last person who signed in.
        _http = httpClient ?? new HttpClient(new SocketsHttpHandler { UseCookies = false });
        _ownsHttpClient = httpClient is null;
        if (_ownsHttpClient)
        {
            _http.Timeout = _options.Timeout;
        }
        _logger = logger;
    }

    public async Task<TResponse?> SendAsync<TResponse>(
        NorbixRequestSpec spec,
        CancellationToken cancellationToken = default)
    {
        if (spec.Scope == NorbixScope.Account && string.IsNullOrEmpty(_options.AccountId))
        {
            throw new NorbixException(
                "This endpoint is account-scoped. Set AccountId on NorbixClientOptions before calling it.",
                code: NorbixErrorCodes.AccountScopeRequired);
        }

        var (url, body) = BuildUrlAndBody(spec);

        using var request = new HttpRequestMessage(new HttpMethod(spec.Method), url);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();

        // The user JWT this call carries, if any: only then may an answer's
        // norbix-session-token header replace it.
        string? sentBearer = null;

        if (spec.Scope == NorbixScope.Optional)
        {
            // Public link routes: the link itself is the key. Send a token
            // when there is one (a signed-in caller), never demand one.
            sentBearer = NullIfEmpty(_options.BearerToken);
            var optionalToken = sentBearer ?? _options.ApiKey;
            if (!string.IsNullOrEmpty(optionalToken))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", optionalToken);
            }
        }
        else if (spec.Scope != NorbixScope.Unauthenticated)
        {
            sentBearer = NullIfEmpty(_options.BearerToken);
            var token = sentBearer ?? _options.ApiKey;
            if (string.IsNullOrEmpty(token))
            {
                throw new NorbixException(
                    "Norbix is not authenticated. Provide ApiKey, BearerToken, or call LoginAsync(...) first.",
                    code: NorbixErrorCodes.NotAuthenticated,
                    url: url);
            }
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        // Tenant scope headers: the gateway reads only these two names
        // (AuthStatics.ProjectIdHeaderKey / AccountIdHeaderKey).
        if (!string.IsNullOrEmpty(_options.ProjectId))
        {
            request.Headers.TryAddWithoutValidation("norbix-project-id", _options.ProjectId);
        }
        if (!string.IsNullOrEmpty(_options.AccountId))
        {
            request.Headers.TryAddWithoutValidation("norbix-account-id", _options.AccountId);
        }

        // Environment selector. "PROD" is the backend default, so the header is
        // omitted for it to keep production requests byte-identical to before.
        // Per-call scoping is done by cloning the client with WithEnv(...).
        if (!string.IsNullOrEmpty(_options.Env) &&
            !string.Equals(_options.Env, "PROD", StringComparison.Ordinal))
        {
            request.Headers.TryAddWithoutValidation("norbix-env", _options.Env);
        }

        // Region selector. Unlike the environment header there is NO default
        // region — the header is injected only when a region was resolved
        // (WithRegion(...) / Options.Region / NORBIX_REGION). Requests with
        // no region stay byte-identical to before.
        if (!string.IsNullOrEmpty(_options.Region))
        {
            request.Headers.TryAddWithoutValidation("nb-region", _options.Region);
        }

        // Language selector — the standard Accept-Language header is the ONLY
        // language input the gateway reads (q-values honoured; project default
        // when nothing matches). Like the region there is NO default: the
        // header is injected only when a language was resolved
        // (WithLanguage(...) / Options.Language / NORBIX_LANGUAGE).
        if (!string.IsNullOrEmpty(_options.Language))
        {
            request.Headers.TryAddWithoutValidation("Accept-Language", _options.Language);
        }

        foreach (var (k, v) in _options.DefaultHeaders)
        {
            request.Headers.TryAddWithoutValidation(k, v);
        }

        if (spec.Content is not null)
        {
            request.Content = spec.Content;
        }
        else if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        HttpResponseMessage response;
        try
        {
            if (_logger is { } logger && logger.IsEnabled(LogLevel.Debug))
            {
                Log.RequestStart(logger, spec.Method, url, null);
            }
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            if (_logger is { } logger && logger.IsEnabled(LogLevel.Warning))
            {
                Log.RequestTimedOut(logger, spec.Method, url, ex);
            }
            throw new NorbixException(
                $"Request timed out after {_options.Timeout.TotalMilliseconds}ms",
                code: NorbixErrorCodes.NetworkError,
                url: url,
                innerException: ex);
        }
        catch (HttpRequestException ex)
        {
            if (_logger is { } logger && logger.IsEnabled(LogLevel.Warning))
            {
                Log.NetworkError(logger, spec.Method, url, ex);
            }
            throw new NorbixException(
                ex.Message,
                code: NorbixErrorCodes.NetworkError,
                url: url,
                innerException: ex);
        }
        finally
        {
            if (_logger is { } logger && logger.IsEnabled(LogLevel.Debug))
            {
                var elapsedMs = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                Log.RequestFinished(logger, spec.Method, url, elapsedMs, null);
            }
        }

        ApplySessionToken(response, sentBearer);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms, cancellationToken).ConfigureAwait(false);
            ms.Position = 0;
            throw await BuildExceptionAsync(ms, (int)response.StatusCode, url, RetryAfterSecondsOf(response), cancellationToken)
                .ConfigureAwait(false);
        }

        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return default;
        }

        if (typeof(TResponse) == typeof(EmptyResponse))
        {
            return default;
        }

        // Binary endpoints (file download) stream raw bytes, not JSON. Reading
        // them with the JSON reader fails, so take the bytes as they are.
        if (typeof(TResponse) == typeof(byte[]))
        {
            using var binary = new MemoryStream();
            await stream.CopyToAsync(binary, cancellationToken).ConfigureAwait(false);
            return (TResponse)(object)binary.ToArray();
        }

        if (response.Content.Headers.ContentLength == 0)
        {
            return default;
        }

        // The body is read into memory first because a 2xx does not mean the
        // call worked: the gateway answers a business refusal with HTTP 200
        // and responseStatus.isSuccess = false, and that has to be seen before
        // the answer is handed back (10b-files, issue #67).
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        if (buffer.Length == 0)
        {
            return default;
        }

        buffer.Position = 0;
        if (SaysItFailed(buffer))
        {
            buffer.Position = 0;
            throw await BuildExceptionAsync(buffer, (int)response.StatusCode, url, RetryAfterSecondsOf(response), cancellationToken)
                .ConfigureAwait(false);
        }

        buffer.Position = 0;
        try
        {
            return await JsonSerializer.DeserializeAsync<TResponse>(buffer, JsonOptions, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            throw new NorbixException(
                "Failed to deserialize response from Norbix gateway.",
                statusCode: (int)response.StatusCode,
                url: url,
                innerException: ex);
        }
    }

    /// <summary>The answer header with a renewed user JWT (gateway D18).</summary>
    internal const string SessionTokenHeader = "norbix-session-token";

    private readonly object _sessionTokenLock = new();

    /// <summary>
    /// When the answer carries <c>norbix-session-token</c> and this call sent
    /// the client's own JWT (<paramref name="sentBearer"/>), the header value
    /// replaces <see cref="NorbixClientOptions.BearerToken"/> and
    /// <see cref="NorbixClientOptions.OnSessionToken"/> is called with it.
    /// An API-key call, an empty value, or a token already changed by another
    /// call in the meantime leaves everything as it is.
    /// </summary>
    private void ApplySessionToken(HttpResponseMessage response, string? sentBearer)
    {
        if (sentBearer is null) return;
        if (!response.Headers.TryGetValues(SessionTokenHeader, out var values)) return;
        var fresh = values.Select(v => v.Trim()).FirstOrDefault(v => v.Length > 0);
        if (fresh is null || fresh == sentBearer) return;

        lock (_sessionTokenLock)
        {
            if (!string.Equals(_options.BearerToken, sentBearer, StringComparison.Ordinal)) return;
            _options.BearerToken = fresh;
        }

        try
        {
            _options.OnSessionToken?.Invoke(fresh);
        }
        catch (Exception ex)
        {
            if (_logger is { } logger && logger.IsEnabled(LogLevel.Warning))
            {
                Log.SessionTokenCallbackFailed(logger, ex);
            }
        }
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;

    /// <summary>
    /// <c>true</c> when the body carries <c>responseStatus.isSuccess = false</c>.
    /// Never throws — a body that is not JSON simply does not say it failed.
    /// </summary>
    private static bool SaysItFailed(Stream body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            if (!TryGetResponseStatus(doc.RootElement, out var rs)) return false;
            foreach (var prop in rs.EnumerateObject())
            {
                if (prop.NameEquals("isSuccess") || prop.NameEquals("IsSuccess"))
                {
                    return prop.Value.ValueKind == JsonValueKind.False;
                }
            }
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>The <c>responseStatus</c> block of a body, whatever its casing.</summary>
    private static bool TryGetResponseStatus(JsonElement root, out JsonElement status)
    {
        foreach (var prop in root.EnumerateObject())
        {
            if (prop.NameEquals("responseStatus") || prop.NameEquals("ResponseStatus"))
            {
                status = prop.Value;
                return status.ValueKind == JsonValueKind.Object;
            }
        }
        status = default;
        return false;
    }

    /// <summary>
    /// The answer's <c>Retry-After</c> as whole seconds: the delta itself, or the
    /// seconds until the HTTP date it names (never below 0). <c>null</c> when the
    /// header is absent or unreadable.
    /// </summary>
    internal static int? RetryAfterSecondsOf(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        if (header?.Delta is { } delta)
        {
            return (int)Math.Ceiling(Math.Max(0, delta.TotalSeconds));
        }
        if (header?.Date is { } date)
        {
            return (int)Math.Max(0, Math.Ceiling((date - DateTimeOffset.UtcNow).TotalSeconds));
        }
        return null;
    }

    private static async Task<NorbixException> BuildExceptionAsync(
        Stream body,
        int statusCode,
        string url,
        int? retryAfterSeconds,
        CancellationToken cancellationToken)
    {
        ResponseStatus? status = null;
        object? raw = null;
        try
        {
            raw = await JsonSerializer.DeserializeAsync<JsonElement>(body, JsonOptions, cancellationToken)
                .ConfigureAwait(false);
            if (raw is JsonElement el && el.ValueKind == JsonValueKind.Object)
            {
                if (TryGetResponseStatus(el, out var rs))
                {
                    status = rs.Deserialize<ResponseStatus>(JsonOptions);
                }
                else
                {
                    // No responseStatus block: the top of the body may carry
                    // message / errorCode itself.
                    status = el.Deserialize<ResponseStatus>(JsonOptions);
                }
            }
        }
        catch
        {
            // Best-effort; non-JSON bodies fall back to a generic message.
        }

        // The gateway's real message and error code live inside
        // responseStatus.errors[]. Reading the top of the block first gave
        // every caller "Request failed with status 404" and no code (#66).
        var first = status?.Errors?.FirstOrDefault(
            e => !string.IsNullOrEmpty(e.Message) || !string.IsNullOrEmpty(e.ErrorCode));

        var message = Pick(first?.Message) ?? Pick(status?.Message) ?? $"Request failed (HTTP {statusCode})";
        var code = Pick(first?.ErrorCode) ?? Pick(status?.ErrorCode);

        // A password sign-in that stopped at the second step (an e-mailed code
        // after the password): HTTP 401 with one of five codes, at the top of
        // responseStatus or in errors[]. `method` / `sentTo` travel in
        // responseStatus.meta; an error's own meta is read too.
        if (statusCode == 401)
        {
            var kind = NorbixErrorCodes.SignInCodeKindOf(status?.ErrorCode);
            ResponseError? item = null;
            if (kind is null && status?.Errors is { } errors)
            {
                foreach (var error in errors)
                {
                    kind = NorbixErrorCodes.SignInCodeKindOf(error.ErrorCode);
                    if (kind is null) continue;
                    item = error;
                    break;
                }
            }

            if (kind is { } signInCodeKind)
            {
                return new NorbixSignInCodeException(
                    message,
                    signInCodeKind,
                    method: MetaValue("method"),
                    sentTo: MetaValue("sentTo"),
                    statusCode: statusCode,
                    code: Pick(item?.ErrorCode) ?? Pick(status?.ErrorCode) ?? code,
                    fieldErrors: status?.Errors,
                    url: url,
                    rawBody: raw,
                    retryAfterSeconds: retryAfterSeconds);

                string? MetaValue(string key) =>
                    Pick(Find(status?.Meta, key)) ?? Pick(Find(item?.Meta, key));
            }
        }

        return new NorbixException(
            message,
            statusCode: statusCode,
            code: code,
            fieldErrors: status?.Errors,
            url: url,
            rawBody: raw,
            retryAfterSeconds: retryAfterSeconds);

        static string? Find(Dictionary<string, string>? meta, string key)
        {
            if (meta is null) return null;
            if (meta.TryGetValue(key, out var exact)) return exact;
            foreach (var pair in meta)
            {
                if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase)) return pair.Value;
            }
            return null;
        }

        static string? Pick(string? value) => string.IsNullOrEmpty(value) ? null : value;
    }

    /// <summary>
    /// Opens a server-sent events stream with <c>GET</c> and yields its frames
    /// until the server closes it or <paramref name="cancellationToken"/> fires.
    /// <paramref name="path"/> is the stream path (the gateway's is
    /// <c>/event-stream</c>, unversioned); <paramref name="query"/> goes in the URL.
    /// The headers are those of the TypeScript SDK's SSE client —
    /// <c>Accept: text/event-stream</c>, <c>Cache-Control: no-cache</c>,
    /// <c>Authorization</c> and, on a reconnect, <c>Last-Event-Id</c> — plus the
    /// project header every call carries. The client timeout covers only the
    /// wait for the response headers; the stream itself stays open. A
    /// 4xx / 5xx answer throws the gateway's <see cref="NorbixException"/>
    /// before any frame. No retry here: the caller owns the reconnect policy.
    /// </summary>
    internal async IAsyncEnumerable<SseFrame> StreamAsync(
        NorbixTarget target,
        string path,
        IEnumerable<KeyValuePair<string, string>> query,
        string? lastEventId,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var url = JoinUrl(ComposeBaseUrl(target, projectHost: true), path);
        var qs = string.Join("&", query.Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
        if (qs.Length > 0)
        {
            url = $"{url}?{qs}";
        }

        var sentBearer = NullIfEmpty(_options.BearerToken);
        var token = sentBearer ?? _options.ApiKey;
        if (string.IsNullOrEmpty(token))
        {
            throw new NorbixException(
                "Norbix is not authenticated. Provide ApiKey, BearerToken, or call LoginAsync(...) first.",
                code: NorbixErrorCodes.NotAuthenticated,
                url: url);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Accept", "text/event-stream");
        request.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (!string.IsNullOrEmpty(lastEventId))
        {
            request.Headers.TryAddWithoutValidation("Last-Event-Id", lastEventId);
        }
        if (!string.IsNullOrEmpty(_options.ProjectId))
        {
            request.Headers.TryAddWithoutValidation("norbix-project-id", _options.ProjectId);
        }

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new NorbixException(
                $"Request timed out after {_options.Timeout.TotalMilliseconds}ms",
                code: NorbixErrorCodes.NetworkError,
                url: url,
                innerException: ex);
        }
        catch (HttpRequestException ex)
        {
            throw new NorbixException(ex.Message, code: NorbixErrorCodes.NetworkError, url: url, innerException: ex);
        }

        using (response)
        {
            ApplySessionToken(response, sentBearer);
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                using var ms = new MemoryStream();
                await stream.CopyToAsync(ms, cancellationToken).ConfigureAwait(false);
                ms.Position = 0;
                throw await BuildExceptionAsync(ms, (int)response.StatusCode, url, RetryAfterSecondsOf(response), cancellationToken)
                    .ConfigureAwait(false);
            }

            await foreach (var frame in SseReader.ReadAsync(stream, cancellationToken).ConfigureAwait(false))
            {
                yield return frame;
            }
        }
    }

    /// <summary>
    /// The full URL of a <c>GET</c> route that a browser navigates to (a link or
    /// a redirect, not a call). A navigation carries no headers, so the project
    /// id and a non-PROD env go into the query (<c>?projectId=…&amp;env=…</c>),
    /// followed by <paramref name="query"/> in order; null values are left out.
    /// </summary>
    internal string NavigationUrl(
        NorbixTarget target,
        string path,
        IEnumerable<KeyValuePair<string, string?>> query)
    {
        // A link the browser navigates to goes to the same host as the API
        // calls: the project's own host when the address serves one. The
        // gateway runs the social sign-in start and its callback there (one
        // host, so its host-only cookie comes back). The shared host is one
        // region and its region gate refuses a project of another region
        // (CM-ERRORS-PROJECTS-040) before the start runs.
        var baseUrl = ComposeBaseUrl(target, projectHost: true);
        var version = target == NorbixTarget.Api ? _options.ApiVersion : _options.HubVersion;
        var url = JoinUrl(baseUrl, path.Replace("{version}", Uri.EscapeDataString(version), StringComparison.Ordinal));

        var parts = new List<string>();
        void Add(string key, string? value)
        {
            if (value is not null) parts.Add($"{Uri.EscapeDataString(key)}={Uri.EscapeDataString(value)}");
        }
        Add("projectId", string.IsNullOrEmpty(_options.ProjectId) ? null : _options.ProjectId);
        Add("env", string.IsNullOrEmpty(_options.Env) || string.Equals(_options.Env, "PROD", StringComparison.Ordinal) ? null : _options.Env);
        foreach (var (key, value) in query) Add(key, value);
        return parts.Count == 0 ? url : $"{url}?{string.Join("&", parts)}";
    }

    private (string Url, string? Body) BuildUrlAndBody(in NorbixRequestSpec spec)
    {
        var baseUrl = ComposeBaseUrl(spec.Target, projectHost: true);
        var version = spec.Target == NorbixTarget.Api ? _options.ApiVersion : _options.HubVersion;

        var path = spec.Path.Replace("{version}", Uri.EscapeDataString(version), StringComparison.Ordinal);
        var consumed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        path = ReplaceTokens(path, spec.Request, consumed);

        if (spec.PathParams is not null)
        {
            foreach (var p in spec.PathParams) consumed.Add(p);
        }

        var url = JoinUrl(baseUrl, path);

        if (spec.Method.Equals("GET", StringComparison.OrdinalIgnoreCase) ||
            spec.Method.Equals("DELETE", StringComparison.OrdinalIgnoreCase))
        {
            var qs = ToQueryString(spec.Request, consumed);
            return (string.IsNullOrEmpty(qs) ? url : $"{url}?{qs}", null);
        }

        var body = SerializeBodyOrNull(spec.Request, consumed);
        return (url, body);
    }

    /// <summary>
    /// The base URL of a request, from the current options — per request:
    /// <list type="bullet">
    ///   <item><description>API: the configured address (the SDK default, with
    ///   the region code as a subdomain when a region is resolved —
    ///   <c>https://{region}.api.norbix.ai</c> — or the user's value as given)
    ///   goes through <see cref="NorbixProjectHost.ApiBaseUrl"/>. A call
    ///   (<paramref name="projectHost"/> true) uses its <c>Project</c> address:
    ///   <c>https://pr-&lt;hex&gt;.api.norbix.ai</c> on a norbix.ai address, the
    ///   filled template, or a pasted project host with the current project's
    ///   label; any other address as given. A navigation link uses
    ///   <c>Shared</c>.</description></item>
    ///   <item><description>Hub: while it is the SDK default, the regional Hub
    ///   host when a region is resolved (<c>https://{region}.hub.norbix.ai</c>);
    ///   a custom Hub URL is never rewritten.</description></item>
    /// </list>
    /// Composition happens here because the transport always builds absolute
    /// request URIs and never sets <c>HttpClient.BaseAddress</c>: clients
    /// cloned via <c>WithScope(...)</c> / <c>WithRegion(...)</c> safely share
    /// one <see cref="HttpClient"/>, and the host always names the same
    /// project as the <c>norbix-project-id</c> header.
    /// </summary>
    private string ComposeBaseUrl(NorbixTarget target, bool projectHost)
    {
        var isApi = target == NorbixTarget.Api;
        var baseUrl = isApi ? _options.ApiBaseUrl : _options.HubBaseUrl;
        var defaultBase = isApi
            ? NorbixClientOptions.DefaultApiBaseUrl
            : NorbixClientOptions.DefaultHubBaseUrl;

        var trimmed = baseUrl.EndsWith('/') ? baseUrl[..^1] : baseUrl;
        if (string.Equals(trimmed, defaultBase, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrEmpty(_options.Region))
        {
            var uri = new Uri(defaultBase);
            baseUrl = $"{uri.Scheme}://{_options.Region}.{uri.Authority}";
        }

        if (!isApi)
        {
            return baseUrl;
        }

        var (project, shared) = NorbixProjectHost.ApiBaseUrl(baseUrl, _options.ProjectId);
        return projectHost ? project : shared;
    }

    private static string ReplaceTokens(string path, object? request, HashSet<string> consumed)
    {
        if (request is null) return path;

        var props = GetWritableProperties(request.GetType());
        return System.Text.RegularExpressions.Regex.Replace(
            path,
            @"\{([^/{}]+)\}",
            match =>
            {
                var token = match.Groups[1].Value;
                if (token.Equals("version", StringComparison.OrdinalIgnoreCase)) return match.Value;

                // A trailing '*' marks a wildcard segment (the gateway writes
                // it as {Name*}): the value is a whole relative path and its
                // slashes are real separators, so each segment is escaped on
                // its own. Escaping the lot would send `a%2Fb.pdf` and the
                // route would not match — which is how a public folder link
                // reaches a file inside the folder (10b-files slice SDK-2).
                var isWildcard = token.EndsWith('*');
                var name = isWildcard ? token[..^1] : token;

                if (!props.TryGetValue(name, out var prop) || prop.GetValue(request) is null)
                {
                    throw new NorbixException(
                        $"Missing path parameter \"{name}\" for {path}",
                        code: NorbixErrorCodes.MissingPathParam);
                }
                consumed.Add(prop.Name);
                var value = prop.GetValue(request)!.ToString()!;
                return isWildcard
                    ? string.Join('/', value.Split('/').Select(Uri.EscapeDataString))
                    : Uri.EscapeDataString(value);
            });
    }

    private static string ToQueryString(object? request, HashSet<string> consumed)
    {
        if (request is null) return string.Empty;
        var props = GetWritableProperties(request.GetType());
        var parts = new List<string>();
        foreach (var (_, prop) in props)
        {
            if (consumed.Contains(prop.Name)) continue;
            var v = prop.GetValue(request);
            if (v is null) continue;
            var key = HttpUtility.UrlEncode(JsonNamingPolicy.CamelCase.ConvertName(prop.Name));
            switch (v)
            {
                case string s:
                    parts.Add($"{key}={HttpUtility.UrlEncode(s)}");
                    break;
                case System.Collections.IEnumerable e and not string:
                    foreach (var item in e)
                        if (item is not null)
                            parts.Add($"{key}={HttpUtility.UrlEncode(item.ToString())}");
                    break;
                case DateTime dt:
                    parts.Add($"{key}={HttpUtility.UrlEncode(dt.ToString("o", System.Globalization.CultureInfo.InvariantCulture))}");
                    break;
                default:
                    parts.Add($"{key}={HttpUtility.UrlEncode(v.ToString())}");
                    break;
            }
        }
        return string.Join('&', parts);
    }

    private static string? SerializeBodyOrNull(object? request, HashSet<string> consumed)
    {
        if (request is null) return null;
        var props = GetWritableProperties(request.GetType());
        var dict = new Dictionary<string, object?>();
        foreach (var (_, prop) in props)
        {
            if (consumed.Contains(prop.Name)) continue;
            var v = prop.GetValue(request);
            if (v is null) continue;
            dict[JsonNamingPolicy.CamelCase.ConvertName(prop.Name)] = v;
        }
        return dict.Count == 0 ? null : JsonSerializer.Serialize(dict, BodyJsonOptions);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, IReadOnlyDictionary<string, PropertyInfo>> PropertyCache = new();

    private static IReadOnlyDictionary<string, PropertyInfo> GetWritableProperties(Type t)
    {
        return PropertyCache.GetOrAdd(t, type =>
        {
            var dict = new Dictionary<string, PropertyInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (p.GetIndexParameters().Length > 0) continue;
                dict[p.Name] = p;
            }
            return dict;
        });
    }

    private static string JoinUrl(string baseUrl, string path)
    {
        var b = baseUrl.EndsWith('/') ? baseUrl[..^1] : baseUrl;
        var p = path.StartsWith('/') ? path : "/" + path;
        return b + p;
    }

    public void Dispose()
    {
        if (_ownsHttpClient) _http.Dispose();
    }
}
