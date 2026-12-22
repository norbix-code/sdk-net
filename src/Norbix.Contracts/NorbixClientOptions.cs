namespace Norbix.Sdk;

/// <summary>
/// Configuration for <c>NorbixApiClient</c> and <c>NorbixHubClient</c>. Every field is optional in
/// code if the matching <c>NORBIX_*</c> environment variable is set;
/// <see cref="ProjectId"/> is the only one that must come from somewhere.
/// </summary>
/// <remarks>
/// Auth modes:
/// <list type="bullet">
///   <item><description><b>API key</b> — long-lived, server-to-server. Set <see cref="ApiKey"/> or <c>NORBIX_API_KEY</c>.</description></item>
///   <item><description><b>JWT bearer</b> — short-lived, on behalf of a user. Set <see cref="BearerToken"/>, <c>NORBIX_BEARER_TOKEN</c>, or call <c>LoginAsync</c> on the client.</description></item>
/// </list>
/// If both are set, the JWT bearer wins.
/// </remarks>
public sealed class NorbixClientOptions
{
    /// <summary>SDK-default API gateway base URL.</summary>
    public const string DefaultApiBaseUrl = "https://api.norbix.ai";

    /// <summary>SDK-default Hub gateway base URL.</summary>
    public const string DefaultHubBaseUrl = "https://hub.norbix.ai";

    private string? _apiKey;
    private string? _bearerToken;

    /// <summary>
    /// Long-lived API key (or <c>NORBIX_API_KEY</c>). Setting a key on a
    /// client whose user token was taken off makes the client use a key again.
    /// </summary>
    public string? ApiKey
    {
        get => _apiKey;
        set
        {
            _apiKey = value;
            if (!string.IsNullOrEmpty(value)) KeyBlocked = false;
        }
    }

    /// <summary>
    /// Short-lived JWT bearer (or <c>NORBIX_BEARER_TOKEN</c> / <c>LoginAsync</c> on the client).
    /// Setting null or "" on the options of a client that holds a token
    /// (<c>client.Options</c>) signs that client out: it does not go on with
    /// <see cref="ApiKey"/>, its next call fails with
    /// <c>NORBIX_NOT_AUTHENTICATED</c> until a token or a key is set again.
    /// </summary>
    public string? BearerToken
    {
        get => _bearerToken;
        set
        {
            if (SignOutTracked && string.IsNullOrEmpty(value) && !string.IsNullOrEmpty(_bearerToken))
            {
                KeyBlocked = true;
            }
            _bearerToken = value;
        }
    }

    /// <summary>
    /// The API key must not stand in for a missing user token. Set when the
    /// token is taken off a client's own options (a sign-out) and for a
    /// function event's run-as client; cleared by setting <see cref="ApiKey"/>.
    /// Copied by <see cref="Clone"/>, so clients made from such a client stay
    /// signed out.
    /// </summary>
    internal bool KeyBlocked { get; set; }

    /// <summary>
    /// True on the options a client owns. Only there does clearing
    /// <see cref="BearerToken"/> count as a sign-out; options the app builds
    /// itself are plain data.
    /// </summary>
    internal bool SignOutTracked { get; set; }

    /// <summary>The API key a call may send when there is no user token; null when blocked or unset.</summary>
    internal string? UsableApiKey => KeyBlocked ? null : NullIfEmpty(_apiKey);

    /// <summary>
    /// Called with the new token when the gateway renews a signed-in user's
    /// JWT. A project sign-in lasts 12 hours (30 days with
    /// <c>RememberMe</c>), sliding, and never more than 90 days from the
    /// sign-in. Past half its window an answer carries a fresh JWT in the
    /// <c>norbix-session-token</c> header; the client then puts it in
    /// <see cref="BearerToken"/> and calls this so the app can save it. Only
    /// when the client sent its own <see cref="BearerToken"/> on that call:
    /// an API-key call never swaps, and an empty header is ignored. Keep it
    /// short; an exception from it is logged and does not fail the call.
    /// </summary>
    public Action<string>? OnSessionToken { get; set; }

