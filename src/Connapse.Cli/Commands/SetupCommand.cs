using System.CommandLine;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Connapse.Cli.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Connapse.Cli.Commands;

/// <summary>
/// <c>connapse setup claude-code</c>: prints the Claude Code auto mode settings that tell its classifier the signed-in
/// Connapse server is the user's own service and <c>connapse</c> is the user's own CLI (CC-10). Without them the
/// classifier can take a container create or an upload for a change to shared infrastructure and deny it. It prints
/// rather than writes, because they go in the user's own Claude Code settings, which are the user's to change.
/// </summary>
public static class SetupCommand
{
    public static Command Create(IServiceProvider services)
    {
        var setup = new Command("setup", "Set up tools that use the Connapse CLI.");
        setup.Subcommands.Add(Project(services));
        setup.Subcommands.Add(ClaudeCode(services));
        setup.SetAction((_, _) =>
        {
            Console.Out.WriteLine("Usage: connapse setup project | connapse setup claude-code");
            return Task.FromResult(0);
        });
        return setup;
    }

    /// <summary>
    /// <c>connapse setup project</c> (CC-19): prints the steps an agent follows to set Connapse up for a project, the
    /// same text Connapse's MCP <c>project_setup</c> tool and <c>setup_project</c> prompt serve (CON-363). It asks the
    /// signed-in server's tool, so an agent on the CLI reads what an agent on MCP reads. A server that doesn't serve
    /// them, can't be reached or refuses the sign-in gets the copy bundled with the CLI, which is the server's file at
    /// the commit in <c>spec/project-setup.pin.json</c>, and stderr says why.
    /// </summary>
    private static Command Project(IServiceProvider services)
    {
        var cmd = new Command("project",
            "Print the steps an agent follows to set Connapse up for the project it is working in: login, CLI or MCP, "
            + "memory space, containers, CLAUDE.md notes and a hook that turns off Claude Code's built-in memory. "
            + "The same instructions as the server's MCP project_setup tool.");

        cmd.SetAction(async (_, ct) =>
        {
            var (text, note) = await ProjectInstructionsAsync(services, ct);
            Console.Out.Write(text);
            if (!text.EndsWith('\n'))
                Console.Out.WriteLine();
            if (note is not null)
            {
                Console.Error.WriteLine();
                Console.Error.WriteLine(note);
            }
            return CliExitCodes.Success;
        });

        return cmd;
    }

    public const string ProjectSetupTool = "project_setup";
    public const string BundledCommit = "dabe151";
    private const string BundledResource = "Connapse.Cli.Instructions.project-setup.md";
    private static readonly TimeSpan ServerTimeout = TimeSpan.FromSeconds(20);

