using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Connapse.Cli.Commands;
using Connapse.Cli.Tests.Testing;

namespace Connapse.Cli.Tests.Commands;

[Collection(ConsoleCollection.Name)]
public sealed class SetupCommandTests : IDisposable
{
    private readonly CommandHost _host = new();

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task ClaudeCode_PrintsAutoModeSettingsForTheSignedInServer()
    {
        var result = await _host.RunAsync("setup", "claude-code");

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(_host.Sent);
        using var doc = JsonDocument.Parse(result.Output);
        var autoMode = doc.RootElement.GetProperty("autoMode");

        var environment = autoMode.GetProperty("environment").EnumerateArray().Select(e => e.GetString()!).ToList();
        Assert.Equal("$defaults", environment[0]);
        Assert.Contains(environment, e => e.StartsWith("Key internal services:", StringComparison.Ordinal) && e.Contains("https://server.example"));
        Assert.Contains(environment, e => e.StartsWith("Org-specific CLIs:", StringComparison.Ordinal) && e.Contains("held by the server"));

        var allow = autoMode.GetProperty("allow").EnumerateArray().Select(e => e.GetString()!).ToList();
        Assert.Equal("$defaults", allow[0]);
        Assert.Contains("does not cover `connapse api` calls that change data", allow[1]);
    }

    [Fact]
    public async Task Project_PrintsTheServersInstructions()
    {
        var mcp = new FakeMcpServer { ToolText = (_, _) => "# Set up Connapse for this project\n\nFrom the server.\n" };
        _host.Respond(mcp.Respond);

        var result = await _host.RunAsync("setup", "project");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("# Set up Connapse for this project\n\nFrom the server.\n", result.Output);
        Assert.Equal("", result.Error);
        var call = Assert.Single(mcp.Calls);
        Assert.Equal("project_setup", call.Tool);
        Assert.Empty(call.Arguments);
    }

    [Fact]
    public async Task Project_WhenClosingTheMcpSessionStalls_StillPrintsTheServersInstructionsPromptly()
    {
        var mcp = new FakeMcpServer { ToolText = (_, _) => "From the server.\n" };
        _host.Respond(mcp.Respond);
        _host.Handler.Stall = (request, ct) => request.Method == HttpMethod.Delete
            ? Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => new HttpResponseMessage(HttpStatusCode.OK), CancellationToken.None)
                .ContinueWith(t => ct.IsCancellationRequested ? throw new TaskCanceledException() : t.Result, CancellationToken.None)
            : null;

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = await _host.RunAsync("setup", "project");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("From the server.\n", result.Output);
        Assert.Contains("DELETE /mcp", _host.Sent);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), $"took {clock.Elapsed}");
    }

    [Fact]
    public async Task Project_OnAServerWithoutTheTool_PrintsTheBundledInstructionsAndSaysWhy()
    {
        var mcp = new FakeMcpServer
        {
            ToolError = tool => $"Unknown tool: '{tool}'",
            Other = request => request.RequestUri!.AbsolutePath == "/api/v1/info"
                ? MockHttpMessageHandler.Json(HttpStatusCode.OK, """{"edition":"self-hosted","version":"0.5.1+abc"}""")
                : new HttpResponseMessage(HttpStatusCode.NotFound),
        };
        _host.Respond(mcp.Respond);

        var result = await _host.RunAsync("setup", "project");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(SetupCommand.BundledProjectInstructions(), result.Output);
        Assert.Contains("https://server.example doesn't serve project setup instructions yet (it runs Connapse 0.5.1)", result.Error);
        Assert.Contains("bundled with this CLI, from Connapse commit dabe151", result.Error);
        Assert.Contains("Upgrade the server", result.Error);
    }

    [Fact]
    public async Task Project_WhenTheMcpRouteRefusesTheSignIn_PrintsTheBundledInstructions()
    {
        _host.Routes(("POST /mcp", CommandHost.Json("""{"title":"Forbidden","status":403}""", HttpStatusCode.Forbidden)));

        var result = await _host.RunAsync("setup", "project");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(SetupCommand.BundledProjectInstructions(), result.Output);
        Assert.Contains("doesn't let this sign-in use its MCP route", result.Error);
        Assert.Contains("Connapse commit dabe151", result.Error);
    }

    [Fact]
    public async Task Project_WhenTheServerFails_PrintsTheBundledInstructions()
    {
        _host.Routes(("POST /mcp", CommandHost.Json("""{"title":"Boom","status":500}""", HttpStatusCode.InternalServerError)));

        var result = await _host.RunAsync("setup", "project");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(SetupCommand.BundledProjectInstructions(), result.Output);
        Assert.Contains("Couldn't get the instructions from the server at https://server.example", result.Error);
    }

    [Fact]
    public async Task Project_WhenNotSignedIn_PrintsTheBundledInstructionsWithoutAskingAServer()
    {
        _host.SignOut();

        var result = await _host.RunAsync("setup", "project");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(SetupCommand.BundledProjectInstructions(), result.Output);
        Assert.Empty(_host.Sent);
        Assert.Contains("Not signed in", result.Error);
    }

    [Fact]
    public void BundledInstructions_AreTheServersFileAtThePinnedCommit()
    {
        // CI checks the pin's blob against Connapse's repository; this checks the embedded copy against the pin, so
        // a hand edit to the bundled file fails here too. A git blob hash is SHA-1 over "blob <length>\0" and the bytes.
        using var pin = JsonDocument.Parse(File.ReadAllText(ApiParity.ApiParity.PathOf("spec", "project-setup.pin.json")));
        byte[] bytes = Encoding.UTF8.GetBytes(SetupCommand.BundledProjectInstructions());
        byte[] blob = [.. Encoding.ASCII.GetBytes($"blob {bytes.Length}\0"), .. bytes];

        Assert.Equal(pin.RootElement.GetProperty("blob").GetString(), Convert.ToHexStringLower(SHA1.HashData(blob)));
        Assert.StartsWith("dabe151", pin.RootElement.GetProperty("commit").GetString());
        Assert.StartsWith("# Set up Connapse for this project", SetupCommand.BundledProjectInstructions());
    }

    [Fact]
    public async Task ClaudeCode_SaysWhereTheSettingsGo()
    {
        var result = await _host.RunAsync("setup", "claude-code");

        Assert.Contains("~/.claude/settings.json", result.Error);
        Assert.Contains("approval turned off", result.Error);
    }
}