    /// <summary>Project the SDK operates against. Required (or <c>NORBIX_PROJECT_ID</c>).</summary>
    public string? ProjectId { get; set; }

    /// <summary>
    /// Optional account ID. Required for account-scoped endpoints.
    /// <c>NORBIX_ACCOUNT_ID</c>. Account verify takes the account id in its
    /// request instead.
    /// </summary>
    public string? AccountId { get; set; }

    /// <summary>
    /// Project environment every request targets, sent as the <c>norbix-env</c>
    /// header. Each project owns a set of named environments; <c>PROD</c> always
    /// exists and is the default. A non-PROD env (e.g. <c>TEST</c>, <c>STAGING</c>)
    /// scopes every read and write to that environment's integrations — there is
    /// no cross-env fallback. Default <c>PROD</c> (or <c>NORBIX_ENV</c>). Use
    /// <c>WithEnv</c> on the client for a per-call override.
    /// </summary>
    public string Env { get; set; } = "PROD";

    /// <summary>
    /// Norbix region code (e.g. <c>nb-eu-germany</c>) every request targets,
    /// sent as the <c>nb-region</c> header. Unlike <see cref="Env"/> there is
    /// NO default region — when unset, no header is sent. Resolution order:
    /// per-call <c>WithRegion</c> override on the client → this option
    /// → <c>NORBIX_REGION</c> environment variable → unset. When a region is
    /// resolved and the base URL is the SDK default, the transport composes
    /// the regional Hub endpoint (<c>https://{region}.hub.norbix.ai</c>) per
    /// request. API calls go to the project's own host
    /// (<see cref="NorbixProjectHost"/>), which carries no region label; only
    /// a project id that is not a Norbix id falls back to
    /// <c>https://{region}.api.norbix.ai</c>. A custom Hub URL is never
    /// rewritten; for a custom API URL see <see cref="ApiBaseUrl"/>.
    /// </summary>
    public string? Region { get; set; }

    /// <summary>
    /// Preferred response language, sent as the standard <c>Accept-Language</c>
    /// header — a single tag (e.g. <c>lt</c>, <c>lt-LT</c>) or a full header
    /// value with q-values (e.g. <c>lt-LT, en;q=0.8</c>). The gateway honours
    /// the q-values and falls back to the project's default language when
    /// nothing matches; the chosen language comes back as
    /// <c>Content-Language</c>. Like <see cref="Region"/> there is NO default —
    /// when unset, no header is sent. Resolution order: per-call
    /// <c>WithLanguage</c> override on the client → this option →
    /// <c>NORBIX_LANGUAGE</c> environment variable → unset.
    /// </summary>
    public string? Language { get; set; }

    /// <summary>
    /// API gateway base URL. Default <c>https://api.norbix.ai</c> (or <c>NORBIX_API_URL</c>).
    /// A project's API calls go to its own host wherever the address serves one
    /// (<see cref="NorbixProjectHost.ApiBaseUrl"/>): the default and a written-out
    /// <c>https://api.norbix.ai</c> / <c>https://&lt;region&gt;.api.norbix.ai</c>
    /// give <c>https://pr-&lt;hex&gt;.api.norbix.ai</c>; a template with
    /// <c>{projectHostLabel}</c> (an install's <c>/echo</c> → <c>apiUrlTemplate</c>)
    /// is filled with the project's label; a pasted project host gets the
    /// current project's label. Any other value is used as given.
    /// </summary>
    public string ApiBaseUrl { get; set; } = DefaultApiBaseUrl;

    /// <summary>Hub gateway base URL. Default <c>https://hub.norbix.ai</c> (or <c>NORBIX_HUB_URL</c>).</summary>
    public string HubBaseUrl { get; set; } = DefaultHubBaseUrl;

    /// <summary>{version} segment for API routes. Default <c>v3</c>.</summary>
    public string ApiVersion { get; set; } = "v3";

    /// <summary>{version} segment for Hub routes. Default <c>v3</c>.</summary>
    public string HubVersion { get; set; } = "v3";