    /// <summary>The instructions as the CLI bundles them: Connapse's file at <see cref="BundledCommit"/>.</summary>
    public static string BundledProjectInstructions()
    {
        using Stream stream = typeof(SetupCommand).Assembly.GetManifestResourceStream(BundledResource)
            ?? throw new InvalidOperationException($"Embedded resource {BundledResource} is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>The server's instructions, or the bundled ones and a note saying why the server's weren't used.</summary>
    private static async Task<(string Text, string? Note)> ProjectInstructionsAsync(IServiceProvider services, CancellationToken ct)
    {
        string bundled = $"These are the instructions bundled with this CLI, from Connapse commit {BundledCommit}.";
        string? server = services.GetRequiredService<CredentialStore>().Load()?.ApiBaseUrl?.TrimEnd('/');
        if (string.IsNullOrEmpty(server))
            return (BundledProjectInstructions(), $"Not signed in, so the server wasn't asked. {bundled}");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ServerTimeout);
        string why;
        try
        {
            var result = await new McpToolClient(services.GetRequiredService<ApiClient>())
                .CallAsync(ProjectSetupTool, new Dictionary<string, string>(), timeout.Token);
            if (!string.IsNullOrWhiteSpace(result.Text) && !result.IsHeld)
                return (result.Text, null);
            why = $"The server at {server} answered its {ProjectSetupTool} tool with no instructions.";
        }
        catch (Exception ex) when (IsUnknownTool(ex))
        {
            string version = await DescribeServerAsync(services, ct);
            return (BundledProjectInstructions(),
                $"The server at {server} doesn't serve project setup instructions yet{version}. {bundled} "
                + $"Upgrade the server so its MCP {ProjectSetupTool} tool gives agents on MCP these steps too.");
        }
        catch (McpRouteForbiddenException)
        {
            why = $"The server at {server} doesn't let this sign-in use its MCP route, where it serves the instructions.";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            why = $"The server at {server} didn't answer in time.";
        }
        catch (Exception ex) when (ex is CliUserError or HttpRequestException)
        {
            why = $"Couldn't get the instructions from the server at {server}: {ex.Message.TrimEnd('.')}.";
        }
        return (BundledProjectInstructions(), $"{why} {bundled}");
    }

    // A server from before CON-363 has no project_setup tool; the MCP SDK refuses the call as an unknown tool.
    private static bool IsUnknownTool(Exception ex) =>
        ex is CliUserError
        && (ex.Message.Contains("unknown tool", StringComparison.OrdinalIgnoreCase)
            || ex.Message.Contains($"'{ProjectSetupTool}'", StringComparison.Ordinal));

    private static async Task<string> DescribeServerAsync(IServiceProvider services, CancellationToken ct)
    {
        try
        {
            var info = await new ServerFeatures(services.GetRequiredService<IHttpClientFactory>()).GetInfoAsync(ct);
            return $" (it runs {ServerFeatures.VersionLabel(info)})";
        }
        catch (HttpRequestException)
        {
            return "";
        }
    }

    private static Command ClaudeCode(IServiceProvider services)
    {
        var cmd = new Command("claude-code",
            "Print Claude Code auto mode settings that let agents use this CLI against the signed-in server. "
            + "Merge them into ~/.claude/settings.json.");

        cmd.SetAction((_, _) =>
        {
            string server = services.GetRequiredService<CredentialStore>().Load()?.ApiBaseUrl?.TrimEnd('/')
                ?? throw new CliAuthError("Not signed in, so there is no server to describe.");

            Console.Out.WriteLine(Settings(server).ToJsonString(JsonOptions));

            Console.Error.WriteLine();
            Console.Error.WriteLine("Merge this into your user settings, ~/.claude/settings.json; Claude Code ignores autoMode in a");
            Console.Error.WriteLine("project's settings. '$defaults' keeps the built-in rules. 'claude auto-mode config' shows the result.");
            Console.Error.WriteLine("The allow rule trusts CLI deletes because the server holds them for your approval. A personal access");
            Console.Error.WriteLine("token made with approval turned off is not held, so sign the CLI in with one that asks for approval.");
            return Task.FromResult(CliExitCodes.Success);
        });

        return cmd;
    }

    internal static JsonObject Settings(string server) => new()
    {
        ["autoMode"] = new JsonObject
        {
            ["environment"] = new JsonArray(
                "$defaults",
                $"Key internal services: the Connapse server at {server} is the user's own self-hosted knowledge base. "
                    + "Its containers and files belong to the user, and the user's agents routinely create containers and upload, "
                    + "update, list and search files there.",
                "Org-specific CLIs: `connapse` is the user's own CLI for that Connapse server. Its deletes (`connapse files delete`, "
                    + "`connapse container delete`, `connapse memory forget`) are held by the server until the user approves them in "
                    + "its web UI; a held delete exits with code 3 and changes nothing."),
            ["allow"] = new JsonArray(
                "$defaults",
                $"Connapse CLI: running `connapse` against the user's own server at {server} to check the sign-in, create containers, "
                    + "upload, list, get, search, update and delete files, and save, recall and forget memory facts is allowed, also when "
                    + "another agent asked for it, because deletes wait for the user's approval on the server. This does not cover "
                    + "`connapse api` calls that change data, `connapse auth`, `connapse agent`, `connapse settings`, `connapse org` or "
                    + "`connapse connection`, which stay under the usual rules."),
        },
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}
