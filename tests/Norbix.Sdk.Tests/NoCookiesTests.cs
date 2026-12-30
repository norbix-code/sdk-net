using System.Net;
using System.Text;

using Microsoft.Extensions.DependencyInjection;
using Norbix.Sdk.Auth;
using NUnit.Framework;

namespace Norbix.Sdk.Tests;

/// <summary>
/// A sign-in answers with a session cookie. The client must not send it back:
/// one client (and one container) serves many people, so a kept cookie made
/// the next anonymous call run as the last person who signed in. Runs against
/// a real local server, because the test handler of the other tests has no
/// cookies to keep.
/// </summary>
[TestFixture]
public sealed class NoCookiesTests
{
    [Test]
    public async Task A_client_does_not_send_back_the_session_cookie_of_a_sign_in()
    {
        await using var server = new CookieServer();
        using var client = new NorbixApiClient(Options(server));

        await SignInThenCall(client);

        Assert.That(server.CookieHeaders, Is.EqualTo(new string?[] { null, null }));
    }

    [Test]
    public async Task A_client_from_the_container_does_not_either()
    {
        await using var server = new CookieServer();
        await using var services = new ServiceCollection()
            .AddNorbixApi(o =>
            {
                var from = Options(server);
                (o.ProjectId, o.ApiKey, o.ApiBaseUrl, o.HubBaseUrl) = (from.ProjectId, from.ApiKey, from.ApiBaseUrl, from.HubBaseUrl);
            })
            .BuildServiceProvider();

        await SignInThenCall(services.GetRequiredService<NorbixApiClient>());

        Assert.That(server.CookieHeaders, Is.EqualTo(new string?[] { null, null }));
    }

    private static NorbixClientOptions Options(CookieServer server) =>
        new() { ProjectId = "pr_test", ApiKey = "", ApiBaseUrl = server.Url, HubBaseUrl = server.Url };

    private static async Task SignInThenCall(NorbixApiClient client)
    {
        await client.LoginAsync(new LoginCredentials { UserName = "ada@example.test", Password = "pw-1" });
        await client.Membership.SaveEmailUserAsync(new() { Email = "bob@example.test", Password = "pw-2" });
    }

    /// <summary>Answers every call with a session cookie and remembers the cookies it was sent.</summary>
    private sealed class CookieServer : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Task _loop;

        public CookieServer()
        {
            using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                Url = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}";
            }

            _listener.Prefixes.Add(Url + "/");
            _listener.Start();
            _loop = Task.Run(Serve);
        }

        public string Url { get; }

        public List<string?> CookieHeaders { get; } = [];

        private async Task Serve()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext call;
                try { call = await _listener.GetContextAsync(); }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }

                CookieHeaders.Add(call.Request.Headers["Cookie"]);
                call.Response.AddHeader("Set-Cookie", "ss-id=session-of-ada; path=/; HttpOnly");
                call.Response.ContentType = "application/json";
                await call.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes("{\"responseStatus\":{\"isSuccess\":true}}"));
                call.Response.Close();
            }
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Close();
            await _loop;
        }
    }
}