    /// <summary>Per-request timeout. Default 30s.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Extra headers added to every request.</summary>
    public IDictionary<string, string> DefaultHeaders { get; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public NorbixClientOptions() { }

    /// <summary>Convenience overload for the common case.</summary>
    public NorbixClientOptions(string apiKey, string projectId, string? accountId = null)
    {
        ApiKey = apiKey;
        ProjectId = projectId;
        AccountId = accountId;
    }

    /// <summary>
    /// Create a copy of these options. Used to prevent accidental shared mutable
    /// state when options are provided by DI containers.
    /// </summary>
    public NorbixClientOptions Clone()
    {
        var copy = new NorbixClientOptions
        {
            ApiKey = ApiKey,
            BearerToken = BearerToken,
            ProjectId = ProjectId,
            AccountId = AccountId,
            Env = Env,
            Region = Region,
            Language = Language,
            ApiBaseUrl = ApiBaseUrl,
            HubBaseUrl = HubBaseUrl,
            ApiVersion = ApiVersion,
            HubVersion = HubVersion,
            Timeout = Timeout,
            OnSessionToken = OnSessionToken,
            KeyBlocked = KeyBlocked,
        };

        foreach (var (k, v) in DefaultHeaders)
        {
            copy.DefaultHeaders[k] = v;
        }

        return copy;
    }

    /// <summary>
    /// Apply <c>NORBIX_*</c> environment variables on top of any values that
    /// are still null/empty. Explicit constructor / configuration values
    /// always win.
    /// </summary>
    /// <param name="source">
    /// Optional in-memory env source. When null, reads from
    /// <see cref="Environment.GetEnvironmentVariable(string)"/>. Useful in tests.
    /// </param>
    public NorbixClientOptions ApplyEnvironment(IDictionary<string, string?>? source = null)
    {
        string? Read(string key) =>
            source is null
                ? Environment.GetEnvironmentVariable(key)
                : (source.TryGetValue(key, out var v) ? v : null);

        // A signed-out client, or a function event's run-as client, takes no
        // credentials from the environment.
        if (!KeyBlocked)
        {
            _apiKey ??= NullIfEmpty(Read("NORBIX_API_KEY"));
            _bearerToken ??= NullIfEmpty(Read("NORBIX_BEARER_TOKEN"));
        }
        ProjectId ??= NullIfEmpty(Read("NORBIX_PROJECT_ID"));
        AccountId ??= NullIfEmpty(Read("NORBIX_ACCOUNT_ID"));

        var env = NullIfEmpty(Read("NORBIX_ENV"));
        if (env is not null) Env = env;

        Region ??= NullIfEmpty(Read("NORBIX_REGION"));
        Language ??= NullIfEmpty(Read("NORBIX_LANGUAGE"));

        var apiUrl = NullIfEmpty(Read("NORBIX_API_URL"));
        if (apiUrl is not null) ApiBaseUrl = apiUrl;

        var hubUrl = NullIfEmpty(Read("NORBIX_HUB_URL"));
        if (hubUrl is not null) HubBaseUrl = hubUrl;

        var apiVersion = NullIfEmpty(Read("NORBIX_API_VERSION"));
        if (apiVersion is not null) ApiVersion = apiVersion;

        var hubVersion = NullIfEmpty(Read("NORBIX_HUB_VERSION"));
        if (hubVersion is not null) HubVersion = hubVersion;

        var timeoutMs = NullIfEmpty(Read("NORBIX_TIMEOUT_MS"));
        if (timeoutMs is not null && int.TryParse(timeoutMs, out var ms))
        {
            Timeout = TimeSpan.FromMilliseconds(ms);
        }

        return this;
    }

    /// <summary>Validate fields that must be set before the first request.</summary>
    /// <exception cref="InvalidOperationException">Thrown when <see cref="ProjectId"/> is missing.</exception>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(ProjectId))
        {
            throw new InvalidOperationException(
                "Norbix: ProjectId is required. Pass it to NorbixClientOptions or set NORBIX_PROJECT_ID.");
        }
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;
}
